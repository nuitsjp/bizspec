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

    public static void ExportToFile(BizSpecModel model, string outputFile) =>
        ExportToFile(model, outputFile, context: null);

    internal static void ExportToFile(BizSpecModel model, string outputFile, ModelAnalysisContext? context)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputFile));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputFile, BuildBytes(model, context));
    }

    internal static byte[] BuildBytes(BizSpecModel model, ModelAnalysisContext? context) =>
        Encoding.UTF8.GetBytes("\uFEFF" + Build(model, context));

    public static string Build(BizSpecModel model) => Build(model, context: null);

    internal static string Build(BizSpecModel model, ModelAnalysisContext? context)
    {
        context ??= new ModelAnalysisContext(model);
        var sb = new StringBuilder();
        AppendFields(sb, Headers);

        foreach (var suite in context.Tests.Suites)
            foreach (var test in suite.Cases)
            {
                var preconditions = string.Join("\n", test.Preconditions);
                for (var i = 0; i < test.Definition.Steps.Count; i++)
                    AppendStep(sb, test, preconditions, i + 1, test.Definition.Steps[i]);
            }

        return sb.ToString();
    }

    private static void AppendStep(StringBuilder sb, TestCase test, string preconditions, int number, DerivedTestStep step)
    {
        var meta = test.Metadata;
        var sc = test.Scenario;
        var definition = test.Definition;
        AppendFields(sb, [meta.Id, meta.Layer, meta.TargetName, meta.UseCaseName, meta.ScenarioName,
            sc.Purpose, preconditions, definition.Rules, number.ToString(CultureInfo.InvariantCulture),
            step.Actor, step.Inputs, step.Operation, step.Action, step.Response, sc.Expected, definition.Ending,
            meta.Fingerprint]);
    }

    private static void AppendFields(StringBuilder sb, IReadOnlyList<string> fields)
    {
        for (var i = 0; i < fields.Count; i++)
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

        if (field.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            sb.Append(field);
            return;
        }
        sb.Append('"');
        foreach (var ch in field)
        {
            if (ch == '"') sb.Append("\"\"");
            else sb.Append(ch);
        }
        sb.Append('"');
    }
}
