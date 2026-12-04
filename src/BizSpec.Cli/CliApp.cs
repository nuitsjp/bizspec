using System.Diagnostics;
using BizSpec.Core.Generation;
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
            "serve" => await RunServeAsync(args[1..], stdout, stderr, ct),
            _ => UnknownCommand(command, stderr),
        };
    }

    private static int RunValidate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 1)
        {
            stderr.WriteLine("使い方: bizspec validate <model-dir>");
            return 2;
        }

        var validator = new ModelValidator();
        var result = validator.LoadAndValidate(args[0]);

        foreach (var diag in result.Diagnostics)
        {
            var writer = diag.Severity == DiagnosticSeverity.Error ? stderr : stdout;
            writer.WriteLine(diag.ToString());
        }

        if (!result.IsValid)
        {
            stderr.WriteLine($"構造検証失敗: {result.Errors.Count} 件のエラーがあります。");
            return 1;
        }

        var m = result.Model!;
        stdout.WriteLine($"構造検証合格: {m.Manifest.Name} (actors={m.Actors.Count}, objects={m.Objects.Count}, tasks={m.Tasks.Count}, bucs={m.BusinessUseCases.Count}, systems={m.Systems.Count}, uis={m.UserInterfaces.Count}, sucs={m.SystemUseCases.Count})");
        var bucReports = m.BusinessUseCases.Select(b => CoverageEvaluator.EvaluateBusinessUseCase(m, b)).ToList();
        var sucReports = m.Systems.SelectMany(sys => sys.SystemUseCases.Select(s => CoverageEvaluator.EvaluateSystemUseCase(m, sys, s))).ToList();
        var allReports = bucReports.Concat(sucReports).ToList();
        var covTr = allReports.Sum(r => r.CoveredTransitions);
        var totTr = allReports.Sum(r => r.TotalTransitions);
        var covP = allReports.Sum(r => r.CoveredPairs);
        var effP = allReports.Sum(r => r.EffectiveTotalPairs);
        var exP = allReports.Sum(r => r.ExcludedPairs);
        var cross = CoverageEvaluator.EvaluateBusinessCrossCoverage(m);
        stdout.WriteLine($"網羅状況: 遷移={covTr}/{totTr}, 連続2遷移={covP}/{effP} (対象外={exP}), オブジェクト変更→参照={cross.CoveredDefUse}/{cross.TotalDefUse}, 状態到達={cross.CoveredStates}/{cross.TotalStates}");
        return 0;
    }

    private static int RunExport(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? modelDir = null;
        string outputFile = Path.Combine("out", "spec.html");

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-o" or "--output")
            {
                if (i + 1 >= args.Length)
                {
                    stderr.WriteLine("オプション -o / --output には出力ファイルパスが必要です。");
                    return 2;
                }
                outputFile = args[++i];
            }
            else if (args[i].StartsWith('-'))
            {
                stderr.WriteLine($"不明なオプションです: {args[i]}");
                return 2;
            }
            else if (modelDir is null)
            {
                modelDir = args[i];
            }
            else
            {
                stderr.WriteLine($"引数が多すぎます: {args[i]}");
                return 2;
            }
        }

        if (modelDir is null)
        {
            stderr.WriteLine("使い方: bizspec export <model-dir> [-o <output-file.html>]");
            return 2;
        }

        var validator = new ModelValidator();
        var result = validator.LoadAndValidate(modelDir);

        foreach (var diag in result.Diagnostics)
        {
            var writer = diag.Severity == DiagnosticSeverity.Error ? stderr : stdout;
            writer.WriteLine(diag.ToString());
        }

        if (!result.IsValid)
        {
            stderr.WriteLine($"構造エラーがあるため単一 HTML を書き出せません（{result.Errors.Count} 件のエラー）。");
            return 1;
        }

        var exporter = new SingleFileHtmlBuilder();
        exporter.ExportToFile(result.Model!, outputFile);
        stdout.WriteLine($"単一 HTML 仕様書を書き出しました: {Path.GetFullPath(outputFile)}");
        return 0;
    }

    private static async Task<int> RunServeAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        string? modelDir = null;
        int port = 0;
        bool openBrowser = true;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-p" or "--port")
            {
                if (i + 1 >= args.Length || !int.TryParse(args[++i], out port) || port < 0 || port > 65535)
                {
                    stderr.WriteLine("オプション --port には 0〜65535 のポート番号を指定してください。");
                    return 2;
                }
            }
            else if (args[i] == "--no-open")
            {
                openBrowser = false;
            }
            else if (args[i].StartsWith('-'))
            {
                stderr.WriteLine($"不明なオプションです: {args[i]}");
                return 2;
            }
            else if (modelDir is null)
            {
                modelDir = args[i];
            }
            else
            {
                stderr.WriteLine($"引数が多すぎます: {args[i]}");
                return 2;
            }
        }

        if (modelDir is null)
        {
            stderr.WriteLine("使い方: bizspec serve <model-dir> [--port <port>] [--no-open]");
            return 2;
        }
        if (!Directory.Exists(modelDir))
        {
            stderr.WriteLine($"指定されたモデルディレクトリーが存在しません: {modelDir}");
            return 1;
        }

        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port, ct);

        stdout.WriteLine($"bizspec 開発モード起動: {server.Url}");
        stdout.WriteLine($"監視対象: {Path.GetFullPath(modelDir)} (Ctrl+C で終了)");

        if (openBrowser)
        {
            try
            {
                Process.Start(new ProcessStartInfo(server.Url) { UseShellExecute = true });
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
    }
}
