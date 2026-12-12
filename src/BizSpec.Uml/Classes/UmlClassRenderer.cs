using System.Text;

namespace BizSpec.Uml;

/// <summary>SVG renderer and deterministic layout engine for UML 2.5.1 class diagrams.</summary>
public sealed partial class UmlClassRenderer
{
    private const double FramePad = 14;
    private const double HeaderHeight = 26;
    private const double LegendHeight = 34;
    private const string DefaultPackage = "パッケージ";
    private const string DefaultExternalPackage = "参照先（別パッケージ）";

    private sealed record MemberLine(string Text, bool IsStatic, bool IsAbstract = false);

    private sealed class Node
    {
        public required UmlClass Class { get; init; }
        public required string PackageName { get; init; }
        public required bool IsExternal { get; init; }
        public required int Order { get; init; }
        public List<string> HeaderLines { get; init; } = [];
        public string? StereotypeText { get; init; }
        public List<MemberLine> AttributeLines { get; init; } = [];
        public List<MemberLine> OperationLines { get; init; } = [];
        public int Rank { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double HeaderHeight { get; set; }
        public double AttributeHeight { get; set; }
        public double OperationHeight { get; set; }
        public double Cx => X + Width / 2;
        public double Cy => Y + Height / 2;
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }

    private sealed class Band
    {
        public required string Name { get; init; }
        public required bool IsExternal { get; init; }
        public string? PackageId { get; init; }
        public List<Node> Nodes { get; } = [];
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    private sealed record Edge(Node From, Node To, UmlClassRelationship Relationship, bool IsCrossPackage);

    private sealed class Prepared
    {
        public required UmlClassDiagram Diagram { get; init; }
        public required UmlClassRenderOptions Options { get; init; }
        public required List<Node> Nodes { get; init; }
        public required List<Band> Bands { get; init; }
        public required List<Edge> Edges { get; init; }
        public required Dictionary<string, Node> ById { get; init; }
        public required double TotalWidth { get; set; }
        public required double TotalHeight { get; set; }
        public required double BandLeft { get; set; }
        public required double BandRight { get; set; }
        public required double ViewBoxX { get; set; }
        public required double ViewBoxY { get; set; }
        public required double ViewBoxWidth { get; set; }
        public required double ViewBoxHeight { get; set; }
        public required bool HasManualLayout { get; set; }
    }

    /// <summary>Calculates element rectangles and relation polylines without producing SVG.</summary>
    public UmlLayout Layout(UmlClassDiagram diagram) => Layout(diagram, options: null);

    /// <summary>Calculates layout while optionally reusing a manual or UMLDI view.</summary>
    public UmlLayout Layout(UmlClassDiagram diagram, UmlClassRenderOptions? options)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        var prepared = Prepare(diagram, options ?? new UmlClassRenderOptions());
        var result = new UmlLayout();
        foreach (var node in prepared.Nodes)
            result.Shapes[node.Class.Id] = new UmlBounds(node.X, node.Y, node.Width, node.Height);
        foreach (var band in prepared.Bands)
        {
            if (band.PackageId is not null)
                result.Shapes[band.PackageId] = new UmlBounds(band.X, band.Y, band.Width, band.Height);
        }

        var routed = RouteEdges(prepared, includeLabels: true);
        foreach (var item in routed)
        {
            result.Edges[item.Edge.Relationship.Id] = item.Points
                .Select(p => new UmlPoint(p.X, p.Y))
                .ToArray();
            if (!string.IsNullOrWhiteSpace(item.LabelText))
            {
                var (width, height) = SvgHelper.LabelPillSize(item.LabelText);
                result.Labels[item.Edge.Relationship.Id] = new UmlBounds(
                    item.LabelPosition.X - width / 2,
                    item.LabelPosition.Y - height / 2,
                    width,
                    height);
            }
        }
        foreach (var item in RouteGeneralizationEdges(prepared))
        {
            result.Edges[item.Relationship.Id] = item.Points.Select(p => new UmlPoint(p.X, p.Y)).ToArray();
            if (item.Label is { } label)
            {
                var (width, height) = SvgHelper.LabelPillSize(label.Text);
                result.Labels[item.Relationship.Id] = new UmlBounds(label.Position.X - width / 2, label.Position.Y - height / 2, width, height);
            }
        }
        return result;
    }

