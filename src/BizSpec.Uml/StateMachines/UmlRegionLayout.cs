using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Uml;

/// <summary>Nested regions occupy adjacent columns inside their owning state.</summary>
internal static class UmlRegionLayout
{
    public static bool IsHierarchical(UmlStateMachine machine)
    {
        if (machine.ConnectionPoints.Count > 0 || machine.Regions.Count != 1) return true;
        var root = machine.Regions[0];
        if (root.States.Any(s => s.IsComposite) && (root.States.Count != 1 ||
            root.Transitions.Any(t => t.Kind == UmlTransitionKind.External &&
                (t.TargetId != root.States[0].Id || !root.Pseudostates.Any(p => p.Id == t.SourceId))))) return true;
        return Regions(machine.Regions).Any(r =>
            r.FinalStates.Count > 0 || r.Pseudostates.Any(p => p.Kind != UmlPseudostateKind.Initial) ||
            r.States.Any(s => s.IsOrthogonal || s.ConnectionPoints.Count > 0 || s.Entry != null ||
                s.Exit != null || s.DoActivity != null || s.Regions.Any(c => c.States.Any(v => v.IsComposite))) ||
            r.Transitions.Any(t => (t.IsSelf && t.Kind == UmlTransitionKind.External) ||
                (t.Effect != null && r.Pseudostates.Any(p => p.Id == t.SourceId))));
    }

    internal static IEnumerable<UmlRegion> Regions(IReadOnlyList<UmlRegion> roots)
    {
        foreach (var region in roots)
        {
            yield return region;
            foreach (var state in region.States)
                foreach (var nested in Regions(state.Regions)) yield return nested;
        }
    }

    internal static IEnumerable<string> Body(UmlState state, UmlRegion region)
    {
        if (state.Entry is not null) yield return "entry / " + state.Entry.Body;
        if (state.DoActivity is not null) yield return "do / " + state.DoActivity.Body;
        if (state.Exit is not null) yield return "exit / " + state.Exit.Body;
        foreach (var t in state.InternalTransitions.Concat(
            region.Transitions.Where(t => t.Kind == UmlTransitionKind.Internal && t.SourceId == state.Id)))
            yield return t.FormatLabel();
    }

