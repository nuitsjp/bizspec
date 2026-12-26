using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace BizSpec.Testing;

/// <summary>伴走モードで、指定した行（RunRecord.Waiting と同じ表記）の判定を待つ。</summary>
public delegate Judgment Judge(string target, CancellationToken token);

/// <summary>
/// シナリオを実行する。呼び出しごとに 準備 → 事前処理 → 前提条件 → 手順（自動確認・判定）→ DB 照合 → 事後条件 → 事後処理 の順に進める。
/// 記録の変更は record をロックして行うため、実行中の記録を別のスレッドから読める。
/// </summary>
public static class Runner
{
    public const string Auto = "auto", Guided = "guided";

    public static readonly JsonSerializerOptions Json = RunRecordFile.Json;

    public static RunRecord Create<TSystem>(ScenarioPlan<TSystem> plan, string mode, string runs)
    {
        if (mode is not (Auto or Guided)) throw new InvalidOperationException("モードは auto か guided です。");
        if (plan.Mode != null && plan.Mode != mode)
            throw new InvalidOperationException("このテストは、指定したモードでは実行できません。");
        var record = RunRecord.From(plan);
        record.Mode = mode;
        record.Status = "実行中";
        record.StartedAt = DateTimeOffset.Now;
        record.Environment = RunEnvironment.Current();
        // 複数の PC で同時に始めた実行も区別できるように、乱数を加える。
        record.Id = $"{record.StartedAt:yyyyMMdd-HHmmss}-{RandomNumberGenerator.GetHexString(8, lowercase: true)}-{plan.Id}";
        Directory.CreateDirectory(System.IO.Path.Combine(runs, record.Id));
        return record;
    }

