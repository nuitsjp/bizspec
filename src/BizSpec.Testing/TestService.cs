using System.Text.Json;

namespace BizSpec.Testing;

/// <summary>アプリからの要求に応える。テスト仕様書、実行設定とグループの保存、実行、伴走モードの判定を扱う。実行は同時に1件。</summary>
internal sealed class TestService<TSystem>(List<ScenarioPlan<TSystem>> plans, RunSettings settings,
    ISystemFactory<TSystem> factory, TestModel<TSystem>? model, string runs)
{
    private readonly object gate = new();
    private RunRecord? current;
    private CancellationTokenSource? stop;
    // 実行中の一時停止。リセットすると Runner が次の区切りで止まる。
    private readonly ManualResetEventSlim resume = new(true);
    private Thread? running;
    private (string Target, TaskCompletionSource<Judgment> Answer)? waiting;

    /// <summary>実行中なら中断し、事後処理を終えるまで待つ。</summary>
    public void Finish()
    {
        stop?.Cancel();
        running?.Join();
    }

    public Reply Handle(string method, string path, string? body) => (method, path) switch
    {
        ("GET", "definitions") => model == null ? new(404) : new(200, Definitions()),
        ("GET", "project") => Project(),
        ("POST", "settings") => SaveSettings(Read<SettingsRequest>(body)),
        ("POST", "groups") => SaveGroups(Read<GroupsRequest>(body)),
        ("GET", "runs/current") => current == null ? new(204) : Snapshot(current),
        ("POST", "runs") => Start(Read<StartRequest>(body)),
        ("POST", "runs/current/judgment") => Judge(Read<JudgeRequest>(body)),
        ("POST", "runs/current/stop") => Cancel(),
        ("POST", "runs/current/pause") => Pause(true),
        ("POST", "runs/current/resume") => Pause(false),
        _ => new(404)
    };

    public string Definitions() => model!.Definitions([.. plans.Select(settings.Apply)]);

    public RunRecord RunUnattended(string id, bool keepEvidence)
    {
        var plan = settings.Apply(plans.Single(p => p.Id == id));
        var record = Create(plan, Runner.Auto);
        Runner.Run(record, plan, factory, Path.Combine(runs, record.Id!), null, CancellationToken.None, keepEvidence);
        return record;
    }

    private RunRecord Create(ScenarioPlan<TSystem> plan, string mode)
    {
        var record = Runner.Create(plan, mode, runs);
        model?.Identify(record, plan);
        return record;
    }

    // scenarios は保存済みの設定を反映した仕様書。defaults は C# の定義どおりの値（業務のグループは呼び出し先の機能のグループ）。
    private Reply Project()
    {
        lock (gate)
        {
            return Json(new
            {
                scenarios = plans.Select(p => RunRecord.From(settings.Apply(p))),
                defaults = new
                {
                    groups = plans.ToDictionary(p => p.Id, settings.DefaultGroupsOf),
                    calls = plans.ToDictionary(p => p.Id, p => p.Calls.Select(c => c.Settings))
                }
            });
        }
    }

    private Reply SaveSettings(SettingsRequest request)
    {
        var plan = plans.FirstOrDefault(p => p.Id == request.Scenario);
        if (plan == null) return new(404);
        if (plan.Given == null) return new(400, "機能の単独実行は、事前処理と事後処理をすべて行います。");
        if (request.Calls.Length != plan.Calls.Count) return new(400, "呼び出しの数が定義と異なります。");
        var changed = plan.With(request.Calls);
        try { model?.Identify(RunRecord.From(changed), changed); }
        catch (InvalidOperationException error) { return new(400, error.Message); }
        lock (gate) settings.SaveCalls(plan.Id, request.Calls, plan.Calls.Select(c => c.Settings));
        return new(200);
    }

    private Reply SaveGroups(GroupsRequest request)
    {
        var plan = plans.FirstOrDefault(p => p.Id == request.Scenario);
        if (plan == null) return new(404);
        if (request.Groups.Length != plan.Calls.Sum(c => c.Feature.Steps.Count)) return new(400, "手順の数が定義と異なります。");
        var groups = request.Groups.Select(g => string.IsNullOrWhiteSpace(g) ? null : g.Trim()).ToArray();
        lock (gate) settings.SaveGroups(plan.Id, groups, settings.DefaultGroupsOf(plan));
        return new(200);
    }

    private Reply Start(StartRequest request)
    {
        var found = plans.FirstOrDefault(p => p.Id == request.Scenario);
        if (found == null) return new(404);
        if (request.Mode is not (Runner.Auto or Runner.Guided)) return new(400, "モードは auto か guided です。");
        if (found.Mode != null && found.Mode != request.Mode) return new(400, "このテストは、指定したモードでは実行できません。");
        if (request.Settings != null && request.Settings.Length != found.Calls.Count) return new(400, "呼び出しの数が定義と異なります。");
        lock (gate)
        {
            if (current != null && current.FinishedAt == null) return new(409, "別のシナリオを実行中です。");
            // 再実行では記録時の実行設定を使う。指定がなければ保存済みの設定。
            var plan = settings.Apply(found).With(request.Settings);
            var record = Create(plan, request.Mode);
            var cancel = new CancellationTokenSource();
            resume.Set();
            current = record;
            stop = cancel;
            running = new Thread(() => Runner.Run(record, plan, factory, Path.Combine(runs, record.Id!), Wait, cancel.Token, request.KeepEvidence, resume))
            {
                IsBackground = true, Name = "BizSpec run " + record.Id
            };
            running.Start();
            return Json(new { id = record.Id });
        }
    }

    // 判定を受け取るまで実行スレッドを止める。停止ボタンで中断する。
    private Judgment Wait(string target, CancellationToken token)
    {
        var answer = new TaskCompletionSource<Judgment>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate) waiting = (target, answer);
        try { return answer.Task.WaitAsync(token).GetAwaiter().GetResult(); }
        finally { lock (gate) if (waiting?.Answer == answer) waiting = null; }
    }

    private Reply Judge(JudgeRequest request)
    {
        lock (gate)
        {
            // 自動確認のないテストでは、実測内容がないと合格の根拠が残らない。
            if (plans.Find(p => p.Id == current?.Scenario)?.Mode == Runner.Guided && string.IsNullOrWhiteSpace(request.Comment))
                return new(400, "実測内容を入力してください。");
            if (waiting is not { } w || w.Target != request.Target) return new(409, "判定を待っている行ではありません。");
            waiting = null;
            w.Answer.SetResult(new(request.Passed, string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim()));
        }
        return new(200);
    }

    private Reply Pause(bool paused)
    {
        if (paused) resume.Reset(); else resume.Set();
        return new(200);
    }

    private Reply Cancel()
    {
        stop?.Cancel();
        return new(200);
    }

    private static Reply Snapshot(RunRecord record)
    {
        lock (record) return Json(record);
    }

    private static Reply Json(object value) => new(200, JsonSerializer.Serialize(value, Runner.Json));

    private static T Read<T>(string? body) => JsonSerializer.Deserialize<T>(body ?? "null", Runner.Json)
        ?? throw new ArgumentException("要求の本文がありません。");

    internal sealed record StartRequest(string Scenario, string Mode, CallSettings[]? Settings, bool KeepEvidence);
    internal sealed record SettingsRequest(string Scenario, CallSettings[] Calls);
    internal sealed record GroupsRequest(string Scenario, string?[] Groups);
    internal sealed record JudgeRequest(string Target, bool Passed, string? Comment);
}

/// <summary>要求への応答。Text は JSON か、失敗の理由。</summary>
internal readonly record struct Reply(int Status, string? Text = null);
