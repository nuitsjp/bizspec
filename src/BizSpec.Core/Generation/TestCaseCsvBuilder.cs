using System.Globalization;
using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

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

        var systemsById = model.Systems.ToFirstById(s => s.Id);

        // 1. ビジネスユースケーステスト
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            var graph = context.GetBusinessGraph(buc);
            foreach (var sc in buc.Scenarios)
            {
                var analysis = context.AnalyzeBusinessScenario(buc, sc);
                if (analysis.Errors.Count > 0) continue;

                var caseId = $"business/{buc.Id}/{sc.Id}";
                var preconditions = string.Join("\n", sc.Preconditions);
                var rulesText = FormatBusinessRules(sc, context);
                var ending = FormatBusinessEnding(analysis.EndNodes, graph.Nodes);

                WriteBusinessSteps(
                    sb, context, graph, systemsById, analysis,
                    caseId, buc.Name, sc.Name, sc.Purpose, preconditions, rulesText, sc.Expected, ending);
            }
        }

        // 1b. マニュアル作業の内部手順テスト（ADR-69）
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.Kind != "manual" || task.Process is null) continue;
            var graph = context.GetManualProcessGraph(task);
            var outcomesById = task.Outcomes.ToFirstById(o => o.Id);
            foreach (var sc in task.Process.Scenarios)
            {
                outcomesById.TryGetValue(sc.Outcome, out var outcome);
                var caseId = $"business/tasks/{task.Id}/{sc.Id}";
                var preconditions = string.Join("\n", sc.Preconditions);
                var rulesText = FormatSystemRules(sc, task);
                var ending = FormatSystemEnding(outcome, sc.Outcome);
                WriteServiceSteps(
                    sb, graph, outcomesById, sc,
                    caseId, "ビジネス（マニュアル作業）", "ビジネス", task.Name, sc.Name, sc.Purpose, preconditions, rulesText, sc.Expected, ending);
            }
        }

        // 2. システムユースケーステスト
        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                context.TasksById.TryGetValue(suc.Refines, out var task);
                var outcomesById = task is not null
                    ? task.Outcomes.ToFirstById(o => o.Id)
                    : new Dictionary<string, TaskOutcome>(StringComparer.Ordinal);
                var ui = context.ResolveUi(sys, suc);
                var uiGraph = ui is not null ? context.GetUiGraph(ui) : null;
                var serviceGraph = ui is null ? context.GetServiceGraph(suc) : null;

                foreach (var sc in suc.Scenarios)
                {
                    outcomesById.TryGetValue(sc.Outcome, out var outcome);
                    var caseId = $"{sys.Id}/{suc.Id}/{sc.Id}";
                    var preconditions = string.Join("\n", sc.Preconditions);
                    var rulesText = FormatSystemRules(sc, task);
                    var ending = FormatSystemEnding(outcome, sc.Outcome);

                    if (uiGraph is not null)
                    {
                        WriteUserSteps(
                            sb, context, uiGraph, sc,
                            caseId, sys.Name, suc.Name, sc.Name, sc.Purpose, preconditions, rulesText, sc.Expected, ending);
                    }
                    else
                    {
                        WriteServiceSteps(
                            sb, serviceGraph!, outcomesById, sc,
                            caseId, "システム", sys.Name, suc.Name, sc.Name, sc.Purpose, preconditions, rulesText, sc.Expected, ending);
                    }
                }
            }
        }
        return sb.ToString();
    }

    private static void WriteBusinessSteps(
        StringBuilder sb,
        ModelAnalysisContext context,
        BusinessFlowGraph graph,
        Dictionary<string, SystemDefinition> systemsById,
        ScenarioFlowAnalysis analysis,
        string caseId,
        string bucName,
        string scName,
        string purpose,
        string preconditions,
        string rulesText,
        string expected,
        string ending)
    {
        var steps = DeriveBusinessSteps(context, graph, systemsById, analysis);
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            AppendRow(
                sb,
                caseId, "ビジネス", "ビジネス", bucName, scName, purpose, preconditions, rulesText,
                (i + 1).ToString(CultureInfo.InvariantCulture),
                step.ActorName,
                "",
                step.WorkLabel,
                step.OutcomeLabel,
                step.ResponseAndPostconditions,
                expected,
                ending);
        }
    }

    internal sealed record DerivedBusinessStep(
        string ActorName,
        string TaskId,
        string TaskName,
        string TaskKindLabel,
        string? SystemName,
        SystemUseCase? RefinedSuc,
        string WorkLabel,
        string OutcomeLabel,
        IReadOnlyList<string> Postconditions,
        string NextNodeLabel,
        string ResponseAndPostconditions);

    internal static List<DerivedBusinessStep> DeriveBusinessSteps(
        ModelAnalysisContext context,
        BusinessFlowGraph graph,
        Dictionary<string, SystemDefinition> systemsById,
        ScenarioFlowAnalysis analysis)
    {
        string FormatNode(string nodeId)
        {
            if (!graph.Nodes.TryGetValue(nodeId, out var n)) return nodeId;
            if (n.Kind == "task" && n.Task is not null && context.TasksById.TryGetValue(n.Task, out var t)) return t.Name;
            return n.Kind switch
            {
                "start" => "開始",
                "end" => (string.IsNullOrWhiteSpace(n.Name) ? "終了" : n.Name!) + (n.Terminate ? "（全体終了）" : ""),
                "fork" => "並行分岐",
                "join" => "並行合流",
                _ => n.Name ?? n.Id,
            };
        }

        var steps = new List<DerivedBusinessStep>();
        foreach (var tid in analysis.ExecutedTransitions)
        {
            if (!graph.Transitions.TryGetValue(tid, out var tr)) continue;
            if (!graph.Nodes.TryGetValue(tr.From, out var fromNode)) continue;
            if (fromNode.Kind != "task" || fromNode.Task is null || !context.TasksById.TryGetValue(fromNode.Task, out var task)) continue;

            var actorName = context.ActorsById.TryGetValue(task.Actor, out var actor) ? actor.Name : task.Actor;
            var kindLabel = task.Kind switch
            {
                "user" => "ユーザー作業",
                "service" => "サービス作業",
                "manual" => "マニュアル作業",
                _ => task.Kind,
            };
            context.SystemUseCaseByTaskId.TryGetValue(task.Id, out var suc);
            string? sysName = suc is not null && systemsById.TryGetValue(suc.SystemId, out var sys) ? sys.Name : null;
            var workLabel = suc is not null
                ? $"{task.Name}（{kindLabel}／{(sysName is not null ? sysName + "：" : "")}{suc.Name}）"
                : $"{task.Name}（{kindLabel}）";

            var outcome = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, tr.Outcome, StringComparison.Ordinal));
            var outcomeLabel = outcome is not null ? outcome.Name : tr.Outcome ?? "—";
            var postconditions = outcome?.Postconditions ?? [];

            var responses = new List<string>();
            responses.AddRange(postconditions);
            var nextLabel = FormatNode(tr.To);
            if (graph.Nodes.TryGetValue(tr.To, out var toNode) && toNode.Kind == "end")
            {
                responses.Add($"終了：{nextLabel}");
                responses.AddRange(toNode.Postconditions);
            }
            else
            {
                responses.Add($"次：{nextLabel}");
            }

            steps.Add(new DerivedBusinessStep(
                actorName,
                task.Id,
                task.Name,
                kindLabel,
                sysName,
                suc,
                workLabel,
                outcomeLabel,
                postconditions,
                nextLabel,
                string.Join("\n", responses)));
        }

        if (steps.Count == 0 && analysis.ExecutedTransitions.Count > 0)
        {
            var lastTr = graph.Transitions[analysis.ExecutedTransitions[^1]];
            var endLabel = FormatNode(lastTr.To);
            steps.Add(new DerivedBusinessStep("", "", "", "", null, null, "—", "—", [], endLabel, $"終了：{endLabel}"));
        }
        return steps;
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
        string rulesText,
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
                caseId, "システム", sysName, sucName, scName, purpose, preconditions, rulesText,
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

    internal sealed record DerivedServiceStep(string FromName, string ActionOrGuard, string NextName);

    internal static List<DerivedServiceStep> DeriveServiceSteps(
        ServiceFlowGraph graph,
        Dictionary<string, TaskOutcome> outcomesById,
        SystemScenario sc)
    {
        var outcomeNames = outcomesById.ToDictionary(kv => kv.Key, kv => kv.Value.Name, StringComparer.Ordinal);
        string NodeName(string id) =>
            graph.Nodes.TryGetValue(id, out var n)
                ? n.FormatDisplayName(outcomeNames, includeEndOutcome: true)
                : id;

        var steps = new List<DerivedServiceStep>(sc.Path.Count);
        foreach (var tid in sc.Path)
        {
            if (!graph.Transitions.TryGetValue(tid, out var t)) continue;
            var fromName = NodeName(t.From);
            var toName = NodeName(t.To);
            var trigger = string.IsNullOrWhiteSpace(t.Guard) ? fromName : $"{fromName} [{t.Guard}]";
            var response = toName;
            if (graph.Nodes.TryGetValue(t.To, out var toNode) && toNode.Kind == "action" && !string.IsNullOrWhiteSpace(toNode.Description))
            {
                response = $"{toName}：{toNode.Description}";
            }
            steps.Add(new DerivedServiceStep(fromName, trigger, response));
        }
        return steps;
    }

    private static void WriteServiceSteps(
        StringBuilder sb,
        ServiceFlowGraph graph,
        Dictionary<string, TaskOutcome> outcomesById,
        SystemScenario sc,
        string caseId,
        string layerLabel,
        string targetName,
        string sucName,
        string scName,
        string purpose,
        string preconditions,
        string rulesText,
        string expected,
        string ending)
    {
        var steps = DeriveServiceSteps(graph, outcomesById, sc);
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            AppendRow(
                sb,
                caseId, layerLabel, targetName, sucName, scName, purpose, preconditions, rulesText,
                (i + 1).ToString(CultureInfo.InvariantCulture),
                "",
                "",
                step.FromName,
                step.ActionOrGuard,
                step.NextName,
                expected,
                ending);
        }
    }

    internal static string FormatRuleSummary(DecisionTable table, DecisionRule rule, string outcomeName)
    {
        var parts = new List<string>(table.Conditions.Count);
        for (var i = 0; i < table.Conditions.Count && i < rule.When.Count; i++)
        {
            parts.Add($"{table.Conditions[i]}={rule.When[i]}");
        }
        return $"{string.Join("、", parts)} → {outcomeName}";
    }

    private static string FormatSystemRules(SystemScenario sc, BusinessTask? task)
    {
        if (sc.Rules.Count == 0 || task?.DecisionTable is not { } table) return "";
        var outcomeNames = task.Outcomes.ToFirstById(o => o.Id);
        var rulesById = table.Rules.ToFirstById(r => r.Id);
        var lines = new List<string>(sc.Rules.Count);
        foreach (var rid in sc.Rules)
        {
            if (!rulesById.TryGetValue(rid, out var rule)) continue;
            var ocName = outcomeNames.TryGetValue(rule.Outcome, out var oc) ? oc.Name : rule.Outcome;
            lines.Add(FormatRuleSummary(table, rule, ocName));
        }
        return string.Join("\n", lines);
    }

    private static string FormatBusinessRules(BusinessScenario sc, ModelAnalysisContext context)
    {
        if (sc.Rules.Count == 0) return "";
        var lines = new List<string>(sc.Rules.Count);
        foreach (var rref in sc.Rules)
        {
            if (!context.TasksById.TryGetValue(rref.Task, out var task) || task.DecisionTable is not { } table) continue;
            var rule = table.Rules.FirstOrDefault(r => string.Equals(r.Id, rref.Rule, StringComparison.Ordinal));
            if (rule is null) continue;
            var ocName = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, rule.Outcome, StringComparison.Ordinal))?.Name ?? rule.Outcome;
            lines.Add($"{task.Name}：{FormatRuleSummary(table, rule, ocName)}");
        }
        return string.Join("\n", lines);
    }

    private static string FormatSystemEnding(TaskOutcome? outcome, string fallbackOutcomeId)
    {
        var name = outcome?.Name ?? fallbackOutcomeId;
        var head = $"作業結果「{name}」";
        if (outcome is null || outcome.Postconditions.Count == 0) return head;
        return $"{head}\n事後条件：{string.Join("／", outcome.Postconditions)}";
    }

    private static string FormatBusinessEnding(IReadOnlyList<string> endIds, Dictionary<string, BusinessNode> nodes)
    {
        var lines = new List<string>();
        foreach (var id in endIds.Distinct(StringComparer.Ordinal))
        {
            if (!nodes.TryGetValue(id, out var end)) continue;
            var name = (string.IsNullOrWhiteSpace(end.Name) ? id : end.Name!) + (end.Terminate ? "（全体終了）" : "");
            lines.Add(name);
            if (end.Postconditions.Count > 0)
            {
                lines.Add($"事後条件：{string.Join("／", end.Postconditions)}");
            }
        }
        return string.Join("\n", lines);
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
        string c0, string c1, string c2, string c3, string c4, string c5, string c6, string c7,
        string c8, string c9, string c10, string c11, string c12, string c13, string c14, string c15)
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
        AppendEscaped(sb, c13); sb.Append(',');
        AppendEscaped(sb, c14); sb.Append(',');
        AppendEscaped(sb, c15);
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
