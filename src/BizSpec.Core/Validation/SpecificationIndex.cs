using BizSpec.Core.Models;
using static BizSpec.Core.Validation.ModelChanges;

namespace BizSpec.Core.Validation;

/// <summary>仕様を参照するシナリオを、検証済みの経路と入力項目から対応付ける。</summary>
internal sealed class SpecificationIndex
{
    private readonly Dictionary<string, List<TestSuite>> _suites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CaseReference>> _cases = new(StringComparer.Ordinal);
    public Dictionary<string, RuleReference> Rules { get; }
    public Dictionary<string, Specification> Entries { get; } = new(StringComparer.Ordinal);

    public SpecificationIndex(ModelAnalysisContext context)
    {
        foreach (var suite in context.Tests.Suites)
        {
            var tasks = suite switch
            {
                BusinessTests business => business.UseCase.Nodes.Select(n => n.Task).OfType<string>().Distinct(),
                ManualTests manual => [manual.Task.Id],
                SystemTests system => [system.UseCase.Refines],
                _ => throw new InvalidOperationException(),
            };
            foreach (var task in tasks)
            {
                if (!_suites.TryGetValue(task, out var related)) _suites[task] = related = [];
                related.Add(suite);
            }
            foreach (var test in suite.Cases)
            {
                var reference = new CaseReference(suite, test);
                foreach (var key in References(context, reference).Distinct(StringComparer.Ordinal))
                {
                    if (!_cases.TryGetValue(key, out var list)) _cases[key] = list = [];
                    list.Add(reference);
                }
            }
        }

        Rules = context.GetDecisionRuleCoverage().Entries.ToDictionary(e => $"{e.Task.Id}/{e.Rule.Id}",
            e => new RuleReference(e, Suites(e.Task.Id), Cases($"rule/{e.Task.Id}/{e.Rule.Id}")), StringComparer.Ordinal);

        foreach (var task in context.Model.Tasks)
        {
            var related = Suites(task.Id);
            var route = related.FirstOrDefault(s => s is not BusinessTests)?.SpecRoute;
            var taskRoute = $"/business?anchor=task-{Uri.EscapeDataString(task.Id)}";
            Conditions($"task/{task.Id}", task.Name, taskRoute, task.Preconditions, related);
            foreach (var outcome in task.Outcomes)
            {
                var key = $"outcome/{task.Id}/{outcome.Id}";
                var link = route is null ? taskRoute : $"{route}?anchor=outcome-{Uri.EscapeDataString(outcome.Id)}";
                Entries.Add(key, new("作業結果", task.Name, link,
                    [outcome.Name, .. outcome.Postconditions.OrderBy(p => p.Id, StringComparer.Ordinal).Select(p => $"{p.Id}: {p.Text}")], related, Cases(key)));
            }
        }

        foreach (var suite in context.Tests.Suites)
        {
            if (suite is BusinessTests business)
            {
                Conditions(suite.Prefix, suite.Name, suite.SpecRoute, business.UseCase.Preconditions, [suite]);
                foreach (var test in suite.Cases)
                foreach (var group in ((BusinessScenario)test.Scenario).Evidence.GroupBy(e => (e.End, e.Condition)))
                {
                    var (end, condition) = group.Key;
                    var route = $"{suite.SpecRoute}/scenarios/{test.Scenario.Id}";
                    var values = group.Select(link => $"{link.Transition}（{link.Occurrence}回目） / {link.Key}")
                        .Order(StringComparer.Ordinal).ToArray();
                    Entries.Add($"evidence/{test.Id}/{end}/{condition}", new("業務の事後条件の確認先",
                        $"{test.Scenario.Name} · {end}/{condition}", route, values, [suite], [new(suite, test)]));
                }
                foreach (var node in business.UseCase.Nodes.Where(n => n.Kind == "end" && n.Postconditions.Count > 0))
                {
                    var key = $"end/{suite.Prefix}/{node.Id}";
                    Entries.Add(key, new("業務終了時の事後条件", $"{suite.Name} · {node.Name}", suite.SpecRoute,
                        node.Postconditions.OrderBy(p => p.Id, StringComparer.Ordinal).Select(p => $"{p.Id}: {p.Text}").ToArray(), [suite], Cases(key)));
                }
            }
            if (suite is SystemTests system)
                Conditions(suite.Prefix, suite.Name, suite.SpecRoute, system.UseCase.Preconditions, Suites(system.UseCase.Refines));
        }

        foreach (var system in context.Model.Systems)
            foreach (var ui in system.UserInterfaces)
                AddInputs(system, context.GetUiGraph(ui));
    }

