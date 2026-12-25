using System.Runtime.InteropServices;
using System.Reflection;

namespace BizSpec.Testing;

/// <summary>
/// テストプロジェクトの Main から呼ぶ。実行ファイルと同じアセンブリのシナリオを読み込む。
///   引数なし            : Studio のウィンドウを開く
///   run &lt;ID&gt; [--mode auto] [--keep-evidence] : 無人実行する。終了コードは 0（合格）、1（不合格）、2（中断・実行エラー）。
///                         --keep-evidence を付けると、合格した呼び出しの画像と動画も残す
///   project &lt;ファイル&gt;   : Studio が表示する仕様書（分類、手順、実行設定と、それぞれの既定値）を JSON で書き出す
///   connect &lt;パイプ名&gt;  : アプリから起動されたときに、画面からの要求をパイプで受け取る
/// いずれも bizspec.testing.json の分類、グループ、実行設定を使う。
/// 実行記録はカレントフォルダーの runs に保存する。
/// </summary>
public static class TestHost
{
    /// <param name="levels">分類名。階層の順に並べる。各シナリオの Path はこの数以下にする。Studio で変えられる。</param>
    /// <param name="definitions">bizspec のモデルに対応する、具体的なテスト定義の JSON を返す。アプリが結果を仕様書と照合するのに使う。</param>
    public static int Run<TSystem>(string[] args, ISystemFactory<TSystem> factory, string[] levels, Func<string>? definitions = null)
    {
        var assembly = Assembly.GetEntryAssembly()!;
        var plans = assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IScenario<TSystem>).IsAssignableFrom(t))
            .Select(t => ((IScenario<TSystem>)Activator.CreateInstance(t)!).Describe())
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
        var settings = new RunSettings(assembly, levels);
        foreach (var plan in plans) settings.DefaultPathOf(plan);
        string runs = Path.GetFullPath("runs");
        string title = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? assembly.GetName().Name!;

        if (args is ["run", var id, ..])
        {
            string mode = Option(args, "--mode") ?? Runner.Auto;
            if (mode != Runner.Auto)
            {
                Console.Error.WriteLine("コマンドラインでは自動モード（--mode auto）だけを実行できます。伴走モードは Studio で実行してください。");
                return 2;
            }
            var found = plans.FirstOrDefault(p => p.Id == id);
            if (found == null)
            {
                Console.Error.WriteLine($"シナリオ {id} が見つかりません。");
                return 2;
            }
            var plan = settings.Apply(found);
            var record = Runner.Create(plan, mode, runs);
            Runner.Run(record, plan, factory, Path.Combine(runs, record.Id!), null, CancellationToken.None,
                keepEvidence: args.Contains("--keep-evidence"));
            Report(record);
            return record.Status switch { "合格" => 0, "不合格" => 1, _ => 2 };
        }

        var studio = new Studio<TSystem>(title, plans, settings, factory, runs);
        if (args is ["project", var file])
        {
            File.WriteAllText(file, studio.Handle("GET", "project", null).Text);
            return 0;
        }
        Directory.CreateDirectory(runs);
        if (args is ["connect", var pipe, ..]) return Connection.Serve(studio, title, pipe, definitions);
        HideOwnConsole();
        // WPF のウィンドウは STA のスレッドで動かす。テストプロジェクトの Main は STA とは限らない。
        var ui = new Thread(() => new System.Windows.Application().Run(new StudioWindow(title, runs, studio)));
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        return 0;
    }

    // エクスプローラーから開いたときにできた、このプロセスだけのコンソールを閉じる。dotnet run やターミナルから起動したときは残す。
    private static void HideOwnConsole()
    {
        if (GetConsoleProcessList(new uint[2], 2) == 1) FreeConsole();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] list, uint count);

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    private static string? Option(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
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