    // A traversal from the initial vertex keeps the common path on a single axis.
    private static List<UmlVertex> Order(UmlRegion region)
    {
        var all = region.Vertices.ToDictionary(v => v.Id);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var state in region.States)
        {
            foreach (var point in state.ConnectionPoints) owners[point.Id] = state.Id;
            foreach (var child in Regions(state.Regions).SelectMany(r => r.Vertices)) owners[child.Id] = state.Id;
        }
        var outgoing = region.Transitions.ToLookup(t => owners.GetValueOrDefault(t.SourceId, t.SourceId),
            t => owners.GetValueOrDefault(t.TargetId, t.TargetId));
        var ordered = new List<UmlVertex>();
        var queue = new Queue<string>();
        var starts = region.Pseudostates.Where(p => p.Kind == UmlPseudostateKind.Initial).Cast<UmlVertex>()
            .Concat(region.Vertices);
        foreach (var start in starts)
        {
            queue.Enqueue(start.Id);
            while (queue.TryDequeue(out var id))
            {
                if (!all.Remove(id, out var vertex)) continue;
                ordered.Add(vertex);
                foreach (var target in outgoing[id]) queue.Enqueue(target);
            }
        }
        return ordered;
    }

    private static IEnumerable<UmlTransition> Routes(UmlRegion r) =>
        r.Transitions.Where(t => t.Kind != UmlTransitionKind.Internal);

    private static (double Width, double Height) LabelSize(UmlTransition t) =>
        t.FormatLabel() is { Length: > 0 } text ? LabelPillSize(WrapText(text, 20)) : (0, 0);

    public static UmlLayout Create(UmlStateMachine machine)
    {
        var layout = new UmlLayout();
        var ordered = Regions(machine.Regions).ToDictionary(r => r.Id, Order);
        var headers = new Dictionary<string, double>();
        var sizes = new Dictionary<string, (double Width, double Height)>();
        var lanes = new Dictionary<string, double>();
        var centers = new Dictionary<string, double>();
        var gaps = new Dictionary<string, double>();
        foreach (var region in machine.Regions) Measure(region);
        var width = machine.Regions.Sum(r => sizes[r.Id].Width);
        var height = machine.Regions.Max(r => sizes[r.Id].Height);
        var area = new UmlBounds(28, 28, width, height);
        Place(machine.Regions, area);
        Connect(machine.ConnectionPoints, area);
        foreach (var region in Regions(machine.Regions))
            foreach (var transition in Routes(region)) Route(transition, region);
        return layout;

        void Measure(UmlRegion region)
        {
            var vertices = ordered[region.Id];
            double contentWidth = Math.Max(120, EstimateTextWidth(region.Name) + 16);
            double contentHeight = 28;
            foreach (var v in vertices)
            {
                double w = 22, h = 22;
                if (v is UmlState state)
                {
                    var body = Body(state, region).ToArray();
                    w = Math.Max(148, body.Prepend(state.Name).Max(line => EstimateTextWidth(line)) + 30);
                    h = body.Length == 0 ? 42 : 44 + body.Length * 18;
                    headers[state.Id] = h;
                    if (state.IsComposite)
                    {
                        foreach (var child in state.Regions) Measure(child);
                        w = Math.Max(w, state.Regions.Sum(r => sizes[r.Id].Width) + 16);
                        h += state.Regions.Max(r => sizes[r.Id].Height) + 10;
                    }
                }
                else if (v is UmlPseudostate p)
                {
                    (w, h) = p.Kind switch
                    {
                        UmlPseudostateKind.Join or UmlPseudostateKind.Fork => (92, 7),
                        UmlPseudostateKind.Junction => (12, 12),
                        UmlPseudostateKind.DeepHistory or UmlPseudostateKind.ShallowHistory => (32, 32),
                        UmlPseudostateKind.Choice => (34, 34),
                        UmlPseudostateKind.Initial => (16, 16),
                        _ => (22, 22)
                    };
                }
                sizes[v.Id] = (w, h);
                gaps[v.Id] = 44;
                contentWidth = Math.Max(contentWidth, w);
                contentHeight += h;
            }

            var index = vertices.Index().ToDictionary(e => e.Item.Id, e => e.Index);
            var pairs = new HashSet<(string From, string To)>();
            double right = 0;
            foreach (var t in Routes(region))
            {
                var (labelW, labelH) = LabelSize(t);
                if (index.TryGetValue(t.SourceId, out var a) && index.TryGetValue(t.TargetId, out var b))
                {
                    if (a + 1 == b && pairs.Add((t.SourceId, t.TargetId)))
                    {
                        gaps[t.SourceId] = Math.Max(gaps[t.SourceId], labelH + 32);
                        contentWidth = Math.Max(contentWidth, labelW);
                    }
                    else
                    {
                        lanes[t.Id] = right + 28;
                        right += 36 + labelW;
                    }
                }
            }
            centers[region.Id] = 20 + contentWidth / 2;
            sizes[region.Id] = (contentWidth + 40 + right, contentHeight + vertices.Sum(v => gaps[v.Id]));
        }

        void Place(IReadOnlyList<UmlRegion> regions, UmlBounds bounds)
        {
            var x = bounds.Cx - regions.Sum(r => sizes[r.Id].Width) / 2;
            foreach (var region in regions)
            {
                var rect = new UmlBounds(x, bounds.Y, sizes[region.Id].Width, bounds.Height);
                layout.Shapes[region.Id] = rect;
                var y = rect.Y + 28;
                foreach (var v in ordered[region.Id])
                {
                    var (w, h) = sizes[v.Id];
                    var shape = new UmlBounds(x + centers[region.Id] - w / 2, y, w, h);
                    layout.Shapes[v.Id] = shape;
                    if (v is UmlState { IsComposite: true } state)
                    {
                        var header = headers[state.Id];
                        Place(state.Regions, new(shape.X + 8, y + header, w - 16, h - header - 10));
                        Connect(state.ConnectionPoints, shape);
                    }
                    y += h + gaps[v.Id];
                }
                x += rect.Width;
            }
        }

        void Connect(IReadOnlyList<UmlPseudostate> points, UmlBounds box)
        {
            foreach (var (i, p) in points.Index())
            {
                var x = p.Kind == UmlPseudostateKind.EntryPoint ? box.X : box.Right;
                var y = box.Y + (i + 1) * box.Height / (points.Count + 1);
                layout.Shapes[p.Id] = new(x - 9, y - 9, 18, 18);
            }
        }

        void Route(UmlTransition t, UmlRegion r)
        {
            var a = layout.Shapes[t.SourceId];
            var b = layout.Shapes[t.TargetId];
            var (w, h) = LabelSize(t);
            double cx, cy;
            if (lanes.TryGetValue(t.Id, out var offset))
            {
                var x = layout.Shapes[r.Id].X + centers[r.Id] * 2 - 20 + offset;
                var y1 = t.IsSelf ? a.Cy - 10 : a.Cy;
                var y2 = t.IsSelf ? b.Cy + 10 : b.Cy;
                layout.Edges[t.Id] = [new(a.Right, y1), new(x, y1), new(x, y2), new(b.Right, y2)];
                cx = x + w / 2 + 4;
                cy = (y1 + y2) / 2;
            }
            else if (a.Bottom <= b.Y || b.Bottom <= a.Y)
            {
                var from = a.Cy < b.Cy ? a.Bottom : a.Y;
                var to = a.Cy < b.Cy ? b.Y : b.Bottom;
                cx = (a.Cx + b.Cx) / 2;
                cy = (from + to) / 2;
                layout.Edges[t.Id] = Math.Abs(a.Cx - b.Cx) < 0.01
                    ? [new(a.Cx, from), new(b.Cx, to)]
                    : [new(a.Cx, from), new(a.Cx, cy), new(b.Cx, cy), new(b.Cx, to)];
            }
            else
            {
                var from = a.Cx < b.Cx ? a.Right : a.X;
                var to = a.Cx < b.Cx ? b.X : b.Right;
                if (a.X < b.X && a.Right > b.Right) from = a.X;
                if (b.X < a.X && b.Right > a.Right) to = b.Right;
                cx = (from + to) / 2;
                cy = (a.Cy + b.Cy) / 2;
                layout.Edges[t.Id] = [new(from, a.Cy), new(cx, a.Cy), new(cx, b.Cy), new(to, b.Cy)];
            }
            if (w > 0) layout.Labels[t.Id] = new(cx - w / 2, cy - h / 2, w, h);
        }
    }
}
