namespace BizSpec.Uml;

public static partial class UmlValidator
{
    // UML 2.5.1 §§9.2, 18. An extension location is a reference to a point of the extended case.
    public static IReadOnlyList<UmlDiagnostic> Validate(UmlUseCaseDiagram diagram)
    {
        var errors = new List<UmlDiagnostic>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var actors = new HashSet<string>(StringComparer.Ordinal);
        var cases = new Dictionary<string, UmlUseCase>(StringComparer.Ordinal);

        void CheckId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                errors.Add(new("UC_ID", id, "要素のIDが空か、同じ図で重複しています。"));
        }

        void CheckName(string id, string name)
        {
            CheckId(id);
            if (string.IsNullOrWhiteSpace(name))
                errors.Add(new("UC_NAME", id, "名前を指定してください。"));
        }

        if (diagram.Subject is { } subject) CheckId(subject.Id);
        foreach (var actor in diagram.Actors)
        {
            CheckName(actor.Id, actor.Name);
            actors.Add(actor.Id);
        }
        foreach (var useCase in diagram.UseCases)
        {
            CheckName(useCase.Id, useCase.Name);
            cases.TryAdd(useCase.Id, useCase);
            foreach (var point in useCase.ExtensionPoints) CheckName(point.Id, point.Name);
        }
        foreach (var link in diagram.Relationships)
        {
            CheckId(link.Id);
            var fromActor = actors.Contains(link.Source);
            var toActor = actors.Contains(link.Target);
            var fromCase = cases.ContainsKey(link.Source);
            var toCase = cases.TryGetValue(link.Target, out var target);
            var valid = link.Kind switch
            {
                UmlUseCaseLinkKind.Association => (fromActor && toCase) || (fromCase && toActor),
                UmlUseCaseLinkKind.Generalization => (fromActor && toActor) || (fromCase && toCase),
                UmlUseCaseLinkKind.Include or UmlUseCaseLinkKind.Extend => fromCase && toCase,
                _ => false
            };
            if (!valid)
                errors.Add(new("UC_ENDPOINT", link.Id, $"関係 {link.Kind} の接続先が見つからないか、要素の種類が合いません。"));
            if (link.Kind == UmlUseCaseLinkKind.Extend)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (link.ExtensionLocations.Count == 0 || link.ExtensionLocations.Any(id =>
                    !seen.Add(id) || target is null || !target.ExtensionPoints.Any(p => p.Id == id)))
                    errors.Add(new("UC_EXTENSION_LOCATION", link.Id, "拡張先のユースケースが持つ拡張点を重複なく指定してください。"));
            }
            else if (link.Condition is not null || link.ExtensionLocations.Count > 0)
                errors.Add(new("UC_EXTENSION", link.Id, "拡張条件と拡張点を指定できるのは extend だけです。"));
        }

        foreach (var kind in new[] { UmlUseCaseLinkKind.Include, UmlUseCaseLinkKind.Generalization })
        {
            var edges = diagram.Relationships.Where(l => l.Kind == kind).ToLookup(l => l.Source, StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var active = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<(string Id, IEnumerator<UmlUseCaseLink> Edges)>();
            foreach (var group in edges)
            {
                if (!visited.Add(group.Key)) continue;
                active.Add(group.Key);
                stack.Push((group.Key, group.GetEnumerator()));
                while (stack.TryPeek(out var state))
                {
                    if (!state.Edges.MoveNext())
                    {
                        state.Edges.Dispose();
                        active.Remove(state.Id);
                        stack.Pop();
                        continue;
                    }
                    var link = state.Edges.Current;
                    if (active.Contains(link.Target))
                        errors.Add(new("UC_CYCLE", link.Id, $"関係 {kind} が循環しています。"));
                    else if (visited.Add(link.Target))
                    {
                        active.Add(link.Target);
                        stack.Push((link.Target, edges[link.Target].GetEnumerator()));
                    }
                }
            }
        }
        return errors;
    }
}
