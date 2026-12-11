using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Core.Generation;
using BizSpec.Core.Loading;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Cli;

public static class CliApp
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
            "export-tests" => RunExportTests(args[1..], stdout, stderr),
            "verify-tests" => RunVerifyTests(args[1..], stdout, stderr),
            "serve" => await RunServeAsync(args[1..], stdout, stderr, ct),
            _ => UnknownCommand(command, stderr),
        };
    }

    private static int RunInit(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunInitInWorkspace(args, Directory.GetCurrentDirectory(), stdout, stderr);

    internal static int RunInitInWorkspace(string[] args, string workspaceDir, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec init [model-dir] [--schemas-dir <dir>] [--no-vscode]";
        if (TryHandleHelp(args, stdout, usage, "外部プロジェクト向けに最小の論理モデル雛形・JSON Schema・VS Code 設定を作成します（既定: spec / schemas）。"))
            return 0;

        string? modelDir = null;
        string schemasDir = "schemas";
        bool configureVsCode = true;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--schemas-dir")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    stderr.WriteLine("オプション --schemas-dir には出力ディレクトリーパスが必要です。");
                    return 2;
                }
                schemasDir = args[++i];
            }
            else if (args[i].StartsWith("--schemas-dir=", StringComparison.Ordinal))
            {
                var value = args[i]["--schemas-dir=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    stderr.WriteLine("オプション --schemas-dir には出力ディレクトリーパスが必要です。");
                    return 2;
                }
                schemasDir = value;
            }
            else if (args[i] == "--no-vscode")
            {
                configureVsCode = false;
            }
            else if (!TryAcceptPositionalArg(args[i], ref modelDir, stderr))
            {
                return 2;
            }
        }

        modelDir ??= "spec";

        try
        {
            var fullWorkspaceDir = Path.GetFullPath(workspaceDir);
            var fullModelDir = Path.GetFullPath(modelDir, fullWorkspaceDir);
            var fullSchemasDir = Path.GetFullPath(schemasDir, fullWorkspaceDir);
            var projectName = Path.GetFileName(fullWorkspaceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(projectName))
                projectName = "sample";

            var writtenSchemas = SchemaExporter.ExportToDirectory(fullSchemasDir);
            stdout.WriteLine($"JSON Schema を書き出しました（{writtenSchemas.Count} ファイル）: {fullSchemasDir}");

            var createdModelFiles = CreateMinimalModelFiles(fullModelDir, projectName, out var skippedModelFiles);
            foreach (var file in createdModelFiles)
                stdout.WriteLine($"モデル雛形を作成しました: {file}");
            foreach (var file in skippedModelFiles)
                stdout.WriteLine($"既存のため保持しました: {file}");

            if (configureVsCode)
            {
                var settingsPath = Path.Combine(fullWorkspaceDir, ".vscode", "settings.json");
                UpdateVsCodeSchemaSettings(settingsPath, fullWorkspaceDir, fullSchemasDir);
                stdout.WriteLine($"VS Code 設定を更新しました: {settingsPath}");
            }

            stdout.WriteLine($"次のコマンドで検証できます: bizspec validate {modelDir}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException)
        {
            stderr.WriteLine($"初期化に失敗しました: {ex.Message}");
            return 1;
        }
    }

    private static int RunExportSchemas(string[] args, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec export-schemas [-o <output-dir>]";
        if (TryHandleHelp(args, stdout, usage, "CLI に埋め込まれた JSON Schema 一式を指定ディレクトリーへ書き出します（既定: schemas）。"))
            return 0;

        string outputDir = "schemas";
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-o" or "--output")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    stderr.WriteLine("オプション -o / --output には出力ディレクトリーパスが必要です。");
                    return 2;
                }
                outputDir = args[++i];
            }
            else if (args[i].StartsWith("--output=", StringComparison.Ordinal))
            {
                var value = args[i]["--output=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    stderr.WriteLine("オプション --output には出力ディレクトリーパスが必要です。");
                    return 2;
                }
                outputDir = value;
            }
            else
            {
                stderr.WriteLine($"不明な引数です: {args[i]}");
                stderr.WriteLine(usage);
                return 2;
            }
        }

        try
        {
            var fullOutputDir = Path.GetFullPath(outputDir);
            var written = SchemaExporter.ExportToDirectory(fullOutputDir);
            stdout.WriteLine($"JSON Schema を書き出しました（{written.Count} ファイル）: {fullOutputDir}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"JSON Schema を書き出せませんでした: {ex.Message}");
            return 1;
        }
    }

    private static List<string> CreateMinimalModelFiles(string fullModelDir, string projectName, out List<string> skipped)
    {
        var created = new List<string>();
        skipped = [];
        var escapedName = projectName.Replace("\\", "\\\\").Replace("\"", "\\\"");

        var files = new (string RelativePath, string Content)[]
        {
            ("bizspec.yaml", $"schema_version: \"0.1\"\nname: \"{escapedName}\"\nsummary: \"\"\n"),
            (Path.Combine("business", "actors.yaml"), "actors: []\n"),
            (Path.Combine("business", "objects.yaml"), "objects: []\n"),
        };

        foreach (var (relPath, content) in files)
        {
            var path = Path.Combine(fullModelDir, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
            {
                skipped.Add(path);
                continue;
            }
            File.WriteAllText(path, content, Utf8NoBom);
            created.Add(path);
        }

        return created;
    }

    private static void UpdateVsCodeSchemaSettings(string settingsPath, string workspaceDir, string fullSchemasDir)
    {
        JsonObject root;
        if (File.Exists(settingsPath))
        {
            var existingText = File.ReadAllText(settingsPath, Encoding.UTF8);
            var parsed = JsonNode.Parse(
                existingText,
                nodeOptions: null,
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
            if (parsed is not JsonObject obj)
                throw new InvalidOperationException($"既存の {settingsPath} が JSON オブジェクトではありません。");
            root = obj;
        }
        else
        {
            root = new JsonObject();
        }

        JsonObject yamlSchemas;
        if (root["yaml.schemas"] is JsonObject existingSchemas)
        {
            yamlSchemas = existingSchemas;
        }
        else if (root["yaml.schemas"] is null)
        {
            yamlSchemas = new JsonObject();
            root["yaml.schemas"] = yamlSchemas;
        }
        else
        {
            throw new InvalidOperationException($"既存の {settingsPath} の yaml.schemas が JSON オブジェクトではありません。");
        }

        var relativeSchemasDir = Path.GetRelativePath(workspaceDir, fullSchemasDir).Replace('\\', '/').TrimEnd('/');
        var schemaPrefix = relativeSchemasDir switch
        {
            "." or "" => "./",
            _ when relativeSchemasDir.StartsWith("./", StringComparison.Ordinal)
                || relativeSchemasDir.StartsWith("../", StringComparison.Ordinal)
                || Path.IsPathRooted(relativeSchemasDir) => relativeSchemasDir + "/",
            _ => "./" + relativeSchemasDir + "/",
        };

        foreach (var (schemaFile, glob) in SchemaExporter.EditorSchemaMappings)
        {
            yamlSchemas[schemaPrefix + schemaFile] = new JsonArray(JsonValue.Create(glob));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        var json = root.ToJsonString(IndentedJsonOptions).Replace("\r\n", "\n") + "\n";
        File.WriteAllText(settingsPath, json, Utf8NoBom);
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

    private static int RunValidate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec validate <model-dir>";
        if (TryHandleHelp(args, stdout, usage, "論理モデル（SSOT）の構文・スキーマ・構造規則を検証し、網羅状況を表示します。"))
            return 0;

        if (!TryParseModelDirOnly(args, usage, stderr, out var modelDir))
            return 2;

        // validate では画像ファイルの存在確認だけ行い、バイト列の読み込みは省略する
        var result = LoadValidateAndReport(modelDir, loadImages: false, stdout, stderr);
        if (!result.IsValid)
        {
            stderr.WriteLine($"構造検証失敗: {result.Errors.Count} 件のエラーがあります。");
            return 1;
        }

        var m = result.Model!;
        var analysis = result.Analysis ?? new ModelAnalysisContext(m);
        stdout.WriteLine($"構造検証合格: {m.Manifest.Name} (actors={m.Actors.Count}, objects={m.Objects.Count}, tasks={m.Tasks.Count}, bucs={m.BusinessUseCases.Count}, systems={m.Systems.Count}, uis={m.UserInterfaces.Count}, sucs={m.SystemUseCases.Count})");
        var productCov = analysis.GetProductCoverage();
        var inputCov = analysis.GetInputValidationCoverage();
        var ruleCov = analysis.GetDecisionRuleCoverage();
        var bizCov = productCov.BusinessLayer;
        var sysCov = productCov.SystemLayer;
        stdout.WriteLine($"網羅状況: 遷移={productCov.CoveredTransitions}/{productCov.TotalTransitions}, 連続2遷移={productCov.CoveredPairs}/{productCov.EffectiveTotalPairs} (対象外={productCov.ExcludedPairs}), 入力チェック確認={inputCov.Covered}/{inputCov.EffectiveTotal} (対象外={inputCov.Excluded}), 判断規則確認={ruleCov.Covered}/{ruleCov.EffectiveTotal} (対象外={ruleCov.Excluded})");
        stdout.WriteLine($"  内訳: ビジネス(遷移={bizCov.CoveredTransitions}/{bizCov.TotalTransitions}, 連続2遷移={bizCov.CoveredPairs}/{bizCov.EffectiveTotalPairs}, 対象外={bizCov.ExcludedPairs}) / システム(遷移={sysCov.CoveredTransitions}/{sysCov.TotalTransitions}, 連続2遷移={sysCov.CoveredPairs}/{sysCov.EffectiveTotalPairs}, 対象外={sysCov.ExcludedPairs})");
        return 0;
    }

    private static int RunExport(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunExportCore(
            args, stdout, stderr,
            usage: "使い方: bizspec export <model-dir> [-o <output-file.html>]",
            description: "論理モデルを検証し、配布用の単一自己完結 HTML 仕様書を書き出します（既定: out/spec.html）。",
            defaultOutput: Path.Combine("out", "spec.html"),
            what: "単一 HTML 仕様書",
            loadImages: true,
            write: (model, analysis, file) => new SingleFileHtmlBuilder().ExportToFile(model, file, analysis));

    private static int RunExportTests(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunExportCore(
            args, stdout, stderr,
            usage: "使い方: bizspec export-tests <model-dir> [-o <output-file.csv>]",
            description: "論理モデルを検証し、ビジネスシナリオとシステムシナリオを手順ごとの抽象テストケースとして CSV に書き出します（既定: out/test-cases.csv）。",
            defaultOutput: Path.Combine("out", "test-cases.csv"),
            what: "テストケース",
            loadImages: false,
            write: (model, analysis, file) => TestCaseCsvBuilder.ExportToFile(model, file, analysis));

    private static int RunVerifyTests(string[] args, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec verify-tests <model-dir> --results <results.json|results.csv>";
        if (TryHandleHelp(args, stdout, usage, "論理モデルのテストケース ID と実テスト結果（JSON/CSV）を突き合わせ、未対応・孤立ID・失敗・スキップ・重複を検出します。"))
            return 0;

        string? modelDir = null;
        string? resultsFile = null;

        for (var i = 0; i < args.Length; i++)
        {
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
            entries = TestResultVerifier.LoadResultsFile(resultsFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            stderr.WriteLine($"実テスト結果ファイルを読み込めませんでした: {ex.Message}");
            return 1;
        }

        var report = TestResultVerifier.Verify(validation.Model!, entries);
        var expectedById = report.Expected.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var summary = $"対象={report.Expected.Count}, 合格={report.Passed.Count}, 失敗={report.Failed.Count}, スキップ={report.Skipped.Count}, 未対応={report.Missing.Count}, 孤立={report.Unexpected.Count}, 重複={report.DuplicateIds.Count}";

        if (report.IsSuccess)
        {
            stdout.WriteLine($"実テスト突合合格: {validation.Model!.Manifest.Name} ({summary})");
            return 0;
        }

        stderr.WriteLine($"実テスト突合失敗: {validation.Model!.Manifest.Name} ({summary})");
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
        Action<BizSpecModel, ModelAnalysisContext?, string> write)
    {
        if (TryHandleHelp(args, stdout, usage, description))
            return 0;

        string? modelDir = null;
        string outputFile = defaultOutput;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-o" or "--output")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    stderr.WriteLine("オプション -o / --output には出力ファイルパスが必要です。");
                    return 2;
                }
                outputFile = args[++i];
            }
            else if (args[i].StartsWith("--output=", StringComparison.Ordinal))
            {
                var value = args[i]["--output=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    stderr.WriteLine("オプション --output には出力ファイルパスが必要です。");
                    return 2;
                }
                outputFile = value;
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

        var result = LoadValidateAndReport(modelDir, loadImages, stdout, stderr);
        if (!result.IsValid)
        {
            stderr.WriteLine($"構造エラーがあるため{what}を書き出せません（{result.Errors.Count} 件のエラー）。");
            return 1;
        }

        try
        {
            write(result.Model!, result.Analysis, outputFile);
            stdout.WriteLine($"{what}を書き出しました: {Path.GetFullPath(outputFile)}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"{what}を書き出せませんでした: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunServeAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        const string usage = "使い方: bizspec serve <model-dir> [--port <port>] [--no-open]";
        if (TryHandleHelp(args, stdout, usage, "ライブ開発モード（ローカル HTTP サーバー＋YAML 監視＋UI 直接編集）を起動します。"))
            return 0;

        string? modelDir = null;
        int port = 0;
        bool openBrowser = true;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-p" or "--port")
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

        await using var server = new BizSpecDevServer(modelDir);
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

    private static bool TryParseModelDirOnly(string[] args, string usage, TextWriter stderr, out string modelDir)
    {
        string? dir = null;
        foreach (var arg in args)
        {
            if (!TryAcceptPositionalArg(arg, ref dir, stderr))
            {
                modelDir = "";
                return false;
            }
        }
        if (string.IsNullOrWhiteSpace(dir))
        {
            stderr.WriteLine(usage);
            modelDir = "";
            return false;
        }
        modelDir = dir;
        return true;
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

    private static ValidationResult LoadValidateAndReport(
        string modelDir,
        bool loadImages,
        TextWriter stdout,
        TextWriter stderr)
    {
        var result = new ModelValidator().LoadAndValidate(modelDir, loadImages: loadImages);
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
        writer.WriteLine("  bizspec validate <model-dir>                                  論理モデルの構文と構造規則を検証する");
        writer.WriteLine("  bizspec serve <model-dir> [--port <n>] [--no-open]            ライブ開発モードを起動する（YAML監視＋UI直接文言編集）");
        writer.WriteLine("  bizspec export <model-dir> [-o <file.html>]                   配布用の単一自己完結 HTML を書き出す（既定: out/spec.html）");
        writer.WriteLine("  bizspec export-tests <model-dir> [-o <file.csv>]              ビジネス・システムシナリオを抽象テストケースの CSV に書き出す（既定: out/test-cases.csv）");
        writer.WriteLine("  bizspec verify-tests <model-dir> --results <file.json|.csv>   論理モデルのテストケース ID と実テスト結果（合否一覧）を突き合わせる");
        writer.WriteLine("  bizspec --version                                             バージョンを表示する");
    }
}