    public static void Run<TSystem>(RunRecord record, ScenarioPlan<TSystem> plan, ISystemFactory<TSystem> factory,
        string directory, Judge? judge, CancellationToken token, bool keepEvidence = false, ManualResetEventSlim? resume = null)
    {
        void Update(Action change) { lock (record) change(); }
        string File(string name) => System.IO.Path.Combine(directory, name);
        // 画面を操作しないテストでは、録画する側が画像を作らない。
        string? Saved(string name) => System.IO.File.Exists(File(name)) ? name : null;

        TSystem system = default!;
        IEvidenceRecorder? recorder = null;
        bool started = false, cancelled = false, error = false;
        int current = -1;                              // 実行中の呼び出し。最後まで進めば -1
        var cleaned = new bool[plan.Calls.Count];      // 事後処理を実行した（または試みた）呼び出し
        foreach (var call in plan.Calls) call.Output.Clear();

        // 一時停止中（resume がリセットされている間）は、次の手順や事前処理に進まずに待つ。
        void Checkpoint()
        {
            token.ThrowIfCancellationRequested();
            if (resume == null || resume.IsSet) return;
            recorder?.Pause();
            Update(() => record.Paused = true);
            try { resume.Wait(token); }
            finally
            {
                Update(() => record.Paused = false);
                recorder?.Resume();
            }
        }

        long WaitUntilReady(Func<bool> ready, long since)
        {
            const int limitSeconds = 10;
            var watch = Stopwatch.StartNew();
            while (true)
            {
                long checkStarted = Stopwatch.GetTimestamp();
                if (ready()) return since;
                if (watch.Elapsed.TotalSeconds > limitSeconds) throw new TimeoutException($"{limitSeconds}秒待っても、画像を撮る条件（CaptureWhen）を満たしませんでした。");
                // 条件成立を確認する直前に届いた画像も使えるよう、最後に未成立だった時刻を渡す。
                since = checkStarted;
                Thread.Sleep(20);
            }
        }

        Judgment Wait(string target)
        {
            recorder!.Pause();
            Update(() => record.Waiting = target);
            try { return judge!(target, token) with { Time = DateTimeOffset.Now }; }
            finally
            {
                Update(() => record.Waiting = null);
                recorder.Resume();
            }
        }

        void Procedure(ProcedureRecord r, Action run, string failure)
        {
            try
            {
                run();
                Update(() => { r.Status = "ok"; r.Time = DateTimeOffset.Now; });
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Update(() => { r.Status = "ng"; r.Error = Message(e); r.Time = DateTimeOffset.Now; });
                throw new StopRun(failure, infrastructure: true);
            }
        }

        // 呼び出しの間のアカウント切り替え。手順と同じく前後の画像と動画の区間を残す。
        void Switch(ProcedureRecord r, string name, Action run, string failure)
        {
            string before = name + "-before.png", after = name + "-after.png";
            recorder!.Restore();
            recorder.SaveStill(File(before));
            Update(() => { r.Start = recorder.Seconds; r.Before = Saved(before); });
            long operated = Stopwatch.GetTimestamp();
            try { Procedure(r, run, failure); }
            finally { Update(() => r.End = recorder.Seconds); }
            recorder.WaitForChange(operated, ready: false);
            recorder.SaveStill(File(after));
            Update(() => { r.After = Saved(after); r.End = recorder.Seconds; });
        }

        void Condition(ProcedureRecord r, string row, Check<TSystem> check, string failure)
        {
            Observation[] observations;
            try { observations = check.Run(system); }
            catch (Exception e)
            {
                Update(() => { r.Status = "ng"; r.Error = Message(e); r.Time = DateTimeOffset.Now; });
                throw new StopRun(failure);
            }
            if (check.Confirm != null) observations = check.Confirm(system, Wait(row));
            Update(() => { r.Observations = observations; r.Status = observations.All(o => o.Passed) ? "ok" : "ng"; r.Time = DateTimeOffset.Now; });
            if (r.Status == "ng") throw new StopRun(failure);
        }

        // 呼び出しの事後処理をすべて試みる。失敗しても残りの事後処理は続ける。
        bool Cleanup(int index)
        {
            cleaned[index] = true;
            bool ok = true;
            var cleanups = plan.Calls[index].Feature.Cleanups;
            for (int i = 0; i < cleanups.Count; i++)
            {
                var r = record.Calls[index].After[i + 1];
                try { cleanups[i].Run(system); Update(() => { r.Status = "ok"; r.Time = DateTimeOffset.Now; }); }
                catch (Exception e) { ok = false; Update(() => { r.Status = "ng"; r.Error = Message(e); r.Time = DateTimeOffset.Now; }); }
            }
            return ok;
        }

        void Call(int index)
        {
            var call = plan.Calls[index];
            var feature = call.Feature;
            var r = record.Calls[index];
            string name = plan.Calls.Count > 1 ? $"{feature.Id} の" : "";
            Update(() => r.Start = recorder!.Seconds);

            for (int i = 0; i < call.Setups.Count; i++)
            {
                Checkpoint();
                var setup = call.Setups[i];
                Procedure(r.Setups[i], () => setup.Run(system), $"準備「{setup.Title}」を実行できませんでした。");
            }
            var input = call.Value();
            feature.Bind(input);
            if (input is not None) Update(() => r.Input = input);

            for (int i = 0; i < feature.Preparations.Count; i++)
            {
                Checkpoint();
                var preparation = feature.Preparations[i];
                if (!r.Before[i].Enabled)
                {
                    var skipped = r.Before[i];
                    Update(() => skipped.Time = DateTimeOffset.Now);
                    continue;
                }
                string failure = $"{name}事前処理「{preparation.Title}」を実行できませんでした。";
                if (preparation.Kind == "account" && index > 0) Switch(r.Before[i], $"c{index}-account", () => preparation.Run(system), failure);
                else Procedure(r.Before[i], () => preparation.Run(system), failure);
            }
            Condition(r.Before[^1], $"c{index}-before-{r.Before.Count - 1}", feature.Given, $"{name}前提条件を満たしていません。");

            for (int i = 0; i < feature.Steps.Count; i++)
            {
                Checkpoint();
                var step = feature.Steps[i];
                var s = r.Steps[i];
                string before = $"{s.Number:00}-before.png", after = $"{s.Number:00}-after.png";
                // 最小化されたままでは画面が届かず、画像と動画が止まるため、操作の前に元に戻す。
                recorder!.Restore();
                if (i == 0) recorder.Settle();
                recorder.SaveStill(File(before));
                Update(() => { s.Start = recorder.Seconds; s.Before = Saved(before); });
                Observation[] observations;
                try
                {
                    long operated = Stopwatch.GetTimestamp();
                    step.Do(system);
                    long since = step.Ready == null ? operated : WaitUntilReady(() => step.Ready(system), operated);
                    recorder.WaitForChange(since, step.Ready != null);
                    recorder.SaveStill(File(after));
                    observations = step.Check(system);
                }
                catch (Exception e)
                {
                    Update(() => { s.Status = "ng"; s.Error = Message(e); s.End = recorder.Seconds; s.Time = DateTimeOffset.Now; });
                    throw new StopRun($"手順 {s.Number} の操作または確認ができませんでした。");
                }
                bool automatic = observations.All(o => o.Passed);
                Update(() => { s.After = Saved(after); s.End = recorder.Seconds; s.Observations = observations; s.Time = DateTimeOffset.Now; });
                // 伴走モードでは判定を受け取るまで結果を確定しない。
                var judgment = record.Mode == Guided ? Wait("step-" + s.Number) : null;
                Update(() => { s.Judgment = judgment; s.Status = automatic && judgment?.Passed != false ? "ok" : "ng"; });

                if (step.Database is { } verification && r.Database is { } db)
                {
                    DatabaseComparison comparison;
                    try { comparison = DatabaseComparison.Compare(verification.Tables, verification.Expected(system), verification.Actual(system)); }
                    catch (Exception e) { throw new StopRun("DB 照合を実行できませんでした。" + Message(e), infrastructure: true); }
                    Update(() => db.Comparison = comparison);
                    var dbJudgment = record.Mode == Guided ? Wait("database") : null;
                    Update(() =>
                    {
                        db.Judgment = dbJudgment;
                        db.Status = comparison.Differences == 0 && dbJudgment?.Passed != false ? "ok" : "ng";
                    });
                    // 差分があれば、目視の判定にかかわらず後続に進まない。
                    if (comparison.Differences > 0) throw new StopRun($"DB 照合で差分が {comparison.Differences} 件ありました。");
                }
                if (plan.StopOnFailure && s.Status == "ng") throw new StopRun($"手順 {s.Number} が不合格のため停止しました。");
            }

            Condition(r.After[0], $"c{index}-after-0", feature.Then, $"{name}事後条件を満たしていません。");
            var output = feature.Output(system);
            call.Output.Set(output);
            Update(() => { if (output is not None) r.Output = output; r.End = recorder!.Seconds; });
            if (!call.Settings.Cleanup)
                Update(() => { foreach (var skipped in r.After.Skip(1)) skipped.Time = DateTimeOffset.Now; });
            if (call.Settings.Cleanup && !Cleanup(index))
                throw new StopRun($"{name}事後処理を実行できませんでした。", infrastructure: true);
            Update(() => r.Status = Passed(r) ? "ok" : "ng");
        }

        try
        {
            try
            {
                system = factory.Start();
                started = true;
                recorder = factory.Record(system, directory);
            }
            catch (Exception e)
            {
                throw new StopRun("アプリを起動できませんでした。" + Message(e), infrastructure: true);
            }
            for (int i = 0; i < plan.Calls.Count; i++)
            {
                current = i;
                Call(i);
            }
            current = -1;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            Update(() => record.Failure = "実行を中断しました。");
        }
        catch (StopRun e)
        {
            error = e.Infrastructure;
            Update(() => record.Failure = e.Message);
        }
        catch (Exception e)
        {
            error = true;
            Update(() => record.Failure = "実行エラー: " + Message(e));
        }

        // 停止・中断したら、実行中とそれ以降の呼び出しのうち事後処理が有効なものを1回だけ実行する。
        double end = recorder?.Seconds ?? 0;
        if (current >= 0)
        {
            var stopped = record.Calls[current];
            Update(() => { stopped.End ??= end; stopped.Status = "ng"; });
            if (started)
            {
                for (int i = current; i < plan.Calls.Count; i++)
                    if (plan.Calls[i].Settings.Cleanup && !cleaned[i] && !Cleanup(i)) error = true;
            }
        }
        recorder?.Stop();
        if (started)
        {
            try { factory.Stop(system); }
            catch (Exception e) { error = true; Update(() => record.Failure ??= "アプリを終了できませんでした。" + Message(e)); }
        }

        bool passed = !cancelled && !error && record.Failure == null && record.Calls.All(c => c.Status == "ok");
        string status = cancelled ? "中断" : error ? "エラー" : passed ? "合格" : "不合格";

        // 画像と動画は、不合格・中断した呼び出しの分だけ残す。全件合格なら何も残さない。
        // keepEvidence ならすべて残し、仕様書のプレビューに使う実行全体の動画も残す。
        if (keepEvidence && recorder != null && end > 0)
        {
            recorder.SaveClip(0, end, File("movie.webm"));
            Update(() => record.Movie = "movie.webm");
        }
        foreach (var call in record.Calls)
        {
            if (keepEvidence || (!passed && call.Status == "ng"))
            {
                if (recorder != null && call.End > call.Start)
                {
                    string movie = call.Scenario + ".webm";
                    recorder.SaveClip(call.Start!.Value, call.End!.Value, File(movie));
                    Update(() => call.Movie = movie);
                }
                continue;
            }
            foreach (var s in call.Steps)
            {
                if (s.Before != null) System.IO.File.Delete(File(s.Before));
                if (s.After != null) System.IO.File.Delete(File(s.After));
                Update(() => s.Before = s.After = null);
            }
            foreach (var p in call.Before)
            {
                if (p.Before != null) System.IO.File.Delete(File(p.Before));
                if (p.After != null) System.IO.File.Delete(File(p.After));
                Update(() => p.Before = p.After = null);
            }
        }
        recorder?.Dispose();

        Update(() =>
        {
            record.Status = status;
            record.FinishedAt = DateTimeOffset.Now;
            RunRecordFile.Write(directory, JsonSerializer.Serialize(record, Json));
        });
    }

    private static bool Passed(CallRecord r) =>
        r.Setups.Concat(r.Before).Concat(r.After).All(p => p.Status != "ng") &&
        r.Steps.All(s => s.Status == "ok") && r.Database?.Status is null or "ok";

    private static string Message(Exception e) => $"{e.GetType().Name}: {e.Message.Split('\n')[0].Trim()}";

    private sealed class StopRun(string message, bool infrastructure = false) : Exception(message)
    {
        public bool Infrastructure { get; } = infrastructure;
    }
}
