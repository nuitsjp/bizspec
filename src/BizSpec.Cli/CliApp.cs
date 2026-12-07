using System.Diagnostics;
using BizSpec.Core.Generation;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Cli;

public static class CliApp
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunAsync(args, stdout, stderr, CancellationToken.None).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage(stdout);
            return 0;
        }

        var command = args[0];
        return command switch
        {
            "validate" => RunValidate(args[1..], stdout, stderr),
            "export" => RunExport(args[1..], stdout, stderr),
            "export-tests" => RunExportTests(args[1..], stdout, stderr),
            "serve" => await RunServeAsync(args[1..], stdout, stderr, ct),
            _ => UnknownCommand(command, stderr),
        };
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
        var cross = analysis.GetBusinessCrossCoverage();
        var inputCov = analysis.GetInputValidationCoverage();
        var bizCov = productCov.BusinessLayer;
        var sysCov = productCov.SystemLayer;
        stdout.WriteLine($"網羅状況: 遷移={productCov.CoveredTransitions}/{productCov.TotalTransitions}, 連続2遷移={productCov.CoveredPairs}/{productCov.EffectiveTotalPairs} (対象外={productCov.ExcludedPairs}), オブジェクト変更→参照={cross.CoveredDefUse}/{cross.TotalDefUse}, 状態到達={cross.CoveredStates}/{cross.TotalStates}, 入力チェック確認={inputCov.Covered}/{inputCov.EffectiveTotal} (対象外={inputCov.Excluded})");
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
            description: "論理モデルを検証し、システムシナリオを手順ごとの抽象テストケースとして CSV に書き出します（既定: out/test-cases.csv）。",
            defaultOutput: Path.Combine("out", "test-cases.csv"),
            what: "テストケース",
            loadImages: false,
            write: (model, analysis, file) => TestCaseCsvBuilder.ExportToFile(model, file, analysis));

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
        writer.WriteLine("  bizspec validate <model-dir>                          論理モデルの構文と構造規則を検証する");
        writer.WriteLine("  bizspec serve <model-dir> [--port <n>] [--no-open]    ライブ開発モードを起動する（YAML監視＋UI直接文言編集）");
        writer.WriteLine("  bizspec export <model-dir> [-o <file.html>]           配布用の単一自己完結 HTML を書き出す（既定: out/spec.html）");
        writer.WriteLine("  bizspec export-tests <model-dir> [-o <file.csv>]      システムシナリオを抽象テストケースの CSV に書き出す（既定: out/test-cases.csv）");
    }
}
