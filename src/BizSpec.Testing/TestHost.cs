using System.Reflection;

namespace BizSpec.Testing;

/// <summary>bizspec のモデルとの対応。モデルを持たないテストプロジェクトでは使わない。</summary>
/// <param name="Definitions">具体的なテスト定義の JSON を返す。引数は、保存済みの実行設定を反映したシナリオ。</param>
/// <param name="Identify">記録に、対応するテストケースの ID と指紋を設定する。実行できない設定なら例外を投げる。</param>
public sealed record TestModel<TSystem>(
    Func<IReadOnlyList<ScenarioPlan<TSystem>>, string> Definitions, Action<RunRecord, ScenarioPlan<TSystem>> Identify);

/// <summary>
/// テストプロジェクトの Main から呼ぶ。
///   run &lt;ID&gt; [--keep-evidence] : 自動モードで実行する。終了コードは 0（合格）、1（不合格）、2（中断・実行エラー）。
///                              --keep-evidence を付けると、合格した呼び出しの画像と動画も残す
///   definitions &lt;ファイル&gt;    : モデルに対応する具体的なテスト定義を書き出す
///   connect &lt;パイプ名&gt; [&lt;ひな形&gt;] : アプリから起動されたときに、要求をパイプで受け取る
/// いずれも bizspec.testing.json のグループと実行設定を使う。実行記録はカレントフォルダーの runs に保存する。
/// </summary>
public static class TestHost
{
    /// <summary>実行ファイルと同じアセンブリのシナリオを使う。</summary>
    public static int Run<TSystem>(string[] args, ISystemFactory<TSystem> factory, TestModel<TSystem>? model = null) =>
        Run(args, factory, Assembly.GetEntryAssembly()!.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IScenario<TSystem>).IsAssignableFrom(t))
            .Select(t => ((IScenario<TSystem>)Activator.CreateInstance(t)!).Describe()), model);

    public static int Run<TSystem>(string[] args, ISystemFactory<TSystem> factory, IEnumerable<ScenarioPlan<TSystem>> scenarios,
        TestModel<TSystem>? model = null)
    {
        var plans = scenarios.OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
        var service = new TestService<TSystem>(plans, new RunSettings(Assembly.GetEntryAssembly()!), factory, model, Path.GetFullPath("runs"));
        switch (args)
        {
            case ["connect", var pipe, ..]:
                return Connection.Serve(service, pipe);
            case ["definitions", var file] when model != null:
                File.WriteAllText(file, service.Definitions());
                return 0;
            case ["run", var id, .. var options] when options is [] or ["--keep-evidence"]:
                RunRecord record;
                try { record = service.RunUnattended(id, keepEvidence: options.Length > 0); }
                catch (InvalidOperationException error)
                {
                    Console.Error.WriteLine(error.Message);
                    return 2;
                }
                Report(record);
                return record.Status switch { "合格" => 0, "不合格" => 1, _ => 2 };
            default:
                Console.Error.WriteLine("使い方: run <ID> [--keep-evidence]" + (model == null ? "" : " | definitions <ファイル>"));
                return 2;
        }
    }

    private static void Report(RunRecord record)
    {
        static string Mark(ProcedureRecord p) => p.Enabled ? Status(p.Status) : "省略";
        static string Status(string? status) => status switch { "ok" => "合格", "ng" => "不合格", _ => "未実行" };
        static void Line(string mark, string text, string? error) => Console.WriteLine($"  {mark,-4} {text}{(error == null ? "" : "　" + error)}");
        Console.WriteLine($"{record.Scenario}　{record.Title}");
        foreach (var call in record.Calls)
        {
            foreach (var p in call.Setups) Line(Mark(p), "準備　" + p.Title, p.Error);
            if (record.Calls.Count > 1) Console.WriteLine($"  [{call.Scenario}　{call.Title}]");
            foreach (var p in call.Before) Line(Mark(p), p.Title, p.Error);
            foreach (var s in call.Steps)
            {
                Line(Status(s.Status), $"{s.Number}. {s.Title}", s.Error);
                foreach (var o in s.Observations?.Where(o => !o.Passed) ?? [])
                    Console.WriteLine($"         {o.Name}: 期待値 {o.Expected}　実際 {o.Actual}");
                if (call.Database is { } db && db.AfterStep == s.Number && db.Status != null)
                    Line(Status(db.Status), $"{db.Title}　差分 {db.Comparison?.Differences ?? 0} 件", null);
            }
            foreach (var p in call.After) Line(Mark(p), p.Title, p.Error);
        }
        Console.WriteLine($"結果: {record.Status}{(record.Failure == null ? "" : "　" + record.Failure)}");
        Console.WriteLine($"記録: {Path.Combine("runs", record.Id!)}");
    }
}
