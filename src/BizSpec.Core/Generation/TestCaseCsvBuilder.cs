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

        var systemsById = model.Systems.ToFirstById(s => s.Id);

        foreach (var suite in context.Tests.Suites)
        {
            if (suite is BusinessTests business)
            {
                var graph = context.GetBusinessGraph(business.UseCase);
                foreach (var test in suite.Cases)
                {
                    var sc = (BusinessScenario)test.Scenario;
                    var analysis = context.AnalyzeBusinessScenario(business.UseCase, sc);
                    var steps = DeriveBusinessSteps(context, graph, systemsById, analysis);
                    var rules = FormatBusinessRules(sc, context);
                    var ending = FormatBusinessEnding(analysis.EndNodes, graph.Nodes);
                    for (var i = 0; i < steps.Count; i++)
                    {
                        var step = steps[i];
                        AppendStep(sb, test, rules, ending, i + 1, step.ActorName, "",
                            step.WorkLabel, step.OutcomeLabel, step.ResponseAndPostconditions);
                    }
                }
                continue;
            }

            var task = suite is ManualTests manual ? manual.Task
                : context.TasksById[((SystemTests)suite).UseCase.Refines];
            var outcomes = task.Outcomes.ToFirstById(o => o.Id);
            var ui = suite is SystemTests system ? context.ResolveUi(system.System, system.UseCase) : null;
            foreach (var test in suite.Cases)
            {
                var sc = (SystemScenario)test.Scenario;
                var rules = FormatSystemRules(sc, task);
                var ending = FormatSystemEnding(outcomes.GetValueOrDefault(sc.Outcome), sc.Outcome);
                if (ui is not null)
                {
                    WriteUserSteps(sb, context, context.GetUiGraph(ui), test, sc, rules, ending);
                    continue;
                }

                var graph = suite is ManualTests ? context.GetManualProcessGraph(task)
                    : context.GetServiceGraph(((SystemTests)suite).UseCase);
                var steps = DeriveServiceSteps(graph, outcomes, sc);
                for (var i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    AppendStep(sb, test, rules, ending, i + 1, "", "", step.FromName, step.ActionOrGuard, step.NextName);
                }
            }
        }
        return sb.ToString();
    }

    private static void AppendStep(StringBuilder sb, TestCase test, string rules, string ending,
        int number, string actor, string inputs, string operation, string action, string response)
    {
        var meta = test.Metadata;
        var sc = test.Scenario;
        AppendFields(sb, [meta.Id, meta.Layer, meta.TargetName, meta.UseCaseName, meta.ScenarioName,
            sc.Purpose, string.Join("\n", sc.Preconditions), rules, number.ToString(CultureInfo.InvariantCulture),
            actor, inputs, operation, action, response, sc.Expected, ending]);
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
        TestCase test,
        SystemScenario sc,
        string rulesText,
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

            AppendStep(sb, test, rulesText, ending, step.Step + 1,
                ScreenName(step.ScreenId),
                string.Join("\n", inputLines),
                string.Join("、", step.OperationItems.Select(i => i.Name)),
                step.Transition.Event,
                string.Join("\n", responses));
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
            lines.Add(table.Describe(rule, ocName));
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
            lines.Add($"{task.Name}：{table.Describe(rule, ocName)}");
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