    public string Render(UmlClassDiagram diagram, UmlClassRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        var prepared = Prepare(diagram, options ?? new UmlClassRenderOptions());
        var optionsValue = prepared.Options;
        var markerSuffix = string.IsNullOrWhiteSpace(optionsValue.MarkerSuffix)
            ? "cd"
            : $"cd-{SvgHelper.SanitizeId(optionsValue.MarkerSuffix!)}";
        var arrowMarker = optionsValue.UseSharedMarkers ? SvgHelper.SharedCdMarker : $"{markerSuffix}-arr";
        var crossArrowMarker = optionsValue.UseSharedMarkers ? SvgHelper.SharedCdMarkerCross : $"{markerSuffix}-arr-cross";
        var compMarker = optionsValue.UseSharedMarkers ? SvgHelper.SharedCdCompMarker : $"{markerSuffix}-comp";
        var aggMarker = optionsValue.UseSharedMarkers ? SvgHelper.SharedCdAggMarker : $"{markerSuffix}-agg";

        var title = optionsValue.FocusClassId is { } focusId && prepared.ById.TryGetValue(focusId, out var focus)
            ? $"class {focus.Class.Name} クラス図"
            : string.IsNullOrWhiteSpace(optionsValue.PackageFilter)
                ? $"class {diagram.Name}"
                : $"class {optionsValue.PackageFilter} クラス図";
        var viewKey = string.IsNullOrWhiteSpace(optionsValue.PackageFilter)
            ? "all"
            : $"group:{optionsValue.PackageFilter}";
        var handles = optionsValue.IncludeLayoutHandles
            ? $" data-cd-view=\"{Esc(viewKey)}\""
            : "";

        var sb = new StringBuilder();
        sb.Append($"<svg class=\"diagram-svg\"{handles} viewBox=\"{F(prepared.ViewBoxX)} {F(prepared.ViewBoxY)} {F(prepared.ViewBoxWidth)} {F(prepared.ViewBoxHeight)}\" role=\"img\" aria-label=\"{Esc(title)}\">");
        if (!optionsValue.UseSharedMarkers)
        {
            sb.Append("<defs>");
            SvgHelper.AppendClassDiagramArrowMarker(sb, arrowMarker, "cd-mk");
            SvgHelper.AppendClassDiagramArrowMarker(sb, crossArrowMarker, "cd-mk-cross");
            SvgHelper.AppendClassDiagramDiamondMarker(sb, compMarker, "cd-dia-comp");
            SvgHelper.AppendClassDiagramDiamondMarker(sb, aggMarker, "cd-dia-agg");
            sb.Append("</defs>");
        }

        foreach (var band in prepared.Bands)
        {
            var cls = band.IsExternal ? "cd-band cd-band-ext" : "cd-band";
            sb.Append($"<rect class=\"{cls}\" x=\"{F(band.X)}\" y=\"{F(band.Y)}\" width=\"{F(band.Width)}\" height=\"{F(band.Height)}\" rx=\"6\"/>");
            sb.Append($"<text class=\"cd-band-title\" x=\"{F(band.X + 14)}\" y=\"{F(band.Y + 22)}\">{Esc(band.Name)}</text>");
        }

        var labelPills = new List<string>();
        var occupied = prepared.Nodes.Select(n => (n.X, n.Y, n.Right, n.Bottom)).ToList();
        foreach (var node in prepared.Nodes)
            RenderClassBox(sb, node, optionsValue);

        var routed = RouteEdges(prepared, includeLabels: true);
        foreach (var routedEdge in routed)
        {
            var edge = routedEdge.Edge;
            var relationship = edge.Relationship;
            var kind = relationship.Kind;
            var dashed = kind is UmlRelationshipKind.Dependency or UmlRelationshipKind.Realization;
            var css = kind == UmlRelationshipKind.Dependency ? "cd-rel cd-rel-dep" : "cd-rel";
            var points = routedEdge.Points;
            var startMarker = "";
            var endMarker = "";
            if (relationship.SourceEnd is { } source && relationship.TargetEnd is { } target)
            {
                // A diamond sits at the whole, opposite the property with aggregation.
                if (source.Aggregation != UmlAggregationKind.None ||
                    target.Aggregation == UmlAggregationKind.None && source.IsNavigable && !target.IsNavigable)
                {
                    (source, target) = (target, source);
                    points = points.AsEnumerable().Reverse().ToList();
                }
                startMarker = target.Aggregation switch
                {
                    UmlAggregationKind.Composite => $" marker-start=\"url(#{compMarker})\"",
                    UmlAggregationKind.Shared => $" marker-start=\"url(#{aggMarker})\"",
                    _ => ""
                };
                if (!source.IsNavigable && target.IsNavigable) endMarker = $" marker-end=\"url(#{arrowMarker})\"";
            }
            if (kind == UmlRelationshipKind.Dependency)
                endMarker = $" marker-end=\"url(#{(edge.IsCrossPackage ? crossArrowMarker : arrowMarker)})\"";
            var dashAttr = dashed ? " stroke-dasharray=\"5 3\"" : "";
            sb.Append($"<path class=\"{css}\"{dashAttr} d=\"{BuildPath(points)}\"{startMarker}{endMarker}/>");
            if (kind == UmlRelationshipKind.Realization)
                DrawTargetTriangle(sb, edge.To, routedEdge.Points, GuessBestSide(edge.To, edge.From));

            if (routedEdge.LabelText.Length > 0)
            {
                if (routedEdge.RespectLabelPosition)
                {
                    occupied.Add(SvgHelper.LabelRect(routedEdge.LabelPosition.X, routedEdge.LabelPosition.Y, routedEdge.LabelText));
                    labelPills.Add(SvgHelper.LabelPill(routedEdge.LabelPosition.X, routedEdge.LabelPosition.Y, routedEdge.LabelText, routedEdge.LabelCss));
                }
                else
                {
                    var pos = ResolveLabelCollision(
                        routedEdge.LabelPosition.X,
                        routedEdge.LabelPosition.Y,
                        routedEdge.LabelText,
                        prepared.ViewBoxX,
                        prepared.ViewBoxY,
                        prepared.ViewBoxX + prepared.ViewBoxWidth,
                        prepared.ViewBoxY + prepared.ViewBoxHeight,
                        occupied);
                    labelPills.Add(SvgHelper.LabelPill(pos.X, pos.Y, routedEdge.LabelText, routedEdge.LabelCss));
                }
            }
        }

        RenderGeneralizations(sb, prepared, labelPills);
        foreach (var pill in labelPills)
            sb.Append(pill);

        var legendY = prepared.TotalHeight - FramePad - LegendHeight + 4;
        var legendX = Math.Max(prepared.ViewBoxX + 4, FramePad + 12);
        sb.Append($"<g transform=\"translate({F(legendX)},{F(legendY)})\">");
        sb.Append($"<rect class=\"flg\" x=\"0\" y=\"0\" width=\"{F(Math.Min(Math.Max(prepared.TotalWidth - FramePad * 2 - 24, 720), 750))}\" height=\"26\" rx=\"5\"/>");
        sb.Append("<polygon class=\"cd-dia-comp\" points=\"12,13 18,9 24,13 18,17\"/><line class=\"cd-rel\" x1=\"24\" y1=\"13\" x2=\"44\" y2=\"13\"/><text class=\"flt\" x=\"50\" y=\"17\">合成（コンポジション）</text>");
        sb.Append("<polygon class=\"cd-dia-agg\" points=\"196,13 202,9 208,13 202,17\"/><line class=\"cd-rel\" x1=\"208\" y1=\"13\" x2=\"228\" y2=\"13\"/><text class=\"flt\" x=\"234\" y=\"17\">集約</text>");
        sb.Append("<polygon class=\"cd-tri\" points=\"274,13 284,8 284,18\"/><line class=\"cd-inh\" x1=\"284\" y1=\"13\" x2=\"304\" y2=\"13\"/><text class=\"flt\" x=\"310\" y=\"17\">汎化・継承</text>");
        sb.Append("<line class=\"cd-rel\" x1=\"392\" y1=\"13\" x2=\"422\" y2=\"13\"/><text class=\"flt\" x=\"428\" y=\"17\">関連</text>");
        sb.Append("<line class=\"cd-rel cd-rel-dep\" stroke-dasharray=\"5 3\" x1=\"474\" y1=\"13\" x2=\"506\" y2=\"13\"/><text class=\"flt\" x=\"512\" y=\"17\">依存</text>");
        sb.Append("</g></svg>");
        return sb.ToString();
    }

