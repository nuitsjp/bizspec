using System.Text;

namespace BizSpec.Uml;

/// <summary>
/// Deterministic UML 2.5.1 activity layout and SVG renderer.
/// The renderer consumes only the UML activity model; it has no dependency on BizSpec.Core.
/// </summary>
public sealed class UmlActivityRenderer
{
    private sealed class NodeLayout
    {
        public required UmlActivityNode Node { get; init; }
        public string Label { get; init; } = "";
        public List<string> Lines { get; init; } = [];
        public int Col { get; set; }
        public int Row { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    private sealed record EdgeInfo(UmlActivityEdge Edge, string From, string To);

    private sealed record EdgeRoute(
        EdgeInfo Info,
        bool IsLoop,
        List<(double X, double Y)> Points,
        double LabelX,
        double LabelY,
        int TrackIndex);

    private sealed class LayoutPlan
    {
        public required UmlLayout Layout { get; init; }
        public required IReadOnlyList<NodeLayout> Nodes { get; init; }
        public required IReadOnlyList<EdgeRoute> ForwardEdges { get; init; }
        public required IReadOnlyList<EdgeRoute> BackwardEdges { get; init; }
        public required double TotalW { get; set; }
        public required double TotalH { get; set; }
        public required bool IsEmpty { get; init; }
    }

    /// <summary>Calculates absolute shape, label, and edge-route geometry.</summary>
    public UmlLayout Layout(UmlActivity diagram)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        return BuildPlan(diagram).Layout;
    }

    /// <summary>
    /// Renders an activity as SVG. IDs in <paramref name="highlightEdges"/> receive the
    /// highlight style. When <paramref name="coveredEdges"/> is supplied, all other edges
    /// are marked uncovered for the existing coverage UI.
    /// </summary>
    public string Render(
        UmlActivity diagram,
        IReadOnlySet<string>? highlightEdges = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        IReadOnlySet<string>? coveredEdges = null)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        return RenderSvg(diagram, BuildPlan(diagram), highlightEdges, markerSuffix, useSharedMarkers, coveredEdges);
    }

