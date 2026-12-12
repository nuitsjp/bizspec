using System.Xml;
using BizSpec.Document;
using BizSpec.Uml;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private static int RunUml(string[] args, TextWriter stdout, TextWriter stderr, bool render)
    {
        var usage = render
            ? "使い方: bizspec render-uml <file.xmi> [--diagram <id>] [-o <file.svg>]"
            : "使い方: bizspec export-uml <model-dir> [--diagram <id>] [-o <file.xmi>]";
        var description = render
            ? "UML 2.5.1 の XMI から図を1枚選び、SVG を作ります。図が複数あるときは --diagram で ID を指定してください。"
            : "ユースケース図、クラス図、ステートマシン図、アクティビティ図を配置情報と一緒に XMI に書き出します。--diagram で1枚に絞れます。";
        if (TryHandleHelp(args, stdout, usage, description)) return 0;
        if (!TryParseDiagramArgs(args, "--diagram", usage, stderr, out var input, out var output, out var selection)) return 2;
        try
        {
            UmlDocument document;
            IEnumerable<string> sources;
            if (render)
            {
                document = UmlXmi.Read(File.ReadAllText(input));
                output ??= Path.Combine("out", Path.GetFileNameWithoutExtension(input) + ".svg");
                sources = [input];
            }
            else
            {
                var result = LoadValidateAndReport(input, loadImages: false, stdout, stderr);
                if (!result.IsValid) return 1;
                document = UmlMapper.Export(result.Model!);
                output ??= Path.Combine("out", "model.xmi");
                sources = ModelInputFiles(input, result.Model!);
            }

            if (selection is not null || render)
            {
                var chosen = selection is null
                    ? document.Diagrams.Count == 1 ? document.Diagrams[0] : null
                    : document.Diagrams.FirstOrDefault(d => d.Diagram.Id == selection);
                if (chosen is null)
                {
                    stderr.WriteLine("--diagram に次の図の ID を指定してください。");
                    PrintUmlViews(stderr, document);
                    return 2;
                }
                document = document with { Diagrams = [chosen] };
            }

            var content = render ? UmlSvg.Render(document.Diagrams[0]) : UmlXmi.Write(document);
            WriteOutputFile(output, sources, path => File.WriteAllText(path, content, Utf8NoBom));
            stdout.WriteLine($"書き出しました: {Path.GetFullPath(output)}");
            if (!render) PrintUmlViews(stdout, document);
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or XmlException or
                                   UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"UML を{(render ? "描画" : "出力")}できませんでした。{ex.Message}");
            return 1;
        }
    }

    private static void PrintUmlViews(TextWriter output, UmlDocument document)
    {
        foreach (var view in document.Diagrams) output.WriteLine($"  {view.Diagram.Id}  {view.Diagram.Name}");
    }
}