    private static void RenderGeneralizations(StringBuilder sb, Prepared prepared, List<string> labels)
    {
        var groups = prepared.Diagram.Relationships
            .Where(r => r.Kind == UmlRelationshipKind.Generalization
                && prepared.ById.ContainsKey(r.SourceId)
                && prepared.ById.ContainsKey(r.TargetId)
                && !IsHidden(prepared, r)
                && (prepared.Options.Coordinates is not { } coordinates
                    || coordinates.Edges.ContainsKey(r.Id)))
            .GroupBy(r => r.TargetId, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var parent = prepared.ById[group.Key];
            var children = group.Select(r => prepared.ById[r.SourceId]).OrderBy(n => n.Cx).ThenBy(n => n.Cy).ToList();
            if (children.Count == 0) continue;
            UmlClassInheritanceLayout? layout = null;
            if (prepared.Options.Layout?.Inheritances.TryGetValue(parent.Class.Id, out var configuredLayout) == true)
                layout = configuredLayout;
            var side = layout?.Side?.ToLowerInvariant() ?? "bottom";
            var parentPoint = GetSidePoint(parent, side, layout?.Anchor);
            if (layout?.BusX is double busX && side is "bottom" or "top")
            {
                var direction = side == "bottom" ? 1 : -1;
                var tipY = parentPoint.Y + direction * 12;
                var turnY = tipY + direction * 10;
                DrawTriangle(sb, parentPoint.X, parentPoint.Y, side);
                var childYs = new List<double>();
                foreach (var child in children)
                {
                    var childSide = layout.ChildSides?.GetValueOrDefault(child.Class.Id) ?? (child.Cx < busX ? "right" : "left");
                    var point = GetSidePoint(child, childSide, layout.ChildAnchors?.GetValueOrDefault(child.Class.Id));
                    childYs.Add(point.Y);
                    sb.Append($"<path class=\"cd-inh\" d=\"M{F(busX)} {F(point.Y)} L{F(point.X)} {F(point.Y)}\"/>");
                }
                sb.Append($"<path class=\"cd-inh\" d=\"M{F(parentPoint.X)} {F(tipY)} L{F(parentPoint.X)} {F(turnY)} L{F(busX)} {F(turnY)}\"/>");
                sb.Append($"<path class=\"cd-inh\" d=\"M{F(busX)} {F(Math.Min(turnY, childYs.Min()))} L{F(busX)} {F(Math.Max(turnY, childYs.Max()))}\"/>");
            }
            else if (side is "left" or "right")
            {
                var direction = side == "right" ? 1 : -1;
                var tipX = parentPoint.X + direction * 12;
                var sideBusX = layout?.Bus ?? tipX + direction * 16;
                DrawTriangle(sb, parentPoint.X, parentPoint.Y, side);
                sb.Append($"<path class=\"cd-inh\" d=\"M{F(tipX)} {F(parentPoint.Y)} L{F(sideBusX)} {F(parentPoint.Y)}\"/>");
                var busYs = new List<double> { parentPoint.Y };
                foreach (var child in children)
                {
                    var childSide = layout?.ChildSides?.GetValueOrDefault(child.Class.Id)
                        ?? layout?.ChildSide
                        ?? (side == "right" ? "left" : "right");
                    var childPoint = GetSidePoint(child, childSide, layout?.ChildAnchors?.GetValueOrDefault(child.Class.Id));
                    if (childSide is "top" or "bottom")
                    {
                        var approachY = childSide == "top" ? childPoint.Y - 22 : childPoint.Y + 22;
                        busYs.Add(approachY);
                        sb.Append($"<path class=\"cd-inh\" d=\"M{F(sideBusX)} {F(approachY)} L{F(childPoint.X)} {F(approachY)} L{F(childPoint.X)} {F(childPoint.Y)}\"/>");
                    }
                    else
                    {
                        busYs.Add(childPoint.Y);
                        sb.Append($"<path class=\"cd-inh\" d=\"M{F(sideBusX)} {F(childPoint.Y)} L{F(childPoint.X)} {F(childPoint.Y)}\"/>");
                    }
                }
                sb.Append($"<path class=\"cd-inh\" d=\"M{F(sideBusX)} {F(busYs.Min())} L{F(sideBusX)} {F(busYs.Max())}\"/>");
            }
            else
            {
                var busY = layout?.Bus ?? (side == "top" ? parentPoint.Y - 28 : parentPoint.Y + Math.Min(28, Math.Max(18, (children.Min(c => c.Y) - parentPoint.Y) * 0.48)));
                var triangleSide = side is "top" or "bottom" ? side : "top";
                DrawTriangle(sb, parentPoint.X, parentPoint.Y, triangleSide);
                var tipY = triangleSide == "top" ? parentPoint.Y - 12 : parentPoint.Y + 12;
                sb.Append($"<path class=\"cd-inh\" d=\"M{F(parentPoint.X)} {F(tipY)} L{F(parentPoint.X)} {F(busY)}\"/>");
                var minX = Math.Min(parentPoint.X, children.Min(c => c.Cx));
                var maxX = Math.Max(parentPoint.X, children.Max(c => c.Cx));
                sb.Append($"<path class=\"cd-inh\" d=\"M{F(minX)} {F(busY)} L{F(maxX)} {F(busY)}\"/>");
                foreach (var child in children)
                    sb.Append($"<path class=\"cd-inh\" d=\"M{F(child.Cx)} {F(busY)} L{F(child.Cx)} {F(triangleSide == "top" ? child.Bottom : child.Y)}\"/>");
            }
            if (!string.IsNullOrWhiteSpace(layout?.Label) && layout.LabelPosition is { Count: 2 } pos)
                labels.Add(SvgHelper.LabelPill(pos[0], pos[1], layout.Label, "ft ft-loop"));
        }
    }

