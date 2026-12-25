namespace BizSpec.Testing;

/// <summary>
/// 実行記録。runs/&lt;開始日時&gt;-&lt;乱数&gt;-&lt;シナリオID&gt;/record.json に保存する。
/// 未実行の記録（Status が null）は仕様書の表示にも使う。機能の単独実行は呼び出し1件の記録になる。
/// </summary>
public sealed class RunRecord
{
    public string? Id { get; set; }
    public required string Scenario { get; init; }
    public required string Title { get; init; }
    public required string Goal { get; init; }

    /// <summary>業務の前提条件と事後条件。機能の単独実行では null で、呼び出しの行に表示する。</summary>
    public string? Given { get; init; }
    public string? Then { get; init; }

    /// <summary>bizspec のモデルのテストケースと、その指紋。モデルを持たないテストプロジェクトでは null。</summary>
    public string? CaseId { get; set; }
    public string? Fingerprint { get; set; }
    public string? DefinitionFingerprint { get; set; }

    /// <summary>実行したモード。未実行の記録では、使えるモード（どちらでもよければ null）。</summary>
    public string? Mode { get; set; }
    public string? Status { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public RunEnvironment? Environment { get; set; }

    /// <summary>後続に進めなくなった理由。</summary>
    public string? Failure { get; set; }

    /// <summary>伴走モードで判定を待っている行。"step-3"、"database"、"c0-before-1"（最初の呼び出しの前提条件）など。</summary>
    public string? Waiting { get; set; }

    /// <summary>一時停止中。手順や事前処理の区切りで止まり、その間は録画しない。</summary>
    public bool Paused { get; set; }

    /// <summary>
    /// 実行全体の動画。証跡をすべて残した実行（--keep-evidence）だけにある。手順の Start・End はこの動画の秒数で、
    /// アプリは仕様書のプレビュー（手順ごとの画面と動画）にこの記録を使う。
    /// </summary>
    public string? Movie { get; set; }

    public required List<CallRecord> Calls { get; init; }

    public static RunRecord From<TSystem>(ScenarioPlan<TSystem> plan)
    {
        // 手順の番号は業務全体の通し番号にする。
        int offset = 0;
        var calls = new List<CallRecord>();
        foreach (var call in plan.Calls)
        {
            calls.Add(CallRecord.From(call, offset));
            offset += call.Feature.Steps.Count;
        }
        return new()
        {
            Scenario = plan.Id, Title = plan.Title, Goal = plan.Goal,
            Given = plan.Given, Then = plan.Then, Mode = plan.Mode, Calls = calls
        };
    }
}

/// <summary>機能の呼び出し1件の記録。Status は ok・ng・null（未実行）。</summary>
public sealed class CallRecord
{
    public required string Scenario { get; init; }
    public required string Title { get; init; }
    public string? CaseId { get; set; }
    public string? Fingerprint { get; set; }

    /// <summary>業務の実行設定で表に出す短い名前。</summary>
    public string? Short { get; init; }

    /// <summary>この呼び出しに使う実行設定。</summary>
    public required CallSettings Settings { get; init; }

    /// <summary>前の機能から引き継ぐ値の説明と、実行時の値。</summary>
    public string? InputText { get; init; }
    public object? Input { get; set; }

    public required List<ProcedureRecord> Setups { get; init; }
    public required List<ProcedureRecord> Before { get; init; }
    public required List<StepRecord> Steps { get; init; }
    public DatabaseRecord? Database { get; init; }
    public required List<ProcedureRecord> After { get; init; }
    public object? Output { get; set; }
    public string? Status { get; set; }

    /// <summary>呼び出しの開始と終了。録画全体での秒数。</summary>
    public double? Start { get; set; }
    public double? End { get; set; }

    /// <summary>失敗した呼び出しだけに残す動画。Start から End までを切り出したもの。</summary>
    public string? Movie { get; set; }

    internal static CallRecord From<TSystem>(CallPlan<TSystem> call, int offset)
    {
        var feature = call.Feature;
        var verified = call.VerifyDatabase ? feature.Steps.FirstOrDefault(s => s.Database != null) : null;
        return new()
        {
            Scenario = feature.Id, Title = feature.Title, Short = feature.Short, InputText = call.Input, Settings = call.Settings,
            Setups = [.. call.Setups.Select(s => new ProcedureRecord("prepare", s.Title) { Expected = s.Expected })],
            Before =
            [
                .. feature.Preparations.Select(p => new ProcedureRecord(p.Kind, p.Title) { Person = p.Person, Enabled = call.Enabled(p) }),
                new("given", feature.Given.Text)
            ],
            Steps = [.. feature.Steps.Select(s => new StepRecord(s.Number + offset, s.Title, s.Action, s.Expected, s.Group))],
            Database = verified == null ? null : new DatabaseRecord(verified.Number + offset, verified.Database!.Title,
                string.Join("・", verified.Database.Tables.Select(t => t.Name)) + "の行と各列の値が一致する。"),
            After =
            [
                new("then", feature.Then.Text),
                .. feature.Cleanups.Select(p => new ProcedureRecord(p.Kind, p.Title) { Enabled = call.Settings.Cleanup })
            ]
        };
    }
}

/// <summary>Kind は prepare・initialize・account・given・then・cleanup。Status は ok・ng・null（未実行）。</summary>
public sealed class ProcedureRecord(string kind, string title)
{
    public string Kind { get; } = kind;
    public string Title { get; } = title;

    /// <summary>業務の準備で表示する内容。</summary>
    public string? Expected { get; init; }

    /// <summary>アカウント切り替えの相手。</summary>
    public string? Person { get; init; }

    /// <summary>実行設定で省略した処理は false。</summary>
    public bool Enabled { get; init; } = true;

    public string? Status { get; set; }
    public Observation[]? Observations { get; set; }
    public string? Error { get; set; }

    /// <summary>実行または省略した日時。</summary>
    public DateTimeOffset? Time { get; set; }

    /// <summary>
    /// 2件目以降の呼び出しでのアカウント切り替えだけが持つ、切り替え前後の画像と録画全体での秒数。
    /// 手順と同じく画像と動画で確認できるようにし、手順番号と目視判定の対象からは外す。
    /// </summary>
    public string? Before { get; set; }
    public string? After { get; set; }
    public double? Start { get; set; }
    public double? End { get; set; }
}

public sealed class StepRecord(int number, string title, string action, string expected, string? group)
{
    public int Number { get; } = number;
    public string Title { get; } = title;
    public string Action { get; } = action;
    public string Expected { get; } = expected;
    public string? Group { get; } = group;
    public string? Status { get; set; }
    public Observation[]? Observations { get; set; }
    public Judgment? Judgment { get; set; }
    public string? Error { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    public double? Start { get; set; }
    public double? End { get; set; }

    /// <summary>操作と確認を終えた日時。</summary>
    public DateTimeOffset? Time { get; set; }
}

public sealed class DatabaseRecord(int afterStep, string title, string expected)
{
    public int AfterStep { get; } = afterStep;
    public string Title { get; } = title;
    public string Expected { get; } = expected;
    public string? Status { get; set; }
    public DatabaseComparison? Comparison { get; set; }
    public Judgment? Judgment { get; set; }
}

/// <summary>目視判定。Time は判定を受け取った日時。</summary>
public sealed record Judgment(bool Passed, string? Comment)
{
    public DateTimeOffset? Time { get; init; }
}
