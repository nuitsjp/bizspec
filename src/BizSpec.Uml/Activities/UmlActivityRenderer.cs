using System.Text;

namespace BizSpec.Uml;

/// <summary>
/// Deterministic UML 2.5.1 activity layout and SVG renderer.
/// The renderer consumes only the UML activity model; it has no dependency on BizSpec.Core.
/// </summary>
public sealed partial class UmlActivityRenderer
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
}