    private static void DrawTriangle(StringBuilder sb, double x, double y, string side)
    {
        var points = side switch
        {
            "top" => $"{F(x)},{F(y)} {F(x - 7)},{F(y - 12)} {F(x + 7)},{F(y - 12)}",
            "right" => $"{F(x)},{F(y)} {F(x + 12)},{F(y - 7)} {F(x + 12)},{F(y + 7)}",
            "left" => $"{F(x)},{F(y)} {F(x - 12)},{F(y - 7)} {F(x - 12)},{F(y + 7)}",
            _ => $"{F(x)},{F(y)} {F(x - 7)},{F(y + 12)} {F(x + 7)},{F(y + 12)}",
        };
        sb.Append($"<polygon class=\"cd-tri\" points=\"{points}\"/>");
    }

    private static void DrawTargetTriangle(StringBuilder sb, Node target, IReadOnlyList<(double X, double Y)> points, string side)
    {
        var tip = side switch
        {
            "top" => (target.Cx, target.Y),
            "bottom" => (target.Cx, target.Bottom),
            "left" => (target.X, target.Cy),
            _ => (target.Right, target.Cy),
        };
        DrawTriangle(sb, tip.Item1, tip.Item2, side);
    }

    private static IEnumerable<(UmlClassRelationship Relationship, List<(double X, double Y)> Points, (string Text, UmlPoint Position)? Label)> RouteGeneralizationEdges(Prepared prepared)
    {
        foreach (var relationship in prepared.Diagram.Relationships.Where(r => r.Kind == UmlRelationshipKind.Generalization))
        {
            if (IsHidden(prepared, relationship))
                continue;
            if (prepared.Options.Coordinates is { } coordinates
                && !coordinates.Edges.ContainsKey(relationship.Id))
                continue;
            if (!prepared.ById.TryGetValue(relationship.SourceId, out var child)
                || !prepared.ById.TryGetValue(relationship.TargetId, out var parent))
                continue;
            UmlClassInheritanceLayout? layout = null;
            if (prepared.Options.Layout?.Inheritances.TryGetValue(parent.Class.Id, out var configuredLayout) == true)
                layout = configuredLayout;
            var side = layout?.Side?.ToLowerInvariant() ?? "bottom";
            var parentPoint = GetSidePoint(parent, side, null);
            var childPoint = GetSidePoint(child, side == "top" ? "bottom" : "top", null);
            var bus = side == "top"
                ? Math.Min(parentPoint.Y - 28, childPoint.Y + 18)
                : Math.Max(parentPoint.Y + 28, childPoint.Y - 18);
            var points = new List<(double, double)>
            {
                childPoint,
                (childPoint.X, bus),
                (parentPoint.X, bus),
                parentPoint,
            };
            var label = layout?.Label is { Length: > 0 } labelText && layout.LabelPosition is { Count: 2 } labelPosition
                ? (labelText, new UmlPoint(labelPosition[0], labelPosition[1]))
                : ((string Text, UmlPoint Position)?)null;
            yield return (relationship, points, label);
        }
    }

