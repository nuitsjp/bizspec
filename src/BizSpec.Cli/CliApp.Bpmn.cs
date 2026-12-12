using System.Xml;
using BizSpec.Bpmn;
using BizSpec.Core.Generation;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private static int RunBpmn(string[] args, TextWriter stdout, TextWriter stderr, bool render)
    {
        var usage = render
            ? "使い方: bizspec render-bpmn <file.bpmn> [--diagram <id>] [-o <file.svg>]"
            : "使い方: bizspec export-bpmn <model-dir> [--definitions <id>] [-o <file.bpmn>]";
        var description = render
            ? "BPMN XML を検証して SVG に描画します。図が複数あるときは --diagram で図の ID を指定します。"
            : "業務フローと独立プロセスを BPMN XML に書き出します。--definitions で business/bpmn の定義を選べます。";
        if (TryHandleHelp(args, stdout, usage, description)) return 0;
        var selector = render ? "--diagram" : "--definitions";
        string? input = null, output = null, selection = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var parts = arg.Split('=', 2);
            if (parts[0] == selector || parts[0] is "-o" or "--output")
            {
                var value = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
                {
                    stderr.WriteLine($"オプション {parts[0]} の値を指定してください。");
                    return 2;
                }
                if (parts[0] == selector) selection = value;
                else output = value;
            }
            else if (!TryAcceptPositionalArg(arg, ref input, stderr)) return 2;
        }
        if (string.IsNullOrWhiteSpace(input))
        {
            stderr.WriteLine(usage);
            return 2;
        }

        try
        {
            if (render)
            {
                var document = BpmnFile.Load(input);
                if (document.Diagrams.Count == 0) document = BpmnAutoLayout.CreateAll(document.Model);
                if (document.Diagrams.Count == 0)
                    throw new InvalidDataException("描画できるプロセスまたはコラボレーションがありません。");
                var diagram = selection is null
                    ? document.Diagrams.Count == 1 ? document.Diagrams[0] : null
                    : document.Diagrams.FirstOrDefault(d => d.Id == selection);
                if (diagram is null)
                {
                    stderr.WriteLine("--diagram に次の図の ID を指定してください。");
                    foreach (var d in document.Diagrams) stderr.WriteLine($"  {d.Id}  {d.Name}");
                    return 2;
                }
                output ??= Path.Combine("out", Path.GetFileNameWithoutExtension(input) + ".svg");
                if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("入力と出力には別のファイルを指定してください。");
                var svg = new BpmnRenderer(document.Model, diagram).Render();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                File.WriteAllText(output, svg, Utf8NoBom);
            }
            else
            {
                var result = LoadValidateAndReport(input, loadImages: false, stdout, stderr);
                if (!result.IsValid) return 1;
                var model = result.Model!;
                BpmnDocument document;
                if (selection is null)
                {
                    document = BpmnMapper.Export(model);
                    if (document.Diagrams.Count == 0)
                        throw new InvalidDataException("業務フローも独立プロセスもありません。追加の BPMN 図は --definitions で選択できます。");
                }
                else
                {
                    var definitions = model.BpmnModels.FirstOrDefault(d => d.Id == selection);
                    if (definitions is null)
                    {
                        stderr.WriteLine($"business/bpmn に定義「{selection}」がありません。");
                        return 2;
                    }
                    document = result.Analysis!.GetBpmnDocument(definitions);
                }
                output ??= Path.Combine("out", (selection ?? "business") + ".bpmn");
                if (model.FileVersions.Keys.Contains(Path.GetRelativePath(input, output).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("出力先に入力モデルのファイルを指定できません。");
                BpmnFile.Save(document, output);
            }
            stdout.WriteLine($"書き出しました: {Path.GetFullPath(output)}");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"BPMN を{(render ? "描画" : "出力")}できませんでした。{ex.Message}");
            return 1;
        }
    }
}
