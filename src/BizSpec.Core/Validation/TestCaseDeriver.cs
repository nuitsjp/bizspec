using System.Security.Cryptography;
using System.Text.Json;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed record DerivedTestStep(string Actor, string Inputs, string Operation, string Action, string Response);

internal sealed record DerivedTestCase(string Rules, string Ending, IReadOnlyList<DerivedTestStep> Steps, string Fingerprint);

internal static class TestCaseDeriver
{
    internal static DerivedTestCase Derive(ModelAnalysisContext context, TestSuite suite, Scenario scenario)
    {
        string rules;
        string ending;
        IReadOnlyList<DerivedTestStep> steps;
        object behavior;
        IReadOnlyList<string> preconditions;

        if (suite is BusinessTests business)
        {
            var sc = (BusinessScenario)scenario;
            var useCase = business.UseCase;
            var graph = context.GetBusinessGraph(useCase);
            var analysis = context.AnalyzeBusinessScenario(useCase, sc);
            var systemsById = context.Model.Systems.ToFirstById(s => s.Id);
            var businessSteps = DeriveBusinessSteps(context, graph, systemsById, analysis);
            steps = businessSteps.Select(step => new DerivedTestStep(step.ActorName, "", step.WorkLabel, step.OutcomeLabel,
                    step.ResponseAndPostconditions)).ToArray();
            rules = FormatBusinessRules(sc, context);
            ending = FormatBusinessEnding(analysis.EndNodes, graph.Nodes);
            preconditions = useCase.Preconditions;
            behavior = new
            {
                useCase.Trigger,
                Transitions = analysis.ExecutedTransitions.Select(id => graph.Transitions[id]),
                Ends = analysis.EndNodes.Order(StringComparer.Ordinal).Select(id =>
                {
                    var node = graph.Nodes[id];
                    return new { node.Id, node.Kind, node.Name, node.Terminate, Postconditions = Ordered(node.Postconditions) };
                }),
                Tasks = businessSteps.Where(step => step.TaskId.Length > 0).Select(step => new
                {
                    Task = TaskContract(context.TasksById[step.TaskId]),
                    step.ActorName,
                    step.OutcomeLabel,
                    Postconditions = Ordered(step.Postconditions),
                }),
                Rules = sc.Rules.OrderBy(reference => reference.Task, StringComparer.Ordinal)
                    .ThenBy(reference => reference.Rule, StringComparer.Ordinal)
                    .Select(reference => Rule(context.TasksById[reference.Task], reference.Rule)),
            };
        }
        else
        {
            var sc = (SystemScenario)scenario;
            var system = suite as SystemTests;
            var task = suite is ManualTests manual ? manual.Task : context.TasksById[system!.UseCase.Refines];
            var outcomes = task.Outcomes.ToFirstById(o => o.Id);
            var outcome = outcomes.GetValueOrDefault(sc.Outcome);
            rules = FormatSystemRules(sc, task);
            ending = FormatSystemEnding(outcome, sc.Outcome);
            preconditions = system?.UseCase.Preconditions ?? [];
            var ui = system is not null ? context.ResolveUi(system.System, system.UseCase) : null;
            object path;
            if (ui is not null)
            {
                var graph = context.GetUiGraph(ui);
                var screenSteps = context.GetScreenSteps(sc, ui);
                steps = DeriveUserSteps(graph, screenSteps).ToArray();
                path = screenSteps?.Select(step => new
                {
                    step.ScreenId,
                    step.Transition,
                    Operations = step.OperationItems.OrderBy(item => item.Id, StringComparer.Ordinal).Select(Item),
                    Inputs = step.Inputs.OrderBy(input => input.Item.Id, StringComparer.Ordinal).Select(input => new
                    {
                        Item = Item(input.Item),
                        input.Value,
                        Violates = input.Violates?.Id,
                        input.ViolatedMessage,
                    }).Concat<object>(step.MissingRequiredInputs.Select(item => new { Missing = Item(item) })),
                }) ?? Enumerable.Empty<object>();
            }
            else
            {
                var graph = system is null ? context.GetManualProcessGraph(task) : context.GetServiceGraph(system.UseCase);
                steps = DeriveServiceSteps(graph, outcomes, sc)
                    .Select(step => new DerivedTestStep("", "", step.FromName, step.ActionOrGuard, step.NextName)).ToArray();
                path = sc.Path.Select(id => graph.Transitions[id]).Select(transition => new
                {
                    Transition = transition,
                    From = graph.Nodes[transition.From],
                    To = graph.Nodes[transition.To],
                });
            }

            behavior = new
            {
                Trigger = system?.UseCase.Trigger,
                Task = TaskContract(task),
                OutcomeId = sc.Outcome,
                Outcome = OutcomeContract(outcome),
                Rules = sc.Rules.Order(StringComparer.Ordinal).Select(id => Rule(task, id)),
                Path = path,
            };
        }

        if (scenario is BusinessScenario { Evidence.Count: > 0 } businessScenario)
            behavior = new
            {
                Flow = behavior,
                Evidence = businessScenario.Evidence.OrderBy(e => e.End, StringComparer.Ordinal)
                    .ThenBy(e => e.Condition, StringComparer.Ordinal).ThenBy(e => e.Transition, StringComparer.Ordinal)
                    .ThenBy(e => e.Occurrence).ThenBy(e => e.Check, StringComparer.Ordinal),
            };

        var content = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Preconditions = Ordered(preconditions),
            ScenarioPreconditions = Ordered(scenario.Preconditions),
            scenario.Path,
            scenario.Expected,
            Behavior = behavior,
        });
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(content));
        return new DerivedTestCase(rules, ending, steps, fingerprint);
    }

    private static object TaskContract(BusinessTask task) =>
        new { task.Id, task.Name, task.Kind, task.Actor, Preconditions = Ordered(task.Preconditions) };

    private static object? Rule(BusinessTask task, string id) =>
        task.DecisionTable is { } table && table.Rules.FirstOrDefault(rule => rule.Id == id) is { } rule
            ? new
            {
                task.Id,
                RuleId = rule.Id,
                Conditions = table.Conditions.Zip(rule.When, (name, value) => new { name, value })
                    .OrderBy(condition => condition.name, StringComparer.Ordinal),
                Outcome = OutcomeContract(task.Outcomes.FirstOrDefault(outcome => outcome.Id == rule.Outcome)),
            }
            : null;

    private static IEnumerable<Postcondition> Ordered(IEnumerable<Postcondition> conditions) =>
        conditions.OrderBy(condition => condition.Id, StringComparer.Ordinal);

    private static IEnumerable<string> Ordered(IEnumerable<string> values) => values.Order(StringComparer.Ordinal);

    private static object? OutcomeContract(TaskOutcome? outcome) =>
        outcome is null ? null : new { outcome.Id, outcome.Name, Postconditions = Ordered(outcome.Postconditions) };

    private static object Item(ScreenItem item) => new
    {
        item.Id,
        item.Name,
        item.Kind,
        item.Control,
        item.Object,
        item.Attribute,
        item.Type,
        item.Length,
        item.Required,
        item.Initial,
        item.Description,
        Validations = item.Validations.OrderBy(validation => validation.Id, StringComparer.Ordinal)
            .Select(validation => new { validation.Id, validation.Rule, validation.Message }),
    };

    internal sealed record DerivedBusinessStep(
        string ActorName,
        string TaskId,
        string TaskName,
        string TaskKindLabel,
        string? SystemName,
        SystemUseCase? RefinedSuc,
        string WorkLabel,
        string OutcomeLabel,
        IReadOnlyList<Postcondition> Postconditions,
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
            responses.AddRange(postconditions.Select(p => p.Text));
            var nextLabel = FormatNode(tr.To);
            if (graph.Nodes.TryGetValue(tr.To, out var toNode) && toNode.Kind == "end")
            {
                responses.Add($"終了：{nextLabel}");
                responses.AddRange(toNode.Postconditions.Select(p => p.Text));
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

    private static IEnumerable<DerivedTestStep> DeriveUserSteps(
        UiFlowGraph uiGraph, IReadOnlyList<ScenarioScreenStep>? steps)
    {
        string ScreenName(string? id) =>
            id is null ? "任意の画面"
            : uiGraph.ScreensById.TryGetValue(id, out var screen) ? screen.Name : id;

        if (steps is null) yield break;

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
            foreach (var missing in step.MissingRequiredInputs)
                inputLines.Add($"{missing.Name}：必須の入力例がありません");
            responses.Add(step.StaysOnScreen ? "現在画面を維持" : $"遷移先：{ScreenName(step.Transition.To)}");

            yield return new DerivedTestStep(
                ScreenName(step.ScreenId),
                string.Join("\n", inputLines),
                string.Join("、", step.OperationItems.Select(i => i.Name)),
                step.Transition.Event,
                string.Join("\n", responses));
        }
    }

    internal sealed record DerivedServiceStep(string FromName, string? Guard, string Destination, string? Description)
    {
        public string ActionOrGuard => string.IsNullOrWhiteSpace(Guard) ? FromName : $"{FromName} [{Guard}]";
        public string NextName => string.IsNullOrWhiteSpace(Description) ? Destination : $"{Destination}：{Description}";
    }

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
            var description = graph.Nodes.TryGetValue(t.To, out var toNode) && toNode.Kind == "action"
                ? toNode.Description : null;
            steps.Add(new DerivedServiceStep(fromName, t.Guard, toName, description));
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
        return $"{head}\n事後条件：{string.Join("／", outcome.Postconditions.Select(p => p.Text))}";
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
                lines.Add($"事後条件：{string.Join("／", end.Postconditions.Select(p => p.Text))}");
            }
        }
        return string.Join("\n", lines);
    }

}
