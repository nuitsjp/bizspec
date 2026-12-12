namespace BizSpec.Uml;

/// <summary>Checks that a complete diagram and its UMLDI geometry refer to the same elements.</summary>
internal static class UmlGeometry
{
    public static Dictionary<string, (string Source, string Target)> Check(UmlView view)
    {
        var layout = view.Layout;
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        var links = new Dictionary<string, (string Source, string Target)>(StringComparer.Ordinal);

        void Shape(string id, bool required = true)
        {
            shapes.Add(id);
            if (required && !layout.Shapes.ContainsKey(id))
                throw new InvalidDataException($"図 '{view.Diagram.Id}' に要素 '{id}' の図形がありません。");
        }

        void Region(UmlRegion region, bool frame)
        {
            Shape(region.Id, required: frame);
            foreach (var v in region.Vertices)
            {
                Shape(v.Id);
                if (v is not UmlState state) continue;
                foreach (var p in state.ConnectionPoints) Shape(p.Id);
                foreach (var sub in state.Regions) Region(sub, state.IsOrthogonal);
            }
            foreach (var t in region.Transitions.Where(t => t.Kind != UmlTransitionKind.Internal))
                links.Add(t.Id, (t.SourceId, t.TargetId));
        }

        switch (view.Diagram)
        {
            case UmlUseCaseDiagram d:
                if (d.Subject is not null) Shape(d.Subject.Id);
                foreach (var a in d.Actors) Shape(a.Id);
                foreach (var c in d.UseCases) Shape(c.Id);
                foreach (var r in d.Relationships) links.Add(r.Id, (r.Source, r.Target));
                break;
            case UmlClassDiagram d:
                foreach (var p in d.Packages) Shape(p.Id, required: false);
                foreach (var c in d.Classes) Shape(c.Id);
                // Hidden class associations stay in the model and have no UMLDI edge.
                foreach (var r in d.Relationships.Where(r => layout.Edges.ContainsKey(r.Id)))
                    links.Add(r.Id, (r.SourceId, r.TargetId));
                break;
            case UmlActivity d:
                foreach (var p in d.Partitions) Shape(p.Id, required: false);
                foreach (var r in d.InterruptibleRegions) Shape(r.Id, required: false);
                foreach (var n in d.Nodes)
                {
                    Shape(n.Id);
                    if (n is not UmlActionNode action) continue;
                    foreach (var pin in action.Inputs) Shape(pin.Id);
                    foreach (var pin in action.Outputs) Shape(pin.Id);
                }
                foreach (var e in d.Edges) links.Add(e.Id, (e.SourcePinId ?? e.Source, e.TargetPinId ?? e.Target));
                break;
            case UmlStateMachine d:
                foreach (var point in d.ConnectionPoints) Shape(point.Id);
                foreach (var region in d.Regions) Region(region, d.Regions.Count > 1 || d.ConnectionPoints.Count > 0);
                break;
            default: throw new NotSupportedException(view.Diagram.GetType().Name);
        }

        foreach (var id in layout.Shapes.Keys)
            if (!shapes.Contains(id))
                throw new InvalidDataException($"図形 '{id}' に対応するUMLの要素がありません。");
        foreach (var id in links.Keys)
            if (!layout.Edges.ContainsKey(id))
                throw new InvalidDataException($"図 '{view.Diagram.Id}' に関係 '{id}' の線がありません。");
        foreach (var (id, points) in layout.Edges)
        {
            if (!links.TryGetValue(id, out var ends))
                throw new InvalidDataException($"図の線 '{id}' に対応するUMLの関係がありません。");
            if (!layout.Shapes.ContainsKey(ends.Source) || !layout.Shapes.ContainsKey(ends.Target))
                throw new InvalidDataException($"線 '{id}' の両端に図形が必要です。'{ends.Source}', '{ends.Target}'");
            if (points.Count < 2 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                throw new InvalidDataException($"線 '{id}' に2点以上の有限の座標を指定してください。");
        }
        foreach (var id in layout.Labels.Keys)
            if (!layout.Shapes.ContainsKey(id) && !layout.Edges.ContainsKey(id))
                throw new InvalidDataException($"ラベル '{id}' の図形または線がありません。");
        foreach (var b in layout.Shapes.Values.Concat(layout.Labels.Values))
            if (!double.IsFinite(b.X) || !double.IsFinite(b.Y) || !double.IsFinite(b.Right) || !double.IsFinite(b.Bottom)
                || b.Width <= 0 || b.Height <= 0)
                throw new InvalidDataException("図形とラベルには有限の座標と正の幅、高さが必要です。");
        return links;
    }
}
