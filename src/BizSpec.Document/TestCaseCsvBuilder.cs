using System.Globalization;
using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

/// <summary>
/// ビジネスシナリオとシステムシナリオを抽象テストケースとして CSV に書き出す（ADR-48、ADR-62、ADR-63）。
/// 1行が1手順で、テストケースの列は各行に繰り返す。
/// </summary>
public static class TestCaseCsvBuilder
{
    public static readonly string[] Headers =
    [
        "テストケースID", "種別", "対象", "ユースケース", "シナリオ", "目的", "事前条件", "確認する判断規則",
        "手順", "画面・担い手", "入力値", "操作の画面項目・作業", "操作・イベント", "期待する応答・事後条件",
        "期待結果", "終わり方", "fingerprint",
    ];

    public static void ExportToFile(BizSpecModel model, string outputFile)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputFile))!;
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            ExportToFile(model, temporary, context: null);
            File.Move(temporary, outputFile, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static void ExportToFile(BizSpecModel model, string outputFile, ModelAnalysisContext? context)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputFile));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var writer = new StreamWriter(outputFile, append: false, Encoding.UTF8, bufferSize: 16 * 1024);
        foreach (var part in Parts(context ?? new ModelAnalysisContext(model))) writer.Write(part);
    }

    public static string Build(BizSpecModel model) => string.Concat(Parts(new ModelAnalysisContext(model)));

    // ファイル出力とダウンロードでは、CSV 全体の文字列とバイト列を同時に保持しない。
    internal static IEnumerable<string> Parts(ModelAnalysisContext context)
    {
        var sb = new StringBuilder();
        AppendFields(sb, Headers);

        foreach (var suite in context.Tests.Suites)
            foreach (var test in suite.Cases)
            {
                var sc = test.Scenario;
                var definition = test.Definition;
                var preconditions = string.Join("\n", test.Preconditions);
                for (var i = 0; i < definition.Steps.Count; i++)
                {
                    var step = definition.Steps[i];
                    AppendFields(sb, [test.Id, suite.Layer, suite.Target, suite.Name, sc.Name,
                        sc.Purpose, preconditions, definition.Rules, (i + 1).ToString(CultureInfo.InvariantCulture),
                        step.Actor, step.Inputs, step.Operation, step.Action, step.Response, sc.Expected, definition.Ending,
                        definition.Fingerprint]);
                    if (sb.Length < 16 * 1024) continue;
                    yield return sb.ToString();
                    sb.Clear();
                }
            }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static void AppendFields(StringBuilder sb, ReadOnlySpan<string> fields)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0) sb.Append(',');
            AppendEscaped(sb, fields[i]);
        }
        sb.Append("\r\n");
    }

    private static void AppendEscaped(StringBuilder sb, string field)
    {
        // 表計算ソフトが自由記述を数式として解釈するのを防ぐ。
        var value = field.AsSpan().TrimStart();
        if (!value.IsEmpty && value[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠')
            field = "'" + field;

        if (!field.AsSpan().ContainsAny(",\"\r\n"))
        {
            sb.Append(field);
            return;
        }
        sb.Append('"');
        sb.Append(field.Replace("\"", "\"\""));
        sb.Append('"');
    }
}
