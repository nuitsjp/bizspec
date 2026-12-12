using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>作業、システムの記述と、各シナリオが実際に通る作業から業務データの利用箇所を逆引きする。</summary>
internal sealed class ObjectUsageIndex
{
    internal sealed record Usage(TestSuite Suite, string Description, IReadOnlyList<TestCase> Cases);
    internal sealed record TaskUsage(BusinessTask Task, IReadOnlyList<string> Access);

    public ILookup<string, TaskUsage> Tasks { get; }
    public ILookup<string, Usage> Suites { get; }

    public ObjectUsageIndex(ModelAnalysisContext context)
    {
        Tasks = context.Model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal)
            .SelectMany(t => t.Objects.Select(o => (o.Object, Usage: new TaskUsage(t, o.Access))))
            .ToLookup(row => row.Object, row => row.Usage, StringComparer.Ordinal);

        var usages = new List<(string Object, Usage Usage)>();
        foreach (var suite in context.Tests.Suites)
        {
            if (suite is BusinessTests business)
            {
                var graph = context.GetBusinessGraph(business.UseCase);
                var tasks = business.UseCase.Nodes.Where(n => n.Task is not null)
                    .Select(n => context.TasksById[n.Task!]).Distinct()
                    .SelectMany(task => task.Objects.Select(o => (o.Object, Task: task)))
                    .ToLookup(x => x.Object, x => x.Task, StringComparer.Ordinal);
                if (tasks.Count == 0) continue;
                var cases = new Dictionary<string, List<TestCase>>(StringComparer.Ordinal);
                foreach (var test in business.Cases)
                {
                    var flow = context.AnalyzeBusinessScenario(business.UseCase, (BusinessScenario)test.Scenario);
                    var objects = flow.ExecutedTransitions.Select(id => graph.Nodes[graph.Transitions[id].From].Task)
                        .Where(id => id is not null).SelectMany(id => context.TasksById[id!].Objects)
                        .Select(o => o.Object).Distinct(StringComparer.Ordinal);
                    foreach (var id in objects)
                    {
                        if (!cases.TryGetValue(id, out var list)) cases[id] = list = [];
                        list.Add(test);
                    }
                }
                foreach (var group in tasks)
                    usages.Add((group.Key, new(suite, string.Join("、", group.Select(t => t.Name).Distinct()),
                        cases.GetValueOrDefault(group.Key) ?? [])));
            }
            else
            {
                var system = suite as SystemTests;
                var task = suite is ManualTests manual ? manual.Task : context.TasksById[system!.UseCase.Refines];
                var use = system?.UseCase.Objects ?? [];
                foreach (var id in task.Objects.Select(o => o.Object).Union(use.Select(o => o.Object), StringComparer.Ordinal))
                {
                    var details = use.Where(o => o.Object == id).Select(o => o.Usage).Where(s => s.Length != 0);
                    usages.Add((id, new(suite, string.Join("、", details.DefaultIfEmpty($"作業「{task.Name}」で使用")), suite.Cases)));
                }
            }
        }
        Suites = usages.ToLookup(item => item.Object, item => item.Usage, StringComparer.Ordinal);
    }
}