    private List<TestSuite> Suites(string taskId) => _suites.GetValueOrDefault(taskId) ?? [];
    private List<CaseReference> Cases(string key) => _cases.GetValueOrDefault(key) ?? [];

    private void Conditions(string key, string name, string? route, List<string> conditions, IReadOnlyList<TestSuite> suites)
    {
        if (conditions.Count > 0)
            Entries.Add(key, new("共通の事前条件", name, route, conditions.Order(StringComparer.Ordinal).ToArray(), suites, Cases(key)));
    }

    private void AddInputs(SystemDefinition system, UiFlowGraph graph)
    {
        var ui = graph.Ui;
        foreach (var (screenId, screen) in graph.SpecIndexByScreenId)
        {
            var route = $"/systems/{system.Id}/ui/{ui.Id}/screens/{screenId}";
            foreach (var item in screen.ItemsById.Values.Where(i => i.Kind == "input"))
            {
                var key = InputKey(system, ui, screenId, item.Id);
                var cases = Cases(key);
                var suites = cases.Select(c => ((SystemTests)c.Suite).UseCase.Refines)
                    .Distinct().SelectMany(Suites).DistinctBy(s => s.Prefix).ToArray();
                var name = $"{graph.ScreensById[screenId].Name} · {item.Name}";
                Entries.Add(key, new("入力項目", name, $"{route}?anchor=item-{Uri.EscapeDataString(item.Id)}",
                    InputValues(item, screen), suites, cases));
            }
        }
    }

    private static string[] InputValues(ScreenItem item, ScreenSpecIndex screen)
    {
        List<string> values = [item.Name, item.Required == true ? "必須" : "任意"];
        if (item.Control is not null) values.Add($"形式：{item.Control}");
        if (item.Type is not null) values.Add($"型：{item.Type}");
        if (item.Length is not null) values.Add($"長さ：{item.Length}");
        if (item.Initial is not null) values.Add($"初期値：{item.Initial}");
        if (item.Object is not null) values.Add($"項目：{item.Object} {item.Attribute}".TrimEnd());
        if (item.Description.Length > 0) values.Add(item.Description);
        foreach (var validation in item.Validations.OrderBy(v => v.Id, StringComparer.Ordinal))
        {
            var message = string.IsNullOrEmpty(validation.Message) ? null : screen.MessagesById[validation.Message];
            values.Add(message is null ? validation.Rule : $"{validation.Rule} → {message.Text}");
        }
        return values.ToArray();
    }

    private static string InputKey(SystemDefinition system, UserInterface ui, string screen, string item) =>
        $"input/{system.Id}/{ui.Id}/{screen}/{item}";

    private static IEnumerable<string> References(ModelAnalysisContext context, CaseReference reference)
    {
        var (suite, test) = reference;
        yield return suite.Prefix;
        if (suite is BusinessTests business)
        {
            var graph = context.GetBusinessGraph(business.UseCase);
            var scenario = (BusinessScenario)test.Scenario;
            var analysis = context.AnalyzeBusinessScenario(business.UseCase, scenario);
            foreach (var id in analysis.ExecutedTransitions)
            {
                var transition = graph.Transitions[id];
                if (graph.Nodes[transition.From].Task is not { } task) continue;
                yield return $"task/{task}";
                yield return $"outcome/{task}/{transition.Outcome}";
            }
            foreach (var end in analysis.EndNodes) yield return $"end/{suite.Prefix}/{end}";
            foreach (var r in scenario.Rules) yield return $"rule/{r.Task}/{r.Rule}";
        }
        else
        {
            var sc = (SystemScenario)test.Scenario;
            var task = suite is ManualTests manual ? manual.Task.Id : ((SystemTests)suite).UseCase.Refines;
            yield return $"task/{task}";
            yield return $"outcome/{task}/{sc.Outcome}";
            foreach (var id in sc.Rules) yield return $"rule/{task}/{id}";
            if (suite is SystemTests system && context.ResolveUi(system.System, system.UseCase) is { } ui)
                foreach (var step in context.GetScreenSteps(sc, ui) ?? [])
                {
                    foreach (var input in step.Inputs) yield return InputKey(system.System, ui, input.ScreenId, input.Item.Id);
                    foreach (var missing in step.MissingRequiredInputs) yield return InputKey(system.System, ui, step.ScreenId!, missing.Id);
                }
        }
    }
}
