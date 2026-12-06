using System.Globalization;
using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

/// <summary>
/// システムシナリオを抽象テストケースとして CSV に書き出す（ADR-48）。
/// 1行が1手順で、手順はシナリオの path の遷移1件に当たる。テストケースの列は各行に繰り返す。
/// </summary>
public static class TestCaseCsvBuilder
{
    public static readonly string[] Headers =
    [
        "テストケースID", "システム", "システムユースケース", "シナリオ", "目的", "事前条件",
        "手順", "画面", "入力値", "操作の画面項目", "アクターの操作・イベント", "期待する応答",
        "期待結果", "終わり方",
    ];

    public static void ExportToFile(BizSpecModel model, string outputFile) =>
        ExportToFile(model, outputFile, context: null);

    internal static void ExportToFile(BizSpecModel model, string outputFile, ModelAnalysisContext? context)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputFile));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outputFile, Build(model, context), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string Build(BizSpecModel model) => Build(model, context: null);

    internal static string Build(BizSpecModel model, ModelAnalysisContext? context)
    {
        context ??= new ModelAnalysisContext(model);
        var sb = new StringBuilder();
        AppendFields(sb, Headers);

        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                var outcomeNames = new Dictionary<string, string>(StringComparer.Ordinal);
                if (context.TasksById.TryGetValue(suc.Refines, out var task))
                {
                    foreach (var oc in task.Outcomes) outcomeNames.TryAdd(oc.Id, oc.Name);
                }
                var ui = context.ResolveUi(sys, suc);
                var uiGraph = ui is not null ? context.GetUiGraph(ui) : null;
                var serviceGraph = ui is null ? context.GetServiceGraph(suc) : null;

                foreach (var sc in suc.Scenarios)
                {
                    var outcomeName = outcomeNames.GetValueOrDefault(sc.Outcome, sc.Outcome);
                    var caseId = $"{sys.Id}/{suc.Id}/{sc.Id}";
                    var preconditions = string.Join("\n", sc.Preconditions);
                    var ending = $"作業結果「{outcomeName}」";

                    if (uiGraph is not null)
                    {
                        WriteUserSteps(sb, context, uiGraph, sc, caseId, sys.Name, suc.Name, sc.Name, sc.Purpose, preconditions, sc.Expected, ending);
                    }
                    else
                    {
                        WriteServiceSteps(sb, serviceGraph!, sc, caseId, sys.Name, suc.Name, sc.Name, sc.Purpose, preconditions, sc.Expected, ending);
                    }
                }
            }
        }
        return sb.ToString();
    }

    private static void WriteUserSteps(
        StringBuilder sb,
        ModelAnalysisContext context,
        UiFlowGraph uiGraph,
        SystemScenario sc,
        string caseId,
        string sysName,
        string sucName,
        string scName,
        string purpose,
        string preconditions,
        string expected,
        string ending)
    {
        string ScreenName(string? id) =>
            id is null ? "任意の画面"
            : uiGraph.ScreensById.TryGetValue(id, out var screen) ? screen.Name : id;

        var inputAnalysis = context.AnalyzeScenarioInputs(sc, uiGraph.Ui);
        var steps = ScenarioInputAnalyzer.ScreenSteps(sc, uiGraph, inputAnalysis);
        if (steps is null) return;

        var responses = new List<string>();
        var inputLines = new List<string>();
        foreach (var step in steps)
        {
            inputLines.Clear();
            responses.Clear();
            if (!string.IsNullOrWhiteSpace(step.Transition.Effect)) responses.Add(step.Transition.Effect);

            foreach (var x in step.Inputs)
            {
                var value = string.IsNullOrEmpty(x.Value.Value) ? "（未入力）" : x.Value.Value;
                inputLines.Add(x.Violates is null
                    ? $"{x.Item.Name}：{value}"
                    : $"{x.Item.Name}：{value}（入力チェック違反：{x.Violates.Rule}）");
                if (x.ViolatedMessage is not null)
                {
                    responses.Add($"メッセージ「{x.ViolatedMessage.Text}」を表示する");
                }
            }
            responses.Add(step.StaysOnScreen ? "現在画面を維持" : $"遷移先：{ScreenName(step.Transition.To)}");

            AppendRow(
                sb,
                caseId, sysName, sucName, scName, purpose, preconditions,
                (step.Step + 1).ToString(CultureInfo.InvariantCulture),
                ScreenName(step.ScreenId),
                string.Join("\n", inputLines),
                string.Join("、", step.OperationItems.Select(i => i.Name)),
                step.Transition.Event,
                string.Join("\n", responses),
                expected,
                ending);
        }
    }

    private static void WriteServiceSteps(
        StringBuilder sb,
        ServiceFlowGraph graph,
        SystemScenario sc,
        string caseId,
        string sysName,
        string sucName,
        string scName,
        string purpose,
        string preconditions,
        string expected,
        string ending)
    {
        string NodeName(string id) =>
            graph.Nodes.TryGetValue(id, out var n)
                ? n.FormatDisplayName()
                : id;

        for (var i = 0; i < sc.Path.Count; i++)
        {
            if (!graph.Transitions.TryGetValue(sc.Path[i], out var t)) continue;
            var trigger = string.IsNullOrWhiteSpace(t.Guard) ? NodeName(t.From) : $"{NodeName(t.From)} [{t.Guard}]";
            AppendRow(
                sb,
                caseId, sysName, sucName, scName, purpose, preconditions,
                (i + 1).ToString(CultureInfo.InvariantCulture),
                "", "", "",
                trigger,
                NodeName(t.To),
                expected,
                ending);
        }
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

    private static void AppendRow(
        StringBuilder sb,
        string c0, string c1, string c2, string c3, string c4, string c5,
        string c6, string c7, string c8, string c9, string c10, string c11,
        string c12, string c13)
    {
        AppendEscaped(sb, c0); sb.Append(',');
        AppendEscaped(sb, c1); sb.Append(',');
        AppendEscaped(sb, c2); sb.Append(',');
        AppendEscaped(sb, c3); sb.Append(',');
        AppendEscaped(sb, c4); sb.Append(',');
        AppendEscaped(sb, c5); sb.Append(',');
        AppendEscaped(sb, c6); sb.Append(',');
        AppendEscaped(sb, c7); sb.Append(',');
        AppendEscaped(sb, c8); sb.Append(',');
        AppendEscaped(sb, c9); sb.Append(',');
        AppendEscaped(sb, c10); sb.Append(',');
        AppendEscaped(sb, c11); sb.Append(',');
        AppendEscaped(sb, c12); sb.Append(',');
        AppendEscaped(sb, c13);
        sb.Append("\r\n");
    }

    private static void AppendEscaped(StringBuilder sb, string field)
    {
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