    /// <summary>Renders using previously calculated geometry, preserving UMLDI coordinates.</summary>
    public string Render(
        UmlActivity diagram,
        UmlLayout layout,
        IReadOnlySet<string>? highlightEdges = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        IReadOnlySet<string>? coveredEdges = null)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        ArgumentNullException.ThrowIfNull(layout);
        var plan = BuildPlan(diagram);
        ApplyLayout(plan, layout);
        return RenderSvg(diagram, plan, highlightEdges, markerSuffix, useSharedMarkers, coveredEdges);
    }

    private static void ApplyLayout(LayoutPlan plan, UmlLayout supplied)
    {
        foreach (var node in plan.Nodes)
        {
            if (!supplied.Shapes.TryGetValue(node.Node.Id, out var bounds)) continue;
            node.Cx = bounds.Cx;
            node.Cy = bounds.Cy;
            node.W = bounds.Width;
            node.H = bounds.Height;
        }
        AddPinGeometry(plan.Layout, plan.Nodes);
        var generatedShapes = plan.Layout.Shapes.ToArray();
        var generatedLabels = plan.Layout.Labels.ToArray();
        static void ApplyRoutes(IReadOnlyDictionary<string, IReadOnlyList<UmlPoint>> edges,
            IReadOnlyDictionary<string, UmlBounds> labels,
            IReadOnlyList<EdgeRoute> routes)
        {
            if (routes is not List<EdgeRoute> mutableRoutes) return;
            for (var i = 0; i < mutableRoutes.Count; i++)
            {
                var route = mutableRoutes[i];
                var replacement = route;
                if (edges.TryGetValue(route.Info.Edge.Id, out var points))
                    replacement = replacement with { Points = points.Select(point => (point.X, point.Y)).ToList() };
                if (labels.TryGetValue(route.Info.Edge.Id, out var label))
                    replacement = replacement with { LabelX = label.Cx, LabelY = label.Cy };
                mutableRoutes[i] = replacement;
            }
        }
        ApplyRoutes(supplied.Edges, supplied.Labels, plan.ForwardEdges);
        ApplyRoutes(supplied.Edges, supplied.Labels, plan.BackwardEdges);
        plan.Layout.Shapes.Clear();
        foreach (var pair in supplied.Shapes) plan.Layout.Shapes[pair.Key] = pair.Value;
        foreach (var pair in generatedShapes)
            plan.Layout.Shapes.TryAdd(pair.Key, pair.Value);
        plan.Layout.Edges.Clear();
        foreach (var pair in supplied.Edges) plan.Layout.Edges[pair.Key] = pair.Value;
        plan.Layout.Labels.Clear();
        foreach (var pair in supplied.Labels) plan.Layout.Labels[pair.Key] = pair.Value;
        foreach (var pair in generatedLabels)
            plan.Layout.Labels.TryAdd(pair.Key, pair.Value);
        if (supplied.Shapes.Count > 0 || supplied.Edges.Count > 0 || supplied.Labels.Count > 0)
        {
            var right = supplied.Shapes.Values.Select(x => x.Right).Concat(supplied.Labels.Values.Select(x => x.Right)).DefaultIfEmpty(0).Max();
            var bottom = supplied.Shapes.Values.Select(x => x.Bottom).Concat(supplied.Labels.Values.Select(x => x.Bottom)).DefaultIfEmpty(0).Max();
            foreach (var points in supplied.Edges.Values)
            {
                right = Math.Max(right, points.Count == 0 ? 0 : points.Max(x => x.X));
                bottom = Math.Max(bottom, points.Count == 0 ? 0 : points.Max(x => x.Y));
            }
            plan.TotalW = Math.Max(360, right + 48);
            plan.TotalH = Math.Max(120, bottom + 26);
        }
    }

    private string RenderSvg(
        UmlActivity diagram,
        LayoutPlan plan,
        IReadOnlySet<string>? highlightEdges,
        string? markerSuffix,
        bool useSharedMarkers,
        IReadOnlySet<string>? coveredEdges)
    {
        if (plan.IsEmpty)
        {
            var emptyAriaLabel = SvgHelper.Esc(diagram.Name + " のアクティビティ図");
            return $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{emptyAriaLabel}\"><text class=\"fs\" x=\"180\" y=\"64\" text-anchor=\"middle\">処理節点が定義されていません</text></svg>";
        }

        var allEdgeIds = plan.ForwardEdges.Concat(plan.BackwardEdges)
            .Select(x => x.Info.Edge.Id)
            .ToHashSet(StringComparer.Ordinal);
        var covered = coveredEdges ?? allEdgeIds;
        var suffix = string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SvgHelper.SanitizeId(markerSuffix);
        var markerId = useSharedMarkers ? SvgHelper.SharedOpenMarker : $"msv-{SvgHelper.SanitizeId(diagram.Id)}{suffix}";
        var markerHiId = useSharedMarkers ? SvgHelper.SharedOpenMarkerHi : markerId + "-hi";
        var markerUncId = useSharedMarkers ? SvgHelper.SharedOpenMarkerUnc : markerId + "-unc";

        var sb = new StringBuilder(2048);
        var ariaLabel = SvgHelper.Esc(diagram.Name + " のアクティビティ図");
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(plan.TotalW)} {SvgHelper.F(plan.TotalH)}\" role=\"img\" aria-label=\"{ariaLabel}\">");
        if (!useSharedMarkers)
        {
            sb.Append("<defs>");
            SvgHelper.AppendOpenArrowMarker(sb, markerId, "fmo");
            SvgHelper.AppendOpenArrowMarker(sb, markerHiId, "fmhi");
            SvgHelper.AppendOpenArrowMarker(sb, markerUncId, "fmunc");
            sb.Append("</defs>");
            sb.Append("<style>.activity-partition{fill:#f8fafc;fill-opacity:.28;stroke:#64748b;stroke-width:1;stroke-dasharray:6 4}.activity-region{fill:none;stroke:#b45309;stroke-width:1;stroke-dasharray:3 3}.activity-interrupt{fill:none;stroke:#b45309;stroke-width:2;stroke-linejoin:round}.fl-object{stroke-width:1}.activity-pin{fill:#fff;stroke:#1e293b;stroke-width:1}.activity-pin-label{fill:#334155;font-size:10px}</style>");
        }

        // Partitions and interruptible regions sit behind flows and nodes.
        foreach (var region in diagram.InterruptibleRegions.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            if (!plan.Layout.Shapes.TryGetValue(region.Id, out var bounds)) continue;
            sb.Append($"<rect class=\"activity-region\" data-element-id=\"{SvgHelper.Esc(region.Id)}\" x=\"{SvgHelper.F(bounds.X)}\" y=\"{SvgHelper.F(bounds.Y)}\" width=\"{SvgHelper.F(bounds.Width)}\" height=\"{SvgHelper.F(bounds.Height)}\" rx=\"6\"/>");
            if (!string.IsNullOrWhiteSpace(region.Name))
                sb.Append($"<text class=\"fs\" data-element-id=\"{SvgHelper.Esc(region.Id)}-label\" x=\"{SvgHelper.F(bounds.X + 6)}\" y=\"{SvgHelper.F(bounds.Y + 14)}\">{SvgHelper.Esc(region.Name)}</text>");
        }
        foreach (var partition in diagram.Partitions.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            if (!plan.Layout.Shapes.TryGetValue(partition.Id, out var bounds)) continue;
            sb.Append($"<rect class=\"activity-partition\" data-element-id=\"{SvgHelper.Esc(partition.Id)}\" x=\"{SvgHelper.F(bounds.X)}\" y=\"{SvgHelper.F(bounds.Y)}\" width=\"{SvgHelper.F(bounds.Width)}\" height=\"{SvgHelper.F(bounds.Height)}\" rx=\"8\"/>");
            if (!string.IsNullOrWhiteSpace(partition.Name))
            {
                sb.Append($"<text class=\"fs\" data-element-id=\"{SvgHelper.Esc(partition.Id)}-label\" x=\"{SvgHelper.F(bounds.X + 8)}\" y=\"{SvgHelper.F(bounds.Y + 15)}\">{SvgHelper.Esc(partition.Name)}</text>");
            }
        }

        void RenderEdgeGroup(IReadOnlyList<EdgeRoute> routes, string baseClass)
        {
            IEnumerable<EdgeRoute> ordered = highlightEdges is null
                ? routes
                : routes.OrderBy(x => highlightEdges.Contains(x.Info.Edge.Id) ? 1 : 0)
                    .ThenBy(x => x.TrackIndex);
            foreach (var route in ordered)
            {
                var id = route.Info.Edge.Id;
                var isCovered = covered.Contains(id);
                var css = baseClass;
                if (route.Info.Edge is UmlObjectFlow) css += " fl-object";
                if (!isCovered) css += " fl-uncovered";
                var marker = isCovered ? markerId : markerUncId;
                if (highlightEdges is not null)
                {
                    if (highlightEdges.Contains(id))
                    {
                        css += " is-highlighted";
                        marker = markerHiId;
                    }
                    else
                    {
                        css += " is-dimmed";
                    }
                }

                var coverage = isCovered ? "covered" : "uncovered";
                sb.Append($"<path class=\"{css}\" data-tid=\"{SvgHelper.Esc(id)}\" data-element-id=\"{SvgHelper.Esc(id)}\" d=\"{SvgHelper.BuildPolylineData(route.Points)}\" marker-end=\"url(#{marker})\" data-coverage=\"{coverage}\"/>");
                var label = EdgeLabel(route.Info.Edge);
                if (label is not null)
                {
                    var labelClass = highlightEdges is null
                        ? "ft"
                        : highlightEdges.Contains(id) ? "ft ft-hi" : "ft is-dimmed";
                    sb.Append(SvgHelper.LabelPill(route.LabelX, route.LabelY, label, labelClass, coverage));
                }
            }
        }

        RenderEdgeGroup(plan.ForwardEdges, "fl");
        RenderEdgeGroup(plan.BackwardEdges, "fl fl-loop");
        RenderInterruptMarkers();

        foreach (var node in plan.Nodes.OrderBy(x => x.Node.Id, StringComparer.Ordinal))
        {
            RenderNode(sb, node);
        }

        sb.Append("</svg>");
        return sb.ToString();

        void RenderNode(StringBuilder output, NodeLayout node)
        {
            var id = SvgHelper.Esc(node.Node.Id);
            switch (node.Node)
            {
                case UmlInitialNode:
                    output.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(node.Cx)}\" cy=\"{SvgHelper.F(node.Cy)}\" r=\"9\" data-element-id=\"{id}\"/>");
                    break;
                case UmlActivityFinalNode:
                    output.Append($"<circle class=\"fb\" cx=\"{SvgHelper.F(node.Cx)}\" cy=\"{SvgHelper.F(node.Cy)}\" r=\"10.5\" data-element-id=\"{id}\"/><circle class=\"fk\" cx=\"{SvgHelper.F(node.Cx)}\" cy=\"{SvgHelper.F(node.Cy)}\" r=\"6\"/>");
                    AppendNodeLabel(output, node, 26);
                    break;
                case UmlFlowFinalNode:
                    output.Append($"<circle class=\"fb\" cx=\"{SvgHelper.F(node.Cx)}\" cy=\"{SvgHelper.F(node.Cy)}\" r=\"10.5\" data-element-id=\"{id}\"/><path class=\"fk\" d=\"M{SvgHelper.F(node.Cx - 5)} {SvgHelper.F(node.Cy - 5)}L{SvgHelper.F(node.Cx + 5)} {SvgHelper.F(node.Cy + 5)}M{SvgHelper.F(node.Cx + 5)} {SvgHelper.F(node.Cy - 5)}L{SvgHelper.F(node.Cx - 5)} {SvgHelper.F(node.Cy + 5)}\"/>");
                    AppendNodeLabel(output, node, 26);
                    break;
                case UmlDecisionNode:
                case UmlMergeNode:
                    output.Append($"<polygon class=\"fb\" points=\"{SvgHelper.F(node.Cx)},{SvgHelper.F(node.Cy - 16)} {SvgHelper.F(node.Cx + 16)},{SvgHelper.F(node.Cy)} {SvgHelper.F(node.Cx)},{SvgHelper.F(node.Cy + 16)} {SvgHelper.F(node.Cx - 16)},{SvgHelper.F(node.Cy)}\" data-element-id=\"{id}\"/>");
                    break;
                case UmlForkNode fork:
                case UmlJoinNode join:
                    output.Append($"<rect class=\"fb\" x=\"{SvgHelper.F(node.Cx - node.W / 2)}\" y=\"{SvgHelper.F(node.Cy - node.H / 2)}\" width=\"{SvgHelper.F(node.W)}\" height=\"{SvgHelper.F(node.H)}\" rx=\"2\" data-element-id=\"{id}\"/>");
                    break;
                case UmlCentralBufferNode:
                case UmlDataStoreNode:
                    output.Append($"<rect class=\"fbo\" x=\"{SvgHelper.F(node.Cx - node.W / 2)}\" y=\"{SvgHelper.F(node.Cy - node.H / 2)}\" width=\"{SvgHelper.F(node.W)}\" height=\"{SvgHelper.F(node.H)}\" rx=\"4\" data-element-id=\"{id}\"/>");
                    SvgHelper.AppendCenteredTextLines(output, node.Cx, node.Cy - (node.Lines.Count - 1) * 7 + 4, 14, node.Lines, "fn");
                    break;
                case UmlActionNode action:
                    output.Append($"<rect class=\"fb\" x=\"{SvgHelper.F(node.Cx - node.W / 2)}\" y=\"{SvgHelper.F(node.Cy - node.H / 2)}\" width=\"{SvgHelper.F(node.W)}\" height=\"{SvgHelper.F(node.H)}\" rx=\"16\" data-element-id=\"{id}\"/>");
                    var startY = node.Cy - (node.Lines.Count - 1) * 8 + 4.5;
                    SvgHelper.AppendCenteredTextLines(output, node.Cx, startY, 16, node.Lines, "fn");
                    AppendPins(output, action, node, plan.Layout);
                    break;
                default:
                    output.Append($"<rect class=\"fb\" x=\"{SvgHelper.F(node.Cx - node.W / 2)}\" y=\"{SvgHelper.F(node.Cy - node.H / 2)}\" width=\"{SvgHelper.F(node.W)}\" height=\"{SvgHelper.F(node.H)}\" rx=\"8\" data-element-id=\"{id}\"/>");
                    SvgHelper.AppendCenteredTextLines(output, node.Cx, node.Cy + 4, 16, node.Lines, "fn");
                    break;
            }
        }

        static void AppendNodeLabel(StringBuilder output, NodeLayout node, double yOffset)
        {
            if (string.IsNullOrWhiteSpace(node.Label)) return;
            output.Append($"<text class=\"fn\" data-element-id=\"{SvgHelper.Esc(node.Node.Id)}\" x=\"{SvgHelper.F(node.Cx)}\" y=\"{SvgHelper.F(node.Cy + yOffset)}\" text-anchor=\"middle\">{SvgHelper.Esc(node.Label)}</text>");
        }

        void RenderInterruptMarkers()
        {
            var routes = plan.ForwardEdges.Concat(plan.BackwardEdges).ToArray();
            foreach (var region in diagram.InterruptibleRegions.OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                if (!plan.Layout.Shapes.TryGetValue(region.Id, out var bounds)) continue;
                foreach (var edgeId in region.InterruptingEdgeIds.OrderBy(x => x, StringComparer.Ordinal))
                {
                    var route = routes.FirstOrDefault(x => x.Info.Edge.Id == edgeId);
                    if (route is null || !TryRegionExit(route.Points, bounds, out var exit, out var horizontal)) continue;
                    var path = horizontal
                        ? $"M{SvgHelper.F(exit.X - 5)} {SvgHelper.F(exit.Y - 8)}L{SvgHelper.F(exit.X + 2)} {SvgHelper.F(exit.Y - 2)}L{SvgHelper.F(exit.X - 3)} {SvgHelper.F(exit.Y + 2)}L{SvgHelper.F(exit.X + 5)} {SvgHelper.F(exit.Y + 8)}"
                        : $"M{SvgHelper.F(exit.X - 8)} {SvgHelper.F(exit.Y - 5)}L{SvgHelper.F(exit.X - 2)} {SvgHelper.F(exit.Y + 2)}L{SvgHelper.F(exit.X + 2)} {SvgHelper.F(exit.Y - 3)}L{SvgHelper.F(exit.X + 8)} {SvgHelper.F(exit.Y + 5)}";
                    sb.Append($"<path class=\"activity-interrupt\" data-element-id=\"{SvgHelper.Esc(edgeId)}:interrupt\" d=\"{path}\" style=\"fill:none;stroke:#b45309;stroke-width:2;stroke-linejoin:round\"/>");
                }
            }
        }

        static void AppendPins(StringBuilder output, UmlActionNode action, NodeLayout node, UmlLayout layout)
        {
            var inputCount = action.Inputs.Count;
            var outputCount = action.Outputs.Count;
            var count = Math.Max(inputCount, outputCount);
            if (count == 0) return;
            var step = node.H / (count + 1);
            for (var i = 0; i < inputCount; i++)
            {
                AppendPin(output, action.Inputs[i], node, layout, input: true, i, step);
            }
            for (var i = 0; i < outputCount; i++)
            {
                AppendPin(output, action.Outputs[i], node, layout, input: false, i, step);
            }

            static void AppendPin(StringBuilder output, object pin, NodeLayout node, UmlLayout layout, bool input, int index, double step)
            {
                var pinId = pin switch
                {
                    UmlInputPin value => value.Id,
                    UmlOutputPin value => value.Id,
                    _ => ""
                };
                if (string.IsNullOrWhiteSpace(pinId)) return;
                var fallback = new UmlBounds(
                    (input ? node.Cx - node.W / 2 : node.Cx + node.W / 2) - 4,
                    node.Cy - node.H / 2 + step * (index + 1) - 4,
                    8,
                    8);
                var bounds = layout.Shapes.GetValueOrDefault(pinId, fallback);
                output.Append($"<rect class=\"activity-pin\" data-element-id=\"{SvgHelper.Esc(pinId)}\" x=\"{SvgHelper.F(bounds.X)}\" y=\"{SvgHelper.F(bounds.Y)}\" width=\"{SvgHelper.F(bounds.Width)}\" height=\"{SvgHelper.F(bounds.Height)}\"/>");
                var label = pin switch
                {
                    UmlInputPin value => PinLabel(value.Name, value.Type, value.Multiplicity, value.Id),
                    UmlOutputPin value => PinLabel(value.Name, value.Type, value.Multiplicity, value.Id),
                    _ => pinId
                };
                var labelX = input ? bounds.X - 4 : bounds.Right + 4;
                var anchor = input ? "end" : "start";
                output.Append($"<text class=\"activity-pin-label\" data-element-id=\"{SvgHelper.Esc(pinId)}\" x=\"{SvgHelper.F(labelX)}\" y=\"{SvgHelper.F(bounds.Cy + 3)}\" text-anchor=\"{anchor}\">{SvgHelper.Esc(label)}</text>");
            }
        }
    }

    private static string? EdgeLabel(UmlActivityEdge edge)
    {
        if (!string.IsNullOrWhiteSpace(edge.Guard)) return $"[{edge.Guard}]";
        if (!string.IsNullOrWhiteSpace(edge.Name)) return edge.Name;
        return null;
    }

    private static void AddPinGeometry(UmlLayout layout, IEnumerable<NodeLayout> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Node is not UmlActionNode action) continue;
            var count = Math.Max(action.Inputs.Count, action.Outputs.Count);
            if (count == 0) continue;
            for (var i = 0; i < action.Inputs.Count; i++)
                Add(action.Inputs[i].Id, PinBounds(node, i, count, input: true), PinLabel(action.Inputs[i].Name, action.Inputs[i].Type, action.Inputs[i].Multiplicity, action.Inputs[i].Id), input: true);
            for (var i = 0; i < action.Outputs.Count; i++)
                Add(action.Outputs[i].Id, PinBounds(node, i, count, input: false), PinLabel(action.Outputs[i].Name, action.Outputs[i].Type, action.Outputs[i].Multiplicity, action.Outputs[i].Id), input: false);

            void Add(string id, UmlBounds pin, string label, bool input)
            {
                if (string.IsNullOrWhiteSpace(id) || layout.Shapes.ContainsKey(id)) return;
                layout.Shapes[id] = pin;
                var width = SvgHelper.EstimateTextWidth(label, 10) + 4;
                var x = input ? pin.X - 4 - width : pin.Right + 4;
                layout.Labels.TryAdd(id, new UmlBounds(x, pin.Cy - 7, width, 14));
            }
        }
    }

    private static UmlBounds PinBounds(NodeLayout node, int index, int count, bool input)
    {
        var step = node.H / (count + 1);
        var x = input ? node.Cx - node.W / 2 : node.Cx + node.W / 2;
        var y = node.Cy - node.H / 2 + step * (index + 1);
        return new UmlBounds(x - 4, y - 4, 8, 8);
    }

    private static string PinLabel(string name, string? type, string? multiplicity, string id)
    {
        var label = string.IsNullOrWhiteSpace(name)
            ? string.IsNullOrWhiteSpace(type) ? id : $": {type}"
            : string.IsNullOrWhiteSpace(type) ? name : $"{name} : {type}";
        return string.IsNullOrWhiteSpace(multiplicity) ? label : $"{label} [{multiplicity}]";
    }

    private static bool TryRegionExit(
        IReadOnlyList<(double X, double Y)> points,
        UmlBounds bounds,
        out (double X, double Y) exit,
        out bool horizontal)
    {
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var start = points[i];
            var end = points[i + 1];
            if (!Within(start, bounds) || Inside(end, bounds)) continue;
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var candidates = new List<double>(4);
            if (Math.Abs(dx) > double.Epsilon)
            {
                candidates.Add((bounds.X - start.X) / dx);
                candidates.Add((bounds.Right - start.X) / dx);
            }
            if (Math.Abs(dy) > double.Epsilon)
            {
                candidates.Add((bounds.Y - start.Y) / dy);
                candidates.Add((bounds.Bottom - start.Y) / dy);
            }
            foreach (var t in candidates.Where(t => t >= 0 && t <= 1).OrderBy(t => t))
            {
                var point = (X: start.X + dx * t, Y: start.Y + dy * t);
                if (point.X < bounds.X - 0.1 || point.X > bounds.Right + 0.1
                    || point.Y < bounds.Y - 0.1 || point.Y > bounds.Bottom + 0.1) continue;
                exit = point;
                horizontal = Math.Abs(dx) >= Math.Abs(dy);
                return true;
            }
        }
        exit = default;
        horizontal = false;
        return false;

        static bool Inside((double X, double Y) point, UmlBounds bounds) =>
            point.X > bounds.X + 0.1 && point.X < bounds.Right - 0.1
            && point.Y > bounds.Y + 0.1 && point.Y < bounds.Bottom - 0.1;

        static bool Within((double X, double Y) point, UmlBounds bounds) =>
            point.X >= bounds.X - 0.1 && point.X <= bounds.Right + 0.1
            && point.Y >= bounds.Y - 0.1 && point.Y <= bounds.Bottom + 0.1;
    }

    private static LayoutPlan BuildPlan(UmlActivity diagram)
    {
        var layout = new UmlLayout();
        var nodes = new Dictionary<string, NodeLayout>(StringComparer.Ordinal);
        foreach (var node in diagram.Nodes.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            if (nodes.ContainsKey(node.Id)) continue;
            var (label, lines, width, height) = NodeMetrics(node);
            nodes[node.Id] = new NodeLayout
            {
                Node = node,
                Label = label,
                Lines = lines,
                W = width,
                H = height,
            };
        }

        var pinOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguousPins = new HashSet<string>(StringComparer.Ordinal);
        void RegisterPin(string id, string owner)
        {
            if (string.IsNullOrWhiteSpace(id) || nodes.ContainsKey(id) || ambiguousPins.Contains(id)) return;
            if (!pinOwners.TryAdd(id, owner))
            {
                pinOwners.Remove(id);
                ambiguousPins.Add(id);
            }
        }
        foreach (var node in nodes.Values)
        {
            if (node.Node is not UmlActionNode action) continue;
            foreach (var pin in action.Inputs) RegisterPin(pin.Id, node.Node.Id);
            foreach (var pin in action.Outputs) RegisterPin(pin.Id, node.Node.Id);
        }

        string? ResolveEndpoint(string endpoint) =>
            nodes.ContainsKey(endpoint) ? endpoint : pinOwners.TryGetValue(endpoint, out var owner) ? owner : null;

        var validEdges = new List<EdgeInfo>();
        foreach (var edge in diagram.Edges.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var from = ResolveEndpoint(edge.SourcePinId ?? edge.Source);
            var to = ResolveEndpoint(edge.TargetPinId ?? edge.Target);
            if (from is not null && to is not null)
            {
                validEdges.Add(new EdgeInfo(edge, from, to));
            }
        }

        if (nodes.Count == 0)
        {
            return new LayoutPlan
            {
                Layout = layout,
                Nodes = [],
                ForwardEdges = [],
                BackwardEdges = [],
                TotalW = 360,
                TotalH = 120,
                IsEmpty = true,
            };
        }

        var dag = DirectedFlowLayout.ComputeColumns(
            nodes.Keys.ToArray(),
            id => nodes[id].Node.Kind == UmlActivityNodeKind.Initial,
            id => nodes[id].Node.Kind is UmlActivityNodeKind.ActivityFinal or UmlActivityNodeKind.FlowFinal,
            validEdges,
            x => x.From,
            x => x.To,
            x => x.Edge.Id);
        foreach (var (id, col) in dag.Columns) nodes[id].Col = col;

        var assignedRows = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var current in dag.TopologicalOrder)
        {
            if (!assignedRows.TryGetValue(current, out var row))
            {
                row = 0;
                assignedRows[current] = row;
            }
            if (!dag.DagAdjacency.TryGetValue(current, out var outgoing)) continue;
            var branch = nodes[current].Node.Kind is UmlActivityNodeKind.Decision or UmlActivityNodeKind.Fork;
            var ordered = outgoing
                .OrderBy(x => x.To == current ? 1 : 0)
                .ThenBy(x => x.To, StringComparer.Ordinal)
                .ThenBy(x => x.Edge.Id, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var proposed = branch ? row + i : row;
                var target = ordered[i].To;
                if (!assignedRows.TryGetValue(target, out var existing) || proposed > existing) assignedRows[target] = proposed;
            }
        }
        foreach (var id in nodes.Keys)
        {
            if (!assignedRows.ContainsKey(id)) assignedRows[id] = 0;
            nodes[id].Row = assignedRows[id];
        }

        var nodesByCol = new Dictionary<int, List<NodeLayout>>();
        var maxCol = 0;
        var maxRow = 0;
        var maxNodeHeight = 0.0;
        foreach (var node in nodes.Values)
        {
            maxCol = Math.Max(maxCol, node.Col);
            maxNodeHeight = Math.Max(maxNodeHeight, node.H);
            if (!nodesByCol.TryGetValue(node.Col, out var inColumn)) nodesByCol[node.Col] = inColumn = [];
            inColumn.Add(node);
        }
        foreach (var inColumn in nodesByCol.Values)
        {
            inColumn.Sort((a, b) =>
            {
                var rowCompare = a.Row.CompareTo(b.Row);
                return rowCompare != 0 ? rowCompare : StringComparer.Ordinal.Compare(a.Node.Id, b.Node.Id);
            });
            var occupied = new HashSet<int>();
            foreach (var node in inColumn)
            {
                var row = node.Row;
                while (!occupied.Add(row)) row++;
                node.Row = row;
                maxRow = Math.Max(maxRow, row);
            }
        }

        var forward = validEdges.Where(x => nodes[x.To].Col > nodes[x.From].Col).ToList();
        var backward = validEdges.Where(x => nodes[x.To].Col <= nodes[x.From].Col).ToList();
        var columnWidths = new double[maxCol + 1];
        for (var c = 0; c <= maxCol; c++)
        {
            if (!nodesByCol.TryGetValue(c, out var inColumn) || inColumn.Count == 0)
            {
                columnWidths[c] = 40;
                continue;
            }
            columnWidths[c] = inColumn.Max(x => Math.Max(x.W, x.Node.Kind is UmlActivityNodeKind.ActivityFinal or UmlActivityNodeKind.FlowFinal
                ? SvgHelper.EstimateTextWidth(x.Label, 11.5) + 12
                : 0));
        }

        const double leftPadding = 42;
        const double minimumColumnGap = 76;
        const double frameTop = 8;
        const double topPadding = 24;
        const double loopTrackSpacing = 32;
        var topTracksHeight = backward.Count > 0 ? backward.Count * loopTrackSpacing + 22 : 0;
        var columnGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++) columnGaps[c] = minimumColumnGap;
        foreach (var edge in forward)
        {
            if (string.IsNullOrWhiteSpace(edge.Edge.Guard)) continue;
            if (nodes[edge.To].Col != nodes[edge.From].Col + 1) continue;
            var labelWidth = SvgHelper.EstimateTextWidth($"[{edge.Edge.Guard}]", 11.5) + 34;
            columnGaps[nodes[edge.From].Col] = Math.Max(columnGaps[nodes[edge.From].Col], labelWidth);
        }
        var (columnCenters, currentX) = DirectedFlowLayout.ComputeColumnCenters(leftPadding, columnWidths, columnGaps);
        var rowStep = Math.Max(112, maxNodeHeight + 54);
        var totalW = Math.Max(currentX + 48, 360);
        var totalH = frameTop + topTracksHeight + topPadding + (maxRow + 1) * rowStep + 26;
        foreach (var node in nodes.Values)
        {
            node.Cx = columnCenters[node.Col];
            node.Cy = frameTop + topTracksHeight + topPadding + node.Row * rowStep + maxNodeHeight / 2 + 12;
            layout.Shapes[node.Node.Id] = new UmlBounds(node.Cx - node.W / 2, node.Cy - node.H / 2, node.W, node.H);
            if (!string.IsNullOrWhiteSpace(node.Label)
                && node.Node.Kind is UmlActivityNodeKind.Action or UmlActivityNodeKind.CentralBuffer or UmlActivityNodeKind.DataStore)
            {
                var labelWidth = node.Lines.Count == 0 ? 0 : node.Lines.Max(line => SvgHelper.EstimateTextWidth(line, 11.5)) + 4;
                var labelHeight = Math.Max(14, node.Lines.Count * 15);
                layout.Labels[node.Node.Id] = new UmlBounds(node.Cx - labelWidth / 2, node.Cy - labelHeight / 2, labelWidth, labelHeight);
            }
        }
        AddPinGeometry(layout, nodes.Values);

        var forwardRoutes = RouteForward(forward, nodes);
        var backwardRoutes = RouteBackward(backward, nodes, frameTop, loopTrackSpacing);
        var allRoutes = forwardRoutes.Concat(backwardRoutes).ToList();
        PlaceLabels(allRoutes, nodes, totalW, totalH, layout);
        for (var i = 0; i < forwardRoutes.Count; i++) forwardRoutes[i] = allRoutes[i];
        for (var i = 0; i < backwardRoutes.Count; i++) backwardRoutes[i] = allRoutes[forwardRoutes.Count + i];
        foreach (var route in forwardRoutes.Concat(backwardRoutes)) layout.Edges[route.Info.Edge.Id] = route.Points.Select(x => new UmlPoint(x.X, x.Y)).ToArray();

        foreach (var partition in diagram.Partitions.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var members = partition.NodeIds
                .Concat(nodes.Values.Where(node => node.Node.PartitionId == partition.Id).Select(node => node.Node.Id))
                .Distinct(StringComparer.Ordinal)
                .Where(nodes.ContainsKey)
                .Select(id => nodes[id])
                .ToList();
            if (members.Count == 0) continue;
            var left = members.Min(x => x.Cx - x.W / 2) - 20;
            var top = members.Min(x => x.Cy - x.H / 2) - 25;
            var right = members.Max(x => x.Cx + x.W / 2) + 20;
            var bottom = members.Max(x => x.Cy + x.H / 2) + 20;
            layout.Shapes[partition.Id] = new UmlBounds(left, top, right - left, bottom - top);
            if (!string.IsNullOrWhiteSpace(partition.Name))
            {
                var labelWidth = SvgHelper.EstimateTextWidth(partition.Name, 10.5) + 4;
                layout.Labels[partition.Id] = new UmlBounds(left + 6, top + 3, labelWidth, 15);
            }
        }
        foreach (var region in diagram.InterruptibleRegions.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var members = region.NodeIds
                .Where(nodes.ContainsKey)
                .Select(id => nodes[id])
                .ToList();
            if (members.Count == 0) continue;
            var left = members.Min(x => x.Cx - x.W / 2) - 14;
            var top = members.Min(x => x.Cy - x.H / 2) - 18;
            var right = members.Max(x => x.Cx + x.W / 2) + 14;
            var bottom = members.Max(x => x.Cy + x.H / 2) + 14;
            layout.Shapes[region.Id] = new UmlBounds(left, top, right - left, bottom - top);
            if (!string.IsNullOrWhiteSpace(region.Name))
            {
                var labelWidth = SvgHelper.EstimateTextWidth(region.Name, 10.5) + 4;
                layout.Labels[region.Id] = new UmlBounds(left + 4, top + 2, labelWidth, 15);
            }
        }

        return new LayoutPlan
        {
            Layout = layout,
            Nodes = nodes.Values.ToArray(),
            ForwardEdges = forwardRoutes,
            BackwardEdges = backwardRoutes,
            TotalW = totalW,
            TotalH = totalH,
            IsEmpty = false,
        };
    }

    private static (string Label, List<string> Lines, double Width, double Height) NodeMetrics(UmlActivityNode node)
    {
        var label = node switch
        {
            UmlCentralBufferNode buffer when !string.IsNullOrWhiteSpace(buffer.Type) =>
                string.IsNullOrWhiteSpace(buffer.Name) ? buffer.Type! : $"{buffer.Name} : {buffer.Type}",
            UmlDataStoreNode store when !string.IsNullOrWhiteSpace(store.Type) =>
                string.IsNullOrWhiteSpace(store.Name) ? store.Type! : $"{store.Name} : {store.Type}",
            _ => node.Name,
        };
        var lines = string.IsNullOrWhiteSpace(label) ? [] : SvgHelper.WrapText(label, 13);
        return node.Kind switch
        {
            UmlActivityNodeKind.Initial => (label, lines, 20, 20),
            UmlActivityNodeKind.ActivityFinal or UmlActivityNodeKind.FlowFinal => (label, lines, 22, 22),
            UmlActivityNodeKind.Decision or UmlActivityNodeKind.Merge => (label, lines, 32, 32),
            UmlActivityNodeKind.Fork or UmlActivityNodeKind.Join => node switch
            {
                UmlForkNode { Orientation: UmlForkJoinOrientation.Vertical } or UmlJoinNode { Orientation: UmlForkJoinOrientation.Vertical } => (label, lines, 10, 40),
                _ => (label, lines, 40, 10),
            },
            UmlActivityNodeKind.CentralBuffer or UmlActivityNodeKind.DataStore =>
                (label, lines, Math.Clamp((lines.Count == 0 ? 80 : lines.Max(x => SvgHelper.EstimateTextWidth(x, 11.5)) + 24), 80, 260), Math.Max(34, lines.Count * 15 + 12)),
            UmlActivityNodeKind.Action => (string.IsNullOrWhiteSpace(label) ? node.Id : label, string.IsNullOrWhiteSpace(label) ? [node.Id] : lines, Math.Clamp((lines.Count == 0 ? 100 : lines.Max(x => SvgHelper.EstimateTextWidth(x, 12.5)) + 30), 160, 340), Math.Max(44, Math.Max(1, lines.Count) * 16 + 24)),
            _ => (string.IsNullOrWhiteSpace(label) ? node.Id : label, string.IsNullOrWhiteSpace(label) ? [node.Id] : lines, 160, 44),
        };
    }

    private static (double X, double Y) PortPoint(NodeLayout node, EdgeInfo edge, bool source)
    {
        var defaultX = node.Cx + (source ? node.W / 2 : -node.W / 2);
        if (node.Node is not UmlActionNode action) return (defaultX, node.Cy);
        var pinId = source ? edge.Edge.SourcePinId ?? edge.Edge.Source : edge.Edge.TargetPinId ?? edge.Edge.Target;
        var pinCount = source ? action.Outputs.Count : action.Inputs.Count;
        var index = -1;
        for (var i = 0; i < pinCount; i++)
        {
            var currentId = source ? action.Outputs[i].Id : action.Inputs[i].Id;
            if (currentId == pinId)
            {
                index = i;
                break;
            }
        }
        if (index < 0) return (defaultX, node.Cy);
        var count = Math.Max(action.Inputs.Count, action.Outputs.Count);
        var bounds = PinBounds(node, index, count, input: !source);
        return (source ? bounds.Right : bounds.X, bounds.Cy);
    }

    private static List<EdgeRoute> RouteForward(IReadOnlyList<EdgeInfo> edges, IReadOnlyDictionary<string, NodeLayout> nodes)
    {
        var pairGroups = new Dictionary<(string From, string To), List<EdgeInfo>>();
        foreach (var edge in edges)
        {
            var key = (edge.From, edge.To);
            if (!pairGroups.TryGetValue(key, out var list)) pairGroups[key] = list = [];
            list.Add(edge);
        }
        var branchGroups = edges
            .Where(edge => nodes[edge.From].Node.Kind is UmlActivityNodeKind.Decision or UmlActivityNodeKind.Fork)
            .GroupBy(edge => edge.From, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(edge => nodes[edge.To].Row).ThenBy(edge => edge.Edge.Id, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
        var fanInGroups = edges
            .Where(edge => nodes[edge.From].Node.Kind is UmlActivityNodeKind.Decision or UmlActivityNodeKind.Fork)
            .GroupBy(edge => edge.To, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(edge => nodes[edge.From].Row)
                    .ThenBy(edge => nodes[edge.From].Col)
                    .ThenBy(edge => edge.Edge.Id, StringComparer.Ordinal)
                    .ToList(),
                StringComparer.Ordinal);
        var rowBypassCount = new Dictionary<int, int>();
        var routes = new List<EdgeRoute>(edges.Count);
        for (var index = 0; index < edges.Count; index++)
        {
            var edge = edges[index];
            var from = nodes[edge.From];
            var to = nodes[edge.To];
            var group = pairGroups[(edge.From, edge.To)];
            var pairIndex = group.IndexOf(edge);
            var pairCount = group.Count;
            var pinAnchored = UsesPin(from, edge, source: true) || UsesPin(to, edge, source: false);
            var yOffset = !pinAnchored && pairCount > 1 ? (pairIndex - (pairCount - 1) / 2.0) * 18 : 0;
            var sourcePort = PortPoint(from, edge, source: true);
            var targetPort = PortPoint(to, edge, source: false);
            List<(double X, double Y)> points;
            double labelX;
            double labelY;
            var branches = branchGroups.GetValueOrDefault(edge.From);
            var branchIndex = branches?.IndexOf(edge) ?? -1;
            var fanIn = fanInGroups.GetValueOrDefault(edge.To);
            var fanInIndex = fanIn?.IndexOf(edge) ?? -1;
            if (fanIn is { Count: > 1 } && fanInIndex >= 0)
            {
                var direction = Math.Sign(to.Cx - from.Cx);
                if (direction == 0) direction = 1;
                var sourceOffset = branches is { Count: > 1 } && branchIndex >= 0
                    ? (branchIndex - (branches.Count - 1) / 2.0)
                        * Math.Min(Math.Max(from.H - 4, 4), 28) / (branches.Count - 1)
                    : 0;
                var startY = from.Cy + sourceOffset;
                var startX = DecisionBoundaryX(from, direction, startY);
                var laneX = startX + direction * (20 + Math.Max(branchIndex, 0) * 18);
                var targetY = targetPort.Y + yOffset;
                var x2 = targetPort.X - direction * 2;
                var convergeX = x2 - direction * 24;
                var laneY = targetY - (fanIn.Count - fanInIndex) * 24;
                points = [(startX, startY), (laneX, startY), (laneX, laneY), (convergeX, laneY), (x2, targetY)];
                labelX = (laneX + convergeX) / 2;
                labelY = laneY - 14;
            }
            else if (Math.Abs(from.Cy - to.Cy) < 1 && pinAnchored && Math.Abs(sourcePort.Y - targetPort.Y) > 0.1)
            {
                var x1 = sourcePort.X;
                var x2 = targetPort.X - 2;
                var midX = (x1 + x2) / 2;
                points = [(x1, sourcePort.Y), (midX, sourcePort.Y), (midX, targetPort.Y), (x2, targetPort.Y)];
                labelX = midX;
                labelY = (sourcePort.Y + targetPort.Y) / 2 - 14;
            }
            else if (Math.Abs(from.Cy - to.Cy) < 1)
            {
                var x1 = sourcePort.X;
                var x2 = targetPort.X - 2;
                var obstacleHeight = 0.0;
                var hasObstacle = false;
                foreach (var obstacle in nodes.Values)
                {
                    if (obstacle.Col > from.Col && obstacle.Col < to.Col && obstacle.Row == from.Row)
                    {
                        hasObstacle = true;
                        obstacleHeight = Math.Max(obstacleHeight, obstacle.H);
                    }
                }
                if (hasObstacle)
                {
                    var bypassIndex = rowBypassCount.GetValueOrDefault(from.Row);
                    rowBypassCount[from.Row] = bypassIndex + 1;
                    var maxHeight = Math.Max(Math.Max(from.H, to.H), obstacleHeight);
                    var bypassY = from.Cy + maxHeight / 2 + 24 + bypassIndex * 20 + Math.Abs(yOffset);
                    var c1x = x1 + 14;
                    var c2x = x2 - 14;
                    points = [(x1, sourcePort.Y), (c1x, sourcePort.Y), (c1x, bypassY), (c2x, bypassY), (c2x, targetPort.Y), (x2, targetPort.Y)];
                    labelX = (c1x + c2x) / 2;
                    labelY = bypassY - 11;
                }
                else
                {
                    var y = sourcePort.Y + yOffset;
                    points = [(x1, y), (x2, y)];
                    labelX = (x1 + x2) / 2;
                    labelY = pairCount > 1 && pairIndex > 0 ? y + 14 : y - 14;
                }
            }
            else if (from.Node.Kind is UmlActivityNodeKind.Decision or UmlActivityNodeKind.Fork)
            {
                var x2 = targetPort.X - 2;
                var y2 = targetPort.Y + yOffset;
                var direction = Math.Sign(to.Cx - from.Cx);
                if (direction == 0) direction = 1;
                var sourceOffset = branches is { Count: > 1 } && branchIndex >= 0
                    ? (branchIndex - (branches.Count - 1) / 2.0)
                        * Math.Min(Math.Max(from.H - 4, 4), 28) / (branches.Count - 1)
                    : 0;
                var startY = from.Cy + sourceOffset;
                var startX = DecisionBoundaryX(from, direction, startY);
                if (branches is { Count: > 1 } && branchIndex >= 0)
                {
                    var laneX = startX + direction * (20 + branchIndex * 18);
                    points = [(startX, startY), (laneX, startY), (laneX, y2), (x2, y2)];
                    labelX = (laneX + x2) / 2;
                    labelY = y2 - 14;
                }
                else
                {
                    points = [(startX, startY), (from.Cx, y2), (x2, y2)];
                    labelX = startX + Math.Min(72, (x2 - startX) / 2);
                    labelY = y2 - 14;
                }
            }
            else if (to.Node.Kind is UmlActivityNodeKind.Merge or UmlActivityNodeKind.Join)
            {
                var x1 = sourcePort.X;
                var enterY = from.Cy < to.Cy ? to.Cy - to.H / 2 - 2 : to.Cy + to.H / 2 + 2;
                var y1 = sourcePort.Y + yOffset;
                points = [(x1, y1), (to.Cx, y1), (to.Cx, enterY)];
                labelX = (x1 + to.Cx) / 2;
                labelY = y1 - 14;
            }
            else
            {
                var x1 = sourcePort.X;
                var x2 = targetPort.X - 2;
                var midX = (x1 + x2) / 2 + pairIndex * 12;
                var y1 = sourcePort.Y + yOffset;
                var y2 = targetPort.Y + yOffset;
                points = [(x1, y1), (midX, y1), (midX, y2), (x2, y2)];
                labelX = midX;
                labelY = (y1 + y2) / 2;
            }
            routes.Add(new EdgeRoute(edge, false, points, labelX, labelY, index));
        }
        return routes;

        static bool UsesPin(NodeLayout node, EdgeInfo edge, bool source)
        {
            if (node.Node is not UmlActionNode action) return false;
            var id = source ? edge.Edge.SourcePinId ?? edge.Edge.Source : edge.Edge.TargetPinId ?? edge.Edge.Target;
            return source ? action.Outputs.Any(pin => pin.Id == id) : action.Inputs.Any(pin => pin.Id == id);
        }

        static double DecisionBoundaryX(NodeLayout node, double direction, double y)
        {
            if (node.Node.Kind != UmlActivityNodeKind.Decision) return node.Cx + direction * node.W / 2;
            var distance = Math.Min(node.H / 2, Math.Abs(y - node.Cy));
            return node.Cx + direction * Math.Max(0, node.W / 2 - distance);
        }
    }

    private static List<EdgeRoute> RouteBackward(IReadOnlyList<EdgeInfo> edges, IReadOnlyDictionary<string, NodeLayout> nodes, double frameTop, double trackSpacing)
    {
        var fromTotals = new Dictionary<string, int>(StringComparer.Ordinal);
        var toTotals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var edge in edges)
        {
            fromTotals[edge.From] = fromTotals.GetValueOrDefault(edge.From) + 1;
            toTotals[edge.To] = toTotals.GetValueOrDefault(edge.To) + 1;
        }
        var fromSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var toSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var selfSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var routes = new List<EdgeRoute>(edges.Count);
        for (var index = 0; index < edges.Count; index++)
        {
            var edge = edges[index];
            var from = nodes[edge.From];
            var to = nodes[edge.To];
            var trackY = frameTop + 18 + index * trackSpacing;
            var fromIndex = fromSeen.GetValueOrDefault(edge.From);
            fromSeen[edge.From] = fromIndex + 1;
            var toIndex = toSeen.GetValueOrDefault(edge.To);
            toSeen[edge.To] = toIndex + 1;
            var exitOffset = fromTotals[edge.From] > 1 ? (fromIndex - (fromTotals[edge.From] - 1) / 2.0) * 18 : 0;
            var entryOffset = toTotals[edge.To] > 1 ? (toIndex - (toTotals[edge.To] - 1) / 2.0) * 22 : 0;
            var sourcePort = PortPoint(from, edge, source: true);
            var targetPort = PortPoint(to, edge, source: false);
            var startX = sourcePort.X + exitOffset;
            var startY = sourcePort.Y;
            var endX = targetPort.X + entryOffset;
            var endY = targetPort.Y - 2;
            List<(double X, double Y)> points;
            if (edge.From == edge.To)
            {
                var selfIndex = selfSeen.GetValueOrDefault(edge.From);
                selfSeen[edge.From] = selfIndex + 1;
                var spread = Math.Min(from.W / 3, 22 + selfIndex * 10);
                var loopLeft = from.Cx - spread;
                var loopRight = from.Cx + spread;
                var startAtCenter = from.Node.Kind is UmlActivityNodeKind.Decision or UmlActivityNodeKind.Merge;
                points = [(loopRight, startAtCenter ? from.Cy : startY), (loopRight, trackY), (loopLeft, trackY), (loopLeft, endY)];
                startX = loopRight;
                endX = loopLeft;
            }
            else
            {
                points = [(startX, startY), (startX, trackY), (endX, trackY), (endX, endY)];
            }
            routes.Add(new EdgeRoute(edge, true, points, (startX + endX) / 2, trackY - 11, index));
        }
        return routes;
    }

    private static void PlaceLabels(List<EdgeRoute> routes, IReadOnlyDictionary<string, NodeLayout> nodes, double totalW, double totalH, UmlLayout layout)
    {
        var obstacles = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (var node in nodes.Values)
        {
            obstacles.Add((node.Cx - node.W / 2, node.Cy - node.H / 2, node.Cx + node.W / 2, node.Cy + node.H / 2));
            if (node.Node.Kind is UmlActivityNodeKind.ActivityFinal or UmlActivityNodeKind.FlowFinal && !string.IsNullOrWhiteSpace(node.Label))
            {
                obstacles.Add(SvgHelper.LabelRect(node.Cx, node.Cy + 26, node.Label));
            }
        }
        static bool Inside((double X1, double Y1, double X2, double Y2) rect, double width, double height) => rect.X1 >= 4 && rect.Y1 >= 4 && rect.X2 <= width - 4 && rect.Y2 <= height - 4;
        var placed = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (var route in routes.Where(x => EdgeLabel(x.Info.Edge) is not null).OrderBy(x => x.Info.Edge.Id, StringComparer.Ordinal).ThenBy(x => x.TrackIndex))
        {
            var label = EdgeLabel(route.Info.Edge)!;
            var candidates = new[]
            {
                (route.LabelX, route.LabelY), (route.LabelX, route.LabelY - 24), (route.LabelX, route.LabelY + 24),
                (route.LabelX, route.LabelY - 48), (route.LabelX, route.LabelY + 48), (route.LabelX - 36, route.LabelY),
                (route.LabelX + 36, route.LabelY), (route.LabelX - 36, route.LabelY - 24), (route.LabelX + 36, route.LabelY - 24),
                (route.LabelX - 36, route.LabelY + 24), (route.LabelX + 36, route.LabelY + 24),
            };
            var chosen = candidates.FirstOrDefault(candidate =>
            {
                var rect = SvgHelper.LabelRect(candidate.Item1, candidate.Item2, label);
                return Inside(rect, totalW, totalH)
                    && obstacles.All(obstacle => !SvgHelper.RectOverlaps(rect, obstacle, 4))
                    && placed.All(previous => !SvgHelper.RectOverlaps(rect, previous, 6));
            }, (route.LabelX, route.LabelY));
            var chosenRect = SvgHelper.LabelRect(chosen.Item1, chosen.Item2, label);
            placed.Add(chosenRect);
            layout.Labels[route.Info.Edge.Id] = new UmlBounds(chosenRect.X1, chosenRect.Y1, chosenRect.X2 - chosenRect.X1, chosenRect.Y2 - chosenRect.Y1);
            var index = routes.IndexOf(route);
            if (index >= 0) routes[index] = route with { LabelX = chosen.Item1, LabelY = chosen.Item2 };
        }
        foreach (var node in nodes.Values)
        {
            if (node.Node.Kind is UmlActivityNodeKind.ActivityFinal or UmlActivityNodeKind.FlowFinal && !string.IsNullOrWhiteSpace(node.Label))
            {
                var rect = SvgHelper.LabelRect(node.Cx, node.Cy + 26, node.Label);
                layout.Labels[node.Node.Id] = new UmlBounds(rect.X1, rect.Y1, rect.X2 - rect.X1, rect.Y2 - rect.Y1);
            }
        }
    }
}
