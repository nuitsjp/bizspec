using System.Text.Json;
using System.Text.Json.Nodes;

namespace BizSpec.Testing;

/// <summary>画面（wwwroot）からの要求に応える。仕様書の閲覧、実行、伴走モードの判定、実行履歴の確認を扱う。実行は同時に1件。</summary>
internal sealed class Studio<TSystem>(string title, List<ScenarioPlan<TSystem>> plans, RunSettings settings,
    ISystemFactory<TSystem> factory, string runs) : IStudio
{
    private readonly object gate = new();
    private RunRecord? current;
    private CancellationTokenSource? stop;
    // 実行中の一時停止。リセットすると Runner が次の区切りで止まる。
    private readonly ManualResetEventSlim resume = new(true);
    private (string Target, TaskCompletionSource<Judgment> Answer)? waiting;

    /// <summary>実行の開始（true）と終了（false）。実行スレッドから通知する。</summary>
    public event Action<bool>? Running;

    public bool IsRunning
    {
        get { lock (gate) return current != null && current.FinishedAt == null; }
    }

    public void Stop() => stop?.Cancel();

    /// <param name="path">"/api/" に続く部分。</param>
    public Reply Handle(string method, string path, string? body) => (method, path) switch
    {
        ("GET", "project") => Project(),
        ("POST", "settings") => SaveSettings(Read<SettingsRequest>(body)),
        ("POST", "groups") => SaveGroups(Read<GroupsRequest>(body)),
        ("POST", "layout") => SaveLayout(Read<LayoutRequest>(body)),
        ("GET", "runs") => History(),
        ("GET", "runs/current") => current == null ? new(204) : Snapshot(current),
        ("POST", "runs") => Start(Read<StartRequest>(body)),
        ("POST", "runs/current/judgment") => Judge(Read<JudgeRequest>(body)),
        ("POST", "runs/current/stop") => Cancel(),
        ("POST", "runs/current/pause") => Pause(true),
        ("POST", "runs/current/resume") => Pause(false),
        _ => new(404)
    };

    // scenarios は保存済みの設定を反映した仕様書。levels と paths は分類名と、分類名の数に揃えた各シナリオの分類。
    // defaults は C# の定義どおりの値（業務のグループは呼び出し先の機能のグループ）。runs は実行記録の画像と動画の置き場所。
    private Reply Project()
    {
        lock (gate)
        {
            return Json(new
            {
                title,
                runs = StudioWindow.RunsOrigin,
                levels = settings.Levels,
                paths = plans.ToDictionary(p => p.Id, settings.PathOf),
                scenarios = plans.Select(p => RunRecord.From(settings.Apply(p))),
                defaults = new
                {
                    levels = settings.DefaultLevels,
                    paths = plans.ToDictionary(p => p.Id, settings.DefaultPathOf),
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
        if (request.Calls != null && request.Calls.Length != plan.Calls.Count) return new(400, "呼び出しの数が定義と異なります。");
        lock (gate) settings.SaveCalls(plan.Id, request.Calls, plan.Calls.Select(c => c.Settings));
        return new(200);
    }

    private Reply SaveGroups(GroupsRequest request)
    {
        var plan = plans.FirstOrDefault(p => p.Id == request.Scenario);
        if (plan == null) return new(404);
        if (request.Groups != null && request.Groups.Length != plan.Calls.Sum(c => c.Feature.Steps.Count))
            return new(400, "手順の数が定義と異なります。");
        var groups = request.Groups?.Select(g => string.IsNullOrWhiteSpace(g) ? null : g.Trim()).ToArray();
        lock (gate) settings.SaveGroups(plan.Id, groups, settings.DefaultGroupsOf(plan));
        return new(200);
    }

    private Reply SaveLayout(LayoutRequest request)
    {
        var defaults = new RunSettings.Layout(settings.DefaultLevels, plans.ToDictionary(p => p.Id, settings.DefaultPathOf));
        if (request.Levels == null)
        {
            lock (gate) settings.SaveLayout(null, defaults);
            return new(200);
        }
        var levels = request.Levels.Select(l => l.Trim()).ToArray();
        if (levels.Length == 0 || levels.Any(l => l == "") || levels.Distinct().Count() != levels.Length)
            return new(400, "分類名は1つ以上、空白や同じ名前にしないでください。");
        if (request.Paths == null || plans.Any(p => request.Paths.GetValueOrDefault(p.Id)?.Length != levels.Length))
            return new(400, "すべてのシナリオの分類を、分類名と同じ数だけ指定してください。");
        var paths = plans.ToDictionary(p => p.Id, p => request.Paths[p.Id].Select(v => v.Trim()).ToArray());
        lock (gate) settings.SaveLayout(new(levels, paths), defaults);
        return new(200);
    }

    private Reply Start(StartRequest request)
    {
        var found = plans.FirstOrDefault(p => p.Id == request.Scenario);
        if (found == null) return new(404);
        if (request.Mode is not (Runner.Auto or Runner.Guided)) return new(400, "モードは auto か guided です。");
        if (request.Settings != null && request.Settings.Length != found.Calls.Count) return new(400, "呼び出しの数が定義と異なります。");
        if (request.Groups != null && request.Groups.Length != found.Calls.Sum(c => c.Feature.Steps.Count)) return new(400, "グループの数が手順の数と異なります。");
        lock (gate)
        {
            if (current != null && current.FinishedAt == null) return new(409, "別のシナリオを実行中です。");
            // 再実行では記録時の実行設定とグループを使う。指定がなければ保存済みの設定。分類は常に保存済みの設定。
            var plan = settings.Apply(found).With(request.Settings);
            if (request.Groups != null) plan = plan.WithLayout(_ => null, id => id == plan.Id ? request.Groups : null);
            var record = Runner.Create(plan, request.Mode, runs);
            var cancel = new CancellationTokenSource();
            resume.Set();
            current = record;
            stop = cancel;
            new Thread(() =>
            {
                Running?.Invoke(true);
                try { Runner.Run(record, plan, factory, Path.Combine(runs, record.Id!), Wait, cancel.Token, resume: resume); }
                finally { Running?.Invoke(false); }
            })
            {
                IsBackground = true, Name = "BizSpec run " + record.Id
            }.Start();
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
        Stop();
        return new(200);
    }

    // 一覧に自動合格の件数や目視判定の内訳を出すため、記録をそのまま返す。
    private Reply History()
    {
        var items = Directory.EnumerateFiles(runs, "record.json", SearchOption.AllDirectories)
            .Select(file => JsonNode.Parse(File.ReadAllText(file))!)
            .OrderByDescending(n => n["id"]!.GetValue<string>(), StringComparer.Ordinal);
        return Json(items);
    }

    private static Reply Snapshot(RunRecord record)
    {
        lock (record) return Json(record);
    }

    private static Reply Json(object value) => new(200, JsonSerializer.Serialize(value, Runner.Json));

    private static T Read<T>(string? body) => JsonSerializer.Deserialize<T>(body ?? "null", Runner.Json)
        ?? throw new ArgumentException("要求の本文がありません。");

    internal sealed record StartRequest(string Scenario, string Mode, CallSettings[]? Settings, string?[]? Groups);
    internal sealed record SettingsRequest(string Scenario, CallSettings[]? Calls);
    internal sealed record GroupsRequest(string Scenario, string?[]? Groups);
    internal sealed record LayoutRequest(string[]? Levels, Dictionary<string, string[]>? Paths);
    internal sealed record JudgeRequest(string Target, bool Passed, string? Comment);
}

/// <summary>Studio のウィンドウから使う操作。シナリオの型に依存しない。</summary>
internal interface IStudio
{
    Reply Handle(string method, string path, string? body);
    bool IsRunning { get; }
    void Stop();
    event Action<bool>? Running;
}

/// <summary>画面への応答。Text は JSON か、失敗の理由。</summary>
internal readonly record struct Reply(int Status, string? Text = null);
