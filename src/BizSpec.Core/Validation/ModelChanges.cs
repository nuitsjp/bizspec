using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>同じ ID の判断規則、実行すべきテスト、対象外の根拠を比較する。表示位置や画像は比較しない。</summary>
internal sealed class ModelChanges
{
    internal sealed record Change<T>(T? Previous, T? Current) where T : class;
    internal sealed record CaseReference(TestSuite Suite, TestCase Test);
    internal sealed record RuleReference(DecisionRuleEntry Entry, IReadOnlyList<TestSuite> Suites,
        IReadOnlyList<CaseReference> Cases);

    public IReadOnlyList<Change<RuleReference>> Rules { get; }
    public IReadOnlyList<Change<CaseReference>> Tests { get; }
    public IReadOnlyList<Change<ReviewItem>> Reasons { get; }

    public ModelChanges(ModelAnalysisContext previous, ModelAnalysisContext current)
    {
        static IEnumerable<(string, string)> Conditions(DecisionRuleEntry entry) =>
            entry.Table.Conditions.Zip(entry.Rule.When).OrderBy(c => c.First, StringComparer.Ordinal);
        Rules = Compare(RuleIndex(previous), RuleIndex(current), (a, b) =>
            Conditions(a.Entry).SequenceEqual(Conditions(b.Entry)) &&
            a.Entry.Rule.Outcome == b.Entry.Rule.Outcome && a.Entry.OutcomeName == b.Entry.OutcomeName);
        Tests = Compare(CaseIndex(previous), CaseIndex(current), (a, b) =>
            a.Test.Definition.Fingerprint == b.Test.Definition.Fingerprint);
        Reasons = Compare(ReasonIndex(previous.GetCoverageReview()), ReasonIndex(current.GetCoverageReview()),
            (a, b) => a.Reason == b.Reason);
    }

    private static IReadOnlyList<Change<T>> Compare<T>(Dictionary<string, T> before, Dictionary<string, T> after,
        Func<T, T, bool> same) where T : class
    {
        var changes = new List<Change<T>>();
        foreach (var id in before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var previous = before.GetValueOrDefault(id);
            var current = after.GetValueOrDefault(id);
            if (previous is null || current is null || !same(previous, current))
                changes.Add(new(previous, current));
        }
        return changes;
    }

    private static Dictionary<string, CaseReference> CaseIndex(ModelAnalysisContext context) =>
        context.Tests.Suites.SelectMany(s => s.Cases.Select(t => new CaseReference(s, t)))
            .ToDictionary(r => r.Test.Id, StringComparer.Ordinal);

    private static Dictionary<string, ReviewItem> ReasonIndex(CoverageReview review) =>
        review.Excluded.Concat(review.LocalExclusions).Concat(review.Omissions)
            .ToDictionary(e => $"{e.Kind}:{e.Route}/{e.Id}", StringComparer.Ordinal);

    private static Dictionary<string, RuleReference> RuleIndex(ModelAnalysisContext context)
    {
        var suites = new Dictionary<string, List<TestSuite>>(StringComparer.Ordinal);
        var references = new Dictionary<(string Task, string Rule), List<CaseReference>>();
        foreach (var suite in context.Tests.Suites)
        {
            IEnumerable<string> tasks = suite switch
            {
                BusinessTests business => business.UseCase.Nodes.Where(n => n.Task != null).Select(n => n.Task!).Distinct(),
                ManualTests manual => [manual.Task.Id],
                SystemTests system => [system.UseCase.Refines],
                _ => []
            };
            foreach (var task in tasks)
            {
                if (!suites.TryGetValue(task, out var entries)) suites[task] = entries = [];
                entries.Add(suite);
            }

            foreach (var test in suite.Cases)
            {
                IEnumerable<(string, string)> rules = test.Scenario switch
                {
                    BusinessScenario business => business.Rules.Select(r => (r.Task, r.Rule)),
                    SystemScenario other => other.Rules.Select(id =>
                        (suite is ManualTests manual ? manual.Task.Id : ((SystemTests)suite).UseCase.Refines, id)),
                    _ => []
                };
                foreach (var key in rules.Distinct())
                {
                    if (!references.TryGetValue(key, out var cases)) references[key] = cases = [];
                    cases.Add(new(suite, test));
                }
            }
        }
        return context.GetDecisionRuleCoverage().Entries.ToDictionary(e => $"{e.Task.Id}/{e.Rule.Id}",
            e => new RuleReference(e, suites.GetValueOrDefault(e.Task.Id) ?? [],
                references.GetValueOrDefault((e.Task.Id, e.Rule.Id)) ?? []), StringComparer.Ordinal);
    }
}
