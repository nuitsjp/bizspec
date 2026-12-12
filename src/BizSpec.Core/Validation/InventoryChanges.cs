using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

/// <summary>読み込んだファイル、遷移、テストケースを同じ識別子で照合する。</summary>
internal sealed record InventoryChanges
{
    internal sealed record Items(string Kind, int Previous, int Current, string[] Added, string[] Removed)
    {
        public static Items Compare(string kind, IEnumerable<string> before, IEnumerable<string> after)
        {
            var previous = before.ToHashSet(StringComparer.Ordinal);
            var current = after.ToHashSet(StringComparer.Ordinal);
            return new(kind, previous.Count, current.Count,
                current.Where(id => !previous.Contains(id)).Order(StringComparer.Ordinal).ToArray(),
                previous.Where(id => !current.Contains(id)).Order(StringComparer.Ordinal).ToArray());
        }
    }

    public Items Files { get; }
    public Items Transitions { get; }
    public Items TestCases { get; }
    internal IEnumerable<Items> Groups => [Files, Transitions, TestCases];
    public bool HasRemovals => Groups.Any(items => items.Removed.Length > 0);

    public InventoryChanges(ModelAnalysisContext previous, ModelAnalysisContext current)
    {
        Files = Items.Compare("ファイル", previous.Model.FileVersions.Keys, current.Model.FileVersions.Keys);
        Transitions = Items.Compare("遷移", TransitionIds(previous.Model), TransitionIds(current.Model));
        TestCases = Items.Compare("テストケース", previous.Tests.CaseIds, current.Tests.CaseIds);
    }

    internal static IEnumerable<string> TransitionIds(BizSpecModel model)
    {
        foreach (var buc in model.BusinessUseCases)
            foreach (var t in buc.Transitions)
                yield return $"business/use-cases/{buc.Id}/{t.Id}";

        foreach (var task in model.Tasks)
            if (task.Process is not null)
                foreach (var t in task.Process.Transitions)
                    yield return $"business/tasks/{task.Id}/{t.Id}";

        foreach (var system in model.Systems)
        {
            foreach (var ui in system.UserInterfaces)
                foreach (var t in ui.Transitions)
                    yield return $"systems/{system.Id}/ui/{ui.Id}/{t.Id}";
            foreach (var uc in system.SystemUseCases.Where(u => u.Kind == "service"))
                foreach (var t in uc.Transitions)
                    yield return $"systems/{system.Id}/use-cases/{uc.Id}/{t.Id}";
        }
    }
}
