using BizSpec.Yaml.Loading;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BizSpec.Document;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunAsync(args, stdout, stderr, CancellationToken.None).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage(stdout);
            return 0;
        }
        if (args[0] is "-v" or "--version")
        {
            PrintVersion(stdout);
            return 0;
        }

        var command = args[0];
        return command switch
        {
            "init" => RunInit(args[1..], stdout, stderr),
            "export-schemas" => RunExportSchemas(args[1..], stdout, stderr),
            "validate" => RunValidate(args[1..], stdout, stderr),
            "export" => RunExport(args[1..], stdout, stderr),
            "export-uml" => RunUml(args[1..], stdout, stderr, render: false),
            "render-uml" => RunUml(args[1..], stdout, stderr, render: true),
            "export-bpmn" => RunBpmn(args[1..], stdout, stderr, render: false),
            "render-bpmn" => RunBpmn(args[1..], stdout, stderr, render: true),
            "export-template" => RunExportCore(args[1..], stdout, stderr,
                "使い方: bizspec export-template <model-dir> [-o <file.json>]",
                "全シナリオの経路、入力例、確認先と指紋を JSON に出力します。",
                Path.Combine("out", "template.json"), "具体テスト用のひな形", false,
                (_, analysis, file, _, _) =>
                {
                    using var stream = File.Create(file);
                    JsonSerializer.Serialize(stream, TestTemplate.From(analysis), IndentedJsonOptions);
                }),
            "export-tests" => RunExportTests(args[1..], stdout, stderr),
            "export-results-template" => RunExportResultsTemplate(args[1..], stdout, stderr),
            "verify-tests" => RunVerifyTests(args[1..], stdout, stderr),
            "serve" => await RunServeAsync(args[1..], stdout, stderr, ct),
            _ => UnknownCommand(command, stderr),
        };
    }

    private static void PrintVersion(TextWriter writer)
    {
        var assembly = typeof(CliApp).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = !string.IsNullOrWhiteSpace(infoVersion)
            ? infoVersion.Split('+')[0]
            : assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        writer.WriteLine($"bizspec {version}");
    }

    private static int RunExport(string[] args, TextWriter stdout, TextWriter stderr)
    {
        bool site = args.Contains("--site");
        return RunExportCore(
            args, stdout, stderr,
            usage: "使い方: bizspec export <model-dir> [-o <output-file.html>] [--site [-o <output-dir>]] [--definitions <file.json>] [--results <file.json|.csv|folder>] [--baseline <model-dir>] [--prime-paths]",
            description: "論理モデルを検証し、配布用の単一自己完結 HTML 仕様書を書き出します（既定: out/spec.html）。\n--site を付けると、Web サーバーに置くファイル一式を書き出します（既定: out/site）。",
            defaultOutput: site ? Path.Combine("out", "site") : Path.Combine("out", "spec.html"),
            what: site ? "Web 用の仕様書" : "単一 HTML 仕様書",
            loadImages: true,
            write: (model, analysis, file, results, baseline) =>
            {
                var builder = new SingleFileHtmlBuilder(args.Contains("--prime-paths"));
                if (site) WriteSite(file, saveMedia => builder.ExportToFile(model, file, analysis, results, baseline, saveMedia));
                else builder.ExportToFile(model, file, analysis, results, baseline);
            },
            allowReview: true,
            fileInDirectory: site ? "index.html" : null);
    }

    private static int RunExportTests(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunExportCore(
            args, stdout, stderr,
            usage: "使い方: bizspec export-tests <model-dir> [-o <output-file.csv>]",
            description: "業務、マニュアル作業、システムの各シナリオを手順ごとに CSV に書き出します（既定: out/test-cases.csv）。",
            defaultOutput: Path.Combine("out", "test-cases.csv"),
            what: "テストケース",
            loadImages: false,
            write: (model, analysis, file, _, _) => TestCaseCsvBuilder.ExportToFile(model, file, analysis));

    private static int RunExportResultsTemplate(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunExportCore(
            args, stdout, stderr,
            usage: "使い方: bizspec export-results-template <model-dir> [-o <file.json|file.csv>]",
            description: "全テストケースの結果を skipped にした雛形を作成します。既存ファイルは上書きしません。",
            defaultOutput: Path.Combine("out", "test-results.json"),
            what: "実テスト結果の雛形",
            loadImages: false,
            write: (model, analysis, file, _, _) =>
            {
                var tests = analysis.Tests.Cases;
                switch (Path.GetExtension(file).ToLowerInvariant())
                {
                    case ".json":
                        using (var stream = File.Create(file))
                            JsonSerializer.Serialize(stream, new
                            {
                                results = tests.Select(t => new { id = t.Id, status = "skipped", fingerprint = t.Fingerprint, note = "" }),
                            }, IndentedJsonOptions);
                        break;
                    case ".csv":
                        using (var writer = new StreamWriter(file, append: false, Encoding.UTF8))
                        {
                            writer.Write("id,status,fingerprint,note\r\n");
                            foreach (var test in tests) writer.Write($"{test.Id},skipped,{test.Fingerprint},\r\n");
                        }
                        break;
                    default:
                        throw new ArgumentException("拡張子は .json または .csv を指定してください。");
                }
            },
            overwrite: false);

    private static int RunVerifyTests(string[] args, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec verify-tests <model-dir> [--definitions <file.json>] --results <results.json|results.csv|folder>";
        if (TryHandleHelp(args, stdout, usage, "論理モデルのテストケース ID と実テスト結果（JSON/CSV）を突き合わせ、未対応・孤立ID・失敗・スキップ・重複を検出します。"))
            return 0;

        string? modelDir = null;
        string? resultsFile = null;
        string? definitions = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--definitions" || args[i].StartsWith("--definitions=", StringComparison.Ordinal))
            {
                var parts = args[i].Split('=', 2);
                var value = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                if (definitions != null || string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
                {
                    stderr.WriteLine(usage);
                    return 2;
                }
                definitions = value;
                continue;
            }
            if (resultsFile != null && (args[i] is "-r" or "--results" || args[i].StartsWith("--results=", StringComparison.Ordinal)))
            {
                stderr.WriteLine("--results は一度だけ指定してください。");
                return 2;
            }
            if (args[i] is "-r" or "--results")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    stderr.WriteLine("オプション -r / --results には実テスト結果ファイルのパスが必要です。");
                    return 2;
                }
                resultsFile = args[++i];
            }
            else if (args[i].StartsWith("--results=", StringComparison.Ordinal))
            {
                var value = args[i]["--results=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    stderr.WriteLine("オプション --results には実テスト結果ファイルのパスが必要です。");
                    return 2;
                }
                resultsFile = value;
            }
            else if (!TryAcceptPositionalArg(args[i], ref modelDir, stderr))
            {
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(modelDir) || string.IsNullOrWhiteSpace(resultsFile))
        {
            stderr.WriteLine(usage);
            return 2;
        }

        var validation = LoadValidateAndReport(modelDir, loadImages: false, stdout, stderr);
        if (!validation.IsValid)
        {
            stderr.WriteLine($"構造エラーがあるため実テスト結果を突き合わせられません（{validation.Errors.Count} 件のエラー）。");
            return 1;
        }

        IReadOnlyList<TestResultEntry> entries;
        try
        {
            var concrete = definitions is null ? null : new ConcreteReview(validation.Analysis!, definitions);
            entries = ConcreteResults.Load(resultsFile, concrete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            stderr.WriteLine($"実テスト結果ファイルを読み込めませんでした: {ex.Message}");
            return 1;
        }

        var report = TestResultVerifier.Verify(validation.Analysis!.Tests, entries);
        var summary = $"対象={report.Expected.Count}, 合格={report.Passed.Count}, 失敗={report.Failed.Count}, スキップ={report.Skipped.Count}, 未対応={report.Missing.Count}, 孤立={report.Unexpected.Count}, 重複={report.DuplicateIds.Count}, 再確認が必要={report.Stale.Count}";

        if (report.IsSuccess)
        {
            stdout.WriteLine($"実テスト突合合格: {validation.Model!.Manifest.Name} ({summary})");
            return 0;
        }

        var expectedById = report.Expected.ToDictionary(e => e.Id, StringComparer.Ordinal);
        stderr.WriteLine($"実テスト突合失敗: {validation.Model!.Manifest.Name} ({summary})");
        if (report.Expected.Count == 0)
            stderr.WriteLine("突き合わせるテストケースがありません。モデルのシナリオを確認してください。");
        foreach (var f in report.Failed)
        {
            var meta = expectedById[f.Id];
            var note = f.Note is not null ? $" - {f.Note}" : "";
            stderr.WriteLine($"  [失敗] {f.Id} ({meta.UseCaseName} / {meta.ScenarioName}){note}");
        }
        foreach (var s in report.Skipped)
        {
            var meta = expectedById[s.Id];
            var note = s.Note is not null ? $" - {s.Note}" : "";
            stderr.WriteLine($"  [スキップ] {s.Id} ({meta.UseCaseName} / {meta.ScenarioName}){note}");
        }
        foreach (var stale in report.Stale)
        {
            var meta = expectedById[stale.Id];
            stderr.WriteLine($"  [再確認が必要] {stale.Id} ({meta.UseCaseName} / {meta.ScenarioName})");
        }
        foreach (var m in report.Missing)
        {
            stderr.WriteLine($"  [未対応] {m.Id} ({m.UseCaseName} / {m.ScenarioName})");
        }
        foreach (var u in report.Unexpected)
        {
            var note = u.Note is not null ? $" - {u.Note}" : "";
            stderr.WriteLine($"  [孤立ID] {u.Id} (status={u.Status.ToString().ToLowerInvariant()}){note}");
        }
        foreach (var d in report.DuplicateIds)
        {
            stderr.WriteLine($"  [重複ID] {d}");
        }
        return 1;
    }

    private static int RunExportCore(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        string usage,
        string description,
        string defaultOutput,
        string what,
        bool loadImages,
        Action<BizSpecModel, ModelAnalysisContext, string, TestVerificationReport?, ModelAnalysisContext?> write,
        bool allowReview = false,
        bool overwrite = true,
        string? fileInDirectory = null)
    {
        if (TryHandleHelp(args, stdout, usage, description))
            return 0;

        string? modelDir = null;
        string? resultsFile = null;
        string? baselineDir = null;
        string? definitions = null;
        var outputFile = defaultOutput;
        HashSet<string> supplied = [];

        for (var i = 0; i < args.Length; i++)
        {
            var parts = args[i].Split('=', 2);
            var option = parts[0];
            if (allowReview && args[i] is ("--prime-paths" or "--site"))
                continue;
            if (option is "-o" or "--output" || (allowReview && option is "--results" or "--baseline" or "--definitions"))
            {
                var value = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
                {
                    stderr.WriteLine($"オプション {option} にパスを指定してください。");
                    return 2;
                }

                if (!supplied.Add(option == "-o" ? "--output" : option))
                {
                    stderr.WriteLine($"{option} は一度だけ指定してください。");
                    return 2;
                }
                switch (option)
                {
                    case "--results": resultsFile = value; break;
                    case "--definitions": definitions = value; break;
                    case "--baseline": baselineDir = value; break;
                    default: outputFile = value; break;
                }
            }
            else if (!TryAcceptPositionalArg(args[i], ref modelDir, stderr))
            {
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(modelDir))
        {
            stderr.WriteLine(usage);
            return 2;
        }

        if (fileInDirectory is not null) outputFile = Path.Combine(outputFile, fileInDirectory);

        var result = LoadValidateAndReport(modelDir, loadImages, stdout, stderr);
        if (!result.IsValid)
        {
            stderr.WriteLine($"構造エラーがあるため{what}を書き出せません（{result.Errors.Count} 件のエラー）。");
            return 1;
        }

        ModelAnalysisContext? baseline = null;
        if (baselineDir is not null)
        {
            var baselineResult = SameModelDirectory(modelDir, baselineDir)
                ? result : LoadValidateAndReport(baselineDir, loadImages: false, stdout, stderr);
            if (!baselineResult.IsValid)
            {
                stderr.WriteLine("比較元のモデルに構造エラーがあります。");
                return 1;
            }
            baseline = baselineResult.Analysis!;
        }

        try
        {
            var inputs = ModelInputFiles(modelDir, result.Model!);
            if (baseline is not null && baseline != result.Analysis)
                inputs = inputs.Concat(ModelInputFiles(baselineDir!, baseline.Model));

            TestVerificationReport? report = null;
            if (allowReview)
            {
                if (definitions is not null) inputs = inputs.Append(definitions);
                if (resultsFile is not null) inputs = inputs.Append(resultsFile);
                var review = ConcreteResults.ForDisplay(result.Analysis!, definitions, resultsFile);
                inputs = inputs.Concat(review.ResultFiles);
                report = review.Report;
            }

            WriteOutputFile(outputFile, inputs, file => write(result.Model!, result.Analysis!, file, report, baseline),
                overwrite);
            stdout.WriteLine($"{what}を書き出しました: {Path.GetFullPath(outputFile)}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or InvalidDataException)
        {
            stderr.WriteLine($"{what}を書き出せませんでした: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunServeAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        const string usage = "使い方: bizspec serve <model-dir> [--port <port>] [--no-open] [--prime-paths] [--definitions <file.json>] [--results <file|folder>]";
        if (TryHandleHelp(args, stdout, usage, "ライブ開発モード（ローカル HTTP サーバー＋YAML 監視＋UI 直接編集）を起動します。"))
            return 0;

        string? modelDir = null;
        int port = 0;
        bool openBrowser = true;
        bool primePaths = false;
        string? definitions = null;
        string? results = null;

        for (var i = 0; i < args.Length; i++)
        {
            var parts = args[i].Split('=', 2);
            if (parts[0] is "--definitions" or "--results")
            {
                var value = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                ref var path = ref (parts[0] == "--definitions" ? ref definitions : ref results);
                if (path != null || string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
                {
                    stderr.WriteLine(usage);
                    return 2;
                }
                path = value;
            }
            else if (args[i] is "-p" or "--port")
            {
                if (i + 1 >= args.Length || !TryParsePort(args[++i], out port))
                {
                    stderr.WriteLine("オプション --port には 0〜65535 のポート番号を指定してください。");
                    return 2;
                }
            }
            else if (args[i].StartsWith("--port=", StringComparison.Ordinal))
            {
                var value = args[i]["--port=".Length..];
                if (!TryParsePort(value, out port))
                {
                    stderr.WriteLine("オプション --port には 0〜65535 のポート番号を指定してください。");
                    return 2;
                }
            }
            else if (args[i] == "--prime-paths")
            {
                primePaths = true;
            }
            else if (args[i] == "--no-open")
            {
                openBrowser = false;
            }
            else if (!TryAcceptPositionalArg(args[i], ref modelDir, stderr))
            {
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(modelDir))
        {
            stderr.WriteLine(usage);
            return 2;
        }
        if (!Directory.Exists(modelDir))
        {
            stderr.WriteLine($"指定されたモデルディレクトリーが存在しません: {modelDir}");
            return 1;
        }

        await using var server = new BizSpecDevServer(modelDir, primePaths, definitions, results);
        try
        {
            await server.StartAsync(port, ct);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            stderr.WriteLine($"開発サーバーを起動できませんでした: {ex.Message}");
            return 1;
        }

        stdout.WriteLine($"bizspec 開発モード起動: {server.Url}");
        stdout.WriteLine($"監視対象: {Path.GetFullPath(modelDir)} (Ctrl+C で終了)");

        if (openBrowser)
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(server.Url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
        }

        return 0;
    }

    private static bool TryHandleHelp(string[] args, TextWriter stdout, string usage, string description)
    {
        foreach (var arg in args)
        {
            if (arg is "-h" or "--help")
            {
                stdout.WriteLine(usage);
                stdout.WriteLine(description);
                return true;
            }
        }
        return false;
    }

    private static bool TryAcceptPositionalArg(string arg, ref string? modelDir, TextWriter stderr)
    {
        if (arg.StartsWith('-'))
        {
            stderr.WriteLine($"不明なオプションです: {arg}");
            return false;
        }
        if (modelDir is null)
        {
            modelDir = arg;
            return true;
        }
        stderr.WriteLine($"引数が多すぎます: {arg}");
        return false;
    }

    private static bool TryParsePort(string value, out int port) =>
        int.TryParse(value, out port) && port >= 0 && port <= 65535;

    private static bool SameModelDirectory(string model, string baseline) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(model)) ==
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseline));

    private static ValidationResult LoadValidateAndReport(
        string modelDir,
        bool loadImages,
        TextWriter stdout,
        TextWriter stderr)
    {
        var result = YamlModelValidator.LoadAndValidate(modelDir, loadImages: loadImages);
        foreach (var diag in result.Diagnostics)
        {
            var writer = diag.Severity == DiagnosticSeverity.Error ? stderr : stdout;
            writer.WriteLine(diag.ToString());
        }
        return result;
    }

    private static int UnknownCommand(string command, TextWriter stderr)
    {
        stderr.WriteLine($"不明なコマンドです: {command}");
        PrintUsage(stderr);
        return 2;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("bizspec - 論理モデル（SSOT）の構造検証・ライブ開発 UI・単一 HTML 配布 CLI");
        writer.WriteLine();
        writer.WriteLine("使い方:");
        writer.WriteLine("  bizspec init [model-dir] [--schemas-dir <dir>] [--no-vscode]  最小モデル雛形・JSON Schema・VS Code設定を作成する");
        writer.WriteLine("  bizspec export-schemas [-o <output-dir>]                      埋め込み済みの JSON Schema 一式を書き出す（既定: schemas）");
        writer.WriteLine("  bizspec validate <model-dir> [--definitions <file.json>] [--strict] [--json] [--suggest] [--prime-paths] [--baseline <model-dir>]  構造と網羅状況を検証する");
        writer.WriteLine("  bizspec serve <model-dir> [--port <n>] [--no-open] [--prime-paths] [--definitions <file.json>] [--results <file|folder>]   ライブ開発モードを起動する（YAML監視＋UI直接文言編集）");
        writer.WriteLine("  bizspec export <model-dir> [-o <file.html>] [--definitions <file.json>] [--results <file.json|.csv|folder>] [--baseline <model-dir>] [--prime-paths]   配布用の単一自己完結 HTML を書き出す（既定: out/spec.html）");
        writer.WriteLine("  bizspec export-uml <model-dir> [--diagram <id>] [-o <file.xmi>]  UML 2.5.1 のモデルと図の配置を XMI に書き出す");
        writer.WriteLine("  bizspec render-uml <file.xmi> [--diagram <id>] [-o <file.svg>]  UML の XMI を検証して SVG に描画する");
        writer.WriteLine("  bizspec export-bpmn <model-dir> [--definitions <id>] [-o <file.bpmn>]  BPMN XML を座標付きで書き出す");
        writer.WriteLine("  bizspec render-bpmn <file.bpmn> [--diagram <id>] [-o <file.svg>]       BPMN XML を検証して SVG に描画する");
        writer.WriteLine("  bizspec export-template <model-dir> [-o <file.json>]  具体テスト用のひな形を出力する");
        writer.WriteLine("  bizspec export-tests <model-dir> [-o <file.csv>]              ビジネス・システムシナリオを抽象テストケースの CSV に書き出す（既定: out/test-cases.csv）");
        writer.WriteLine("  bizspec export-results-template <model-dir> [-o <file.json|file.csv>]  実テスト結果の雛形を作成する");
        writer.WriteLine("  bizspec verify-tests <model-dir> [--definitions <file.json>] --results <file.json|.csv|folder>   論理モデルのテストケース ID と実テスト結果（合否一覧）を突き合わせる");
        writer.WriteLine("  bizspec --version                                             バージョンを表示する");
    }
}
