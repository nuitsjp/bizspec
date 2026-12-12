using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>同じ ID の判断規則、実行すべきテスト、対象外の根拠を比較する。表示位置や画像は比較しない。</summary>
internal sealed class ModelChanges
{
    internal sealed record Change<T>(T? Previous, T? Current) where T : class;
    internal sealed record CaseReference(TestSuite Suite, TestCase Test);
    internal sealed record RuleReference(DecisionRuleEntry Entry, IReadOnlyList<TestSuite> Suites,
        IReadOnlyList<CaseReference> Cases);
    internal sealed record Specification(string Kind, string Name, string? Route, string[] Values,
        IReadOnlyList<TestSuite> Suites, IReadOnlyList<CaseReference> Cases);
    internal sealed record Impact(Change<Specification> Difference, IReadOnlyList<Change<CaseReference>> Tests);

    public IReadOnlyList<Change<RuleReference>> Rules { get; }
    public IReadOnlyList<Change<CaseReference>> Tests { get; }
    public IReadOnlyList<Change<ReviewItem>> Reasons { get; }
    public InventoryChanges Inventory { get; }
    public IReadOnlyList<Impact> Impacts { get; }

    public ModelChanges(ModelAnalysisContext previous, ModelAnalysisContext current)
    {
        Inventory = new(previous, current);
        static IEnumerable<(string, string)> Conditions(DecisionRuleEntry entry) =>
            entry.Table.Conditions.Zip(entry.Rule.When).OrderBy(c => c.First, StringComparer.Ordinal);
        var before = new SpecificationIndex(previous);
        var after = new SpecificationIndex(current);
        Rules = Compare(before.Rules, after.Rules, (a, b) =>
            Conditions(a.Entry).SequenceEqual(Conditions(b.Entry)) &&
            a.Entry.Rule.Outcome == b.Entry.Rule.Outcome && a.Entry.OutcomeName == b.Entry.OutcomeName);
        Tests = Compare(CaseIndex(previous), CaseIndex(current), (a, b) =>
            a.Test.Definition.Fingerprint == b.Test.Definition.Fingerprint);
        var changed = Tests.ToDictionary(c => (c.Current ?? c.Previous!).Test.Id, StringComparer.Ordinal);
        Impacts = Compare(before.Entries, after.Entries, (a, b) => a.Values.SequenceEqual(b.Values))
            .Select(diff => new Impact(diff, (diff.Current?.Cases ?? []).Concat(diff.Previous?.Cases ?? [])
                .Select(c => c.Test.Id).Distinct(StringComparer.Ordinal).Where(changed.ContainsKey)
                .Select(id => changed[id]).ToList())).ToArray();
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
}