    private static bool IsHidden(Prepared prepared, UmlClassRelationship relationship) =>
        prepared.Options.Layout?.Edges.Any(layout =>
            layout.Hide
            && layout.From == relationship.SourceId
            && layout.To == relationship.TargetId
            && (string.IsNullOrWhiteSpace(layout.Label) || layout.Label == relationship.Name)) == true;

    private static string BuildRelationshipLabel(UmlClassRelationship relationship)
    {
        var label = relationship.Name?.Trim() ?? "";
        var multiplicity = relationship.TargetEnd?.Multiplicity?.Trim() ?? "";
        if (label.Length == 0) return multiplicity;
        if (multiplicity.Length == 0) return label;
        return $"{label} ({multiplicity})";
    }

    private static void RenderClassBox(StringBuilder sb, Node node, UmlClassRenderOptions options)
    {
        var css = node.IsExternal ? "cd-box cd-box-ext" : "cd-box";
        var elementId = options.ElementIdResolver?.Invoke(node.Class.Id) ?? node.Class.Id;
        var handles = options.IncludeLayoutHandles
            ? $" data-node-id=\"{Esc(elementId)}\" data-x=\"{F(node.X)}\" data-y=\"{F(node.Y)}\""
            : "";
        var link = options.ClassLinkResolver?.Invoke(node.Class.Id);
        var linked = !string.IsNullOrWhiteSpace(link);
        if (linked) css += " cd-link";
        var linkAttrs = linked
            ? $" data-nav=\"{Esc(link)}\" role=\"link\" tabindex=\"0\" aria-label=\"{Esc(node.Class.Name)} を開く\""
            : "";
        sb.Append($"<g class=\"{css}\"{handles}{linkAttrs}>");
        sb.Append($"<rect class=\"cd-rect\" x=\"{F(node.X)}\" y=\"{F(node.Y)}\" width=\"{F(node.Width)}\" height=\"{F(node.Height)}\" rx=\"4\"/>");
        var y = node.Y + 14;
        if (node.StereotypeText is not null)
        {
            sb.Append($"<text class=\"cd-stereo\" x=\"{F(node.Cx)}\" y=\"{F(y)}\" text-anchor=\"middle\">{Esc(node.StereotypeText)}</text>");
            y += 16;
        }
        var nameClass = node.Class.IsAbstract ? "cd-name cd-name-abs" : "cd-name";
        SvgHelper.AppendCenteredTextLines(sb, node.Cx, y + 3, 17, node.HeaderLines, nameClass);
        var separator = node.Y + node.HeaderHeight;
        DrawMembers(node.AttributeLines);
        separator += node.AttributeHeight;
        DrawMembers(node.OperationLines);

        void DrawMembers(List<MemberLine> lines)
        {
            if (lines.Count == 0) return;
            sb.Append($"<line class=\"cd-sep\" x1=\"{F(node.X)}\" y1=\"{F(separator)}\" x2=\"{F(node.Right)}\" y2=\"{F(separator)}\"/>");
            foreach (var (i, line) in lines.Index())
            {
                var decoration = line.IsStatic ? " text-decoration=\"underline\"" : "";
                var style = line.IsAbstract ? " font-style=\"italic\"" : "";
                sb.Append($"<text class=\"cd-attr\"{decoration}{style} x=\"{F(node.X + 10)}\" y=\"{F(separator + 15 + i * 16)}\">{Esc(line.Text)}</text>");
            }
        }
        sb.Append("</g>");
    }

    private static string BuildPath(IReadOnlyList<(double X, double Y)> points) =>
        string.Join(" ", points.Select((p, i) => $"{(i == 0 ? "M" : "L")}{F(p.X)} {F(p.Y)}"));

    private static string Sanitize(string value) =>
        string.Concat(value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    private static string Esc(string? value) => SvgHelper.Esc(value);

    private static string F(double value) => SvgHelper.F(value);
}
