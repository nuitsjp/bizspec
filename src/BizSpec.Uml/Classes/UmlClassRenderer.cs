using System.Text;

namespace BizSpec.Uml;

/// <summary>SVG renderer and deterministic layout engine for UML 2.5.1 class diagrams.</summary>
public sealed class UmlClassRenderer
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

    private Prepared Prepare(UmlClassDiagram diagram, UmlClassRenderOptions options)
    {
        var classesById = diagram.Classes.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var packagesById = diagram.Packages.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var packageNameById = diagram.Packages.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        var relations = diagram.Relationships.Where(r => classesById.ContainsKey(r.SourceId) && classesById.ContainsKey(r.TargetId)).ToList();
        var focusId = options.FocusClassId;
        var focus = focusId is not null && classesById.TryGetValue(focusId, out var focusClass) ? focusClass : null;

        bool IsNeighbor(UmlClass classifier) => focus is not null
            && (classifier.Id == focus.Id
                || relations.Any(r => (r.SourceId == focus.Id && r.TargetId == classifier.Id) || (r.TargetId == focus.Id && r.SourceId == classifier.Id)));

        var primary = focus is not null
            ? diagram.Classes.Where(IsNeighbor).OrderBy(c => c.Id == focus.Id ? 0 : 1).ThenBy(c => c.Id, StringComparer.Ordinal).ToList()
            : string.IsNullOrWhiteSpace(options.PackageFilter)
                ? diagram.Classes.ToList()
                : diagram.Classes.Where(c => packageNameById.GetValueOrDefault(c.PackageId ?? "") == options.PackageFilter || c.PackageId == options.PackageFilter).ToList();

        var included = new Dictionary<string, Node>(StringComparer.Ordinal);
        for (var i = 0; i < primary.Count; i++)
        {
            var classifier = primary[i];
            included[classifier.Id] = BuildNode(classifier, packageNameById.GetValueOrDefault(classifier.PackageId ?? "", options.DefaultPackageName ?? DefaultPackage), false, i);
        }

        if (focus is null && !string.IsNullOrWhiteSpace(options.PackageFilter))
        {
            var externalOrder = 1000;
            foreach (var classifier in primary)
            {
                foreach (var relationship in relations.Where(r => r.SourceId == classifier.Id || r.TargetId == classifier.Id))
                {
                    var targetId = relationship.SourceId == classifier.Id ? relationship.TargetId : relationship.SourceId;
                    if (included.ContainsKey(targetId) || !classesById.TryGetValue(targetId, out var target)) continue;
                    included[target.Id] = BuildNode(
                        target,
                        packageNameById.GetValueOrDefault(target.PackageId ?? "", options.ExternalPackageName ?? DefaultExternalPackage),
                        true,
                        externalOrder++);
                }
            }
        }

        var bands = new List<Band>();
        if (string.IsNullOrWhiteSpace(options.PackageFilter))
        {
            foreach (var package in diagram.Packages)
            {
                var band = new Band { Name = package.Name, PackageId = package.Id, IsExternal = false };
                band.Nodes.AddRange(included.Values.Where(n => !n.IsExternal && n.Class.PackageId == package.Id).OrderBy(n => n.Order));
                if (band.Nodes.Count > 0) bands.Add(band);
            }
            foreach (var node in included.Values.Where(n => !n.IsExternal && bands.All(b => !b.Nodes.Contains(n))))
            {
                var band = bands.FirstOrDefault(b => b.Name == node.PackageName);
                if (band is null)
                {
                    band = new Band { Name = node.PackageName, IsExternal = false };
                    bands.Add(band);
                }
                band.Nodes.Add(node);
            }
        }
        else
        {
            var packageId = diagram.Packages.FirstOrDefault(p => p.Name == options.PackageFilter || p.Id == options.PackageFilter)?.Id;
            var main = new Band { Name = options.PackageFilter!, PackageId = packageId, IsExternal = false };
            main.Nodes.AddRange(included.Values.Where(n => !n.IsExternal).OrderBy(n => n.Order));
            if (main.Nodes.Count > 0) bands.Add(main);
            var external = included.Values.Where(n => n.IsExternal).OrderBy(n => n.Order).ToList();
            if (external.Count > 0)
            {
                var extBand = new Band { Name = options.ExternalPackageName ?? DefaultExternalPackage, IsExternal = true };
                extBand.Nodes.AddRange(external);
                bands.Add(extBand);
            }
        }

        var prepared = new Prepared
        {
            Diagram = diagram,
            Options = options,
            Nodes = included.Values.OrderBy(n => n.Order).ToList(),
            Bands = bands,
            Edges = [],
            ById = included,
            TotalWidth = 0,
            TotalHeight = 0,
            BandLeft = 0,
            BandRight = 0,
            ViewBoxX = 10,
            ViewBoxY = HeaderHeight + FramePad + 2,
            ViewBoxWidth = 720,
            ViewBoxHeight = 240,
            HasManualLayout = false,
        };

        var generalizations = relations.Where(r => r.Kind == UmlRelationshipKind.Generalization).ToHashSet();
        prepared.Edges.AddRange(relations
            .Where(r => r.Kind != UmlRelationshipKind.Generalization)
            .Where(r => included.ContainsKey(r.SourceId) && included.ContainsKey(r.TargetId))
            .Select(r => new Edge(included[r.SourceId], included[r.TargetId], r, included[r.SourceId].Class.PackageId != included[r.TargetId].Class.PackageId)));

        if ((options.Layout is { Nodes.Count: > 0 }) || (options.Coordinates is { Shapes.Count: > 0 }))
            ApplyManualLayout(prepared, options.Layout, options.Coordinates);
        else
            ApplyAutomaticLayout(prepared, generalizations, relations);
        ExpandViewBoxForRoutes(prepared);
        return prepared;
    }

    private static void ExpandViewBoxForRoutes(Prepared prepared)
    {
        var minX = prepared.ViewBoxX;
        var minY = prepared.ViewBoxY;
        var maxX = prepared.ViewBoxX + prepared.ViewBoxWidth;
        var maxY = prepared.ViewBoxY + prepared.ViewBoxHeight;

        foreach (var route in RouteEdges(prepared, includeLabels: true))
        {
            foreach (var point in route.Points)
            {
                minX = Math.Min(minX, point.X - 20);
                minY = Math.Min(minY, point.Y - 20);
                maxX = Math.Max(maxX, point.X + 40);
                maxY = Math.Max(maxY, point.Y + 24);
            }
            if (route.LabelText.Length > 0)
            {
                var size = SvgHelper.LabelPillSize(route.LabelText);
                minX = Math.Min(minX, route.LabelPosition.X - size.Width / 2 - 8);
                minY = Math.Min(minY, route.LabelPosition.Y - size.Height / 2 - 8);
                maxX = Math.Max(maxX, route.LabelPosition.X + size.Width / 2 + 8);
                maxY = Math.Max(maxY, route.LabelPosition.Y + size.Height / 2 + 8);
            }
        }
        foreach (var route in RouteGeneralizationEdges(prepared))
        {
            foreach (var point in route.Points)
            {
                minX = Math.Min(minX, point.X - 20);
                minY = Math.Min(minY, point.Y - 20);
                maxX = Math.Max(maxX, point.X + 40);
                maxY = Math.Max(maxY, point.Y + 24);
            }
            if (route.Label is { } label)
            {
                var size = SvgHelper.LabelPillSize(label.Text);
                minX = Math.Min(minX, label.Position.X - size.Width / 2 - 8);
                minY = Math.Min(minY, label.Position.Y - size.Height / 2 - 8);
                maxX = Math.Max(maxX, label.Position.X + size.Width / 2 + 8);
                maxY = Math.Max(maxY, label.Position.Y + size.Height / 2 + 8);
            }
        }
        prepared.ViewBoxX = Math.Min(prepared.ViewBoxX, minX);
        prepared.ViewBoxY = Math.Min(prepared.ViewBoxY, minY);
        prepared.TotalWidth = Math.Max(prepared.TotalWidth, maxX + FramePad + 10);
        prepared.TotalHeight = Math.Max(prepared.TotalHeight, maxY + FramePad + LegendHeight);
        prepared.ViewBoxWidth = Math.Max(100, prepared.TotalWidth - prepared.ViewBoxX - 10);
        prepared.ViewBoxHeight = Math.Max(100, prepared.TotalHeight - prepared.ViewBoxY - FramePad + 4);
    }

    private static Node BuildNode(UmlClass classifier, string packageName, bool external, int order)
    {
        var stereotype = external
            ? $"«{packageName}»"
            : classifier.IsInterface && string.IsNullOrWhiteSpace(classifier.Stereotype)
                ? "«interface»"
                : string.IsNullOrWhiteSpace(classifier.Stereotype) ? null : $"«{classifier.Stereotype}»";
        var header = SvgHelper.WrapText(classifier.Name, 14);
        var attrs = new List<MemberLine>();
        var operations = new List<MemberLine>();
        if (!external)
        {
            foreach (var attribute in classifier.Attributes)
                attrs.AddRange(SvgHelper.WrapText(FormatAttribute(attribute), 28)
                    .Select(text => new MemberLine(text, attribute.IsStatic)));
            foreach (var operation in classifier.Operations)
                operations.AddRange(SvgHelper.WrapText(FormatOperation(operation), 28)
                    .Select(text => new MemberLine(text, operation.IsStatic, operation.IsAbstract)));
        }

        var maxTextWidth = header.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
        if (stereotype is not null) maxTextWidth = Math.Max(maxTextWidth, SvgHelper.EstimateTextWidth(stereotype, 10.5));
        foreach (var line in attrs.Concat(operations)) maxTextWidth = Math.Max(maxTextWidth, SvgHelper.EstimateTextWidth(line.Text, 11));

        var width = Math.Clamp(maxTextWidth + 24, external ? 132 : 156, 380);
        var headerHeight = (stereotype is not null ? 16 : 0) + header.Count * 17 + 16;
        var attributeHeight = attrs.Count > 0 ? attrs.Count * 16 + 12 : 0;
        var operationHeight = operations.Count > 0 ? operations.Count * 16 + 12 : 0;
        var height = headerHeight + attributeHeight + operationHeight;
        if (!external && attributeHeight == 0 && operationHeight == 0) height = Math.Max(height, 44);

        return new Node
        {
            Class = classifier,
            PackageName = packageName,
            IsExternal = external,
            Order = order,
            HeaderLines = header,
            StereotypeText = stereotype,
            AttributeLines = attrs,
            OperationLines = operations,
            Width = width,
            Height = height,
            HeaderHeight = headerHeight,
            AttributeHeight = attributeHeight,
            OperationHeight = operationHeight,
        };
    }

    private static string FormatAttribute(UmlAttribute attribute)
    {
        var visibility = VisibilitySymbol(attribute.Visibility);
        var value = string.IsNullOrWhiteSpace(attribute.Type) ? attribute.Name : $"{attribute.Name} : {attribute.Type}";
        if (!string.IsNullOrWhiteSpace(attribute.Multiplicity)) value += $" [{attribute.Multiplicity}]";
        if (!string.IsNullOrWhiteSpace(attribute.DefaultValue)) value += $" = {attribute.DefaultValue}";
        if (attribute.IsReadOnly) value += " {readOnly}";
        return visibility + value;
    }

    private static string FormatOperation(UmlOperation operation)
    {
        var parameters = string.Join(", ", operation.Parameters.Where(p => p.Direction != UmlParameterDirection.Return).Select(FormatParameter));
        var output = operation.Parameters.FirstOrDefault(p => p.Direction == UmlParameterDirection.Return);
        var type = operation.ReturnType ?? output?.Type;
        var multiplicity = operation.ReturnMultiplicity ?? output?.Multiplicity;
        var result = $"{VisibilitySymbol(operation.Visibility)}{operation.Name}({parameters})";
        if (!string.IsNullOrWhiteSpace(type)) result += $" : {type}";
        if (!string.IsNullOrWhiteSpace(multiplicity)) result += $" [{multiplicity}]";
        return result;
    }

    private static string FormatParameter(UmlParameter parameter)
    {
        var prefix = parameter.Direction switch
        {
            UmlParameterDirection.Out => "out ",
            UmlParameterDirection.InOut => "inout ",
            _ => "",
        };
        var result = prefix + parameter.Name;
        if (!string.IsNullOrWhiteSpace(parameter.Type)) result += $" : {parameter.Type}";
        if (!string.IsNullOrWhiteSpace(parameter.Multiplicity)) result += $" [{parameter.Multiplicity}]";
        if (!string.IsNullOrWhiteSpace(parameter.DefaultValue)) result += $" = {parameter.DefaultValue}";
        return result;
    }

    private static string VisibilitySymbol(UmlVisibility visibility) => visibility switch
    {
        UmlVisibility.Public => "+ ",
        UmlVisibility.Protected => "# ",
        UmlVisibility.Private => "- ",
        UmlVisibility.Package => "~ ",
        _ => "",
    };

    private static void ApplyAutomaticLayout(Prepared prepared, HashSet<UmlClassRelationship> generalizations, IReadOnlyList<UmlClassRelationship> allRelations)
    {
        const double bandPadX = 28;
        const double bandTopPad = 42;
        const double bandBottomPad = 28;
        const double columnGap = 34;
        const double rowGap = 68;
        const double bandGap = 58;
        const double sideChannel = 132;
        var gapCache = new Dictionary<(string, string), double>();

        double GapBetween(Node a, Node b)
        {
            var key = SvgHelper.MakeUndirectedPair(a.Class.Id, b.Class.Id);
            if (gapCache.TryGetValue(key, out var cached)) return cached;
            var maxLabel = prepared.Edges
                .Where(e => SvgHelper.MakeUndirectedPair(e.From.Class.Id, e.To.Class.Id) == key)
                .Select(e => SvgHelper.EstimateTextWidth(BuildRelationshipLabel(e.Relationship), 11.5))
                .DefaultIfEmpty(0)
                .Max();
            var gap = maxLabel <= 0 ? columnGap : Math.Max(columnGap, maxLabel + 36);
            gapCache[key] = gap;
            return gap;
        }

        var maxBandWidth = 680.0;
        var rowsByBand = new Dictionary<Band, List<(List<Node> Nodes, double Width, double Height)>>();
        foreach (var band in prepared.Bands)
        {
            var rows = ComputeRows(band, prepared.Edges, allRelations);
            var metrics = new List<(List<Node>, double, double)>();
            double widest = 0;
            double totalHeight = 0;
            for (var i = 0; i < rows.Count; i++)
            {
                var width = rows[i].Sum(n => n.Width) + rows[i].Zip(rows[i].Skip(1), GapBetween).Sum(g => g);
                var height = rows[i].Max(n => n.Height);
                metrics.Add((rows[i], width, height));
                widest = Math.Max(widest, width);
                totalHeight += height + (i == 0 ? 0 : rowGap);
            }
            rowsByBand[band] = metrics;
            band.Width = Math.Max(420, widest + bandPadX * 2);
            band.Height = bandTopPad + totalHeight + bandBottomPad;
            maxBandWidth = Math.Max(maxBandWidth, band.Width);
        }

        var bandX = FramePad + sideChannel;
        var bandY = FramePad + HeaderHeight + 22;
        foreach (var band in prepared.Bands)
        {
            band.X = bandX;
            band.Y = bandY;
            band.Width = maxBandWidth;
            var y = band.Y + bandTopPad;
            foreach (var row in rowsByBand[band])
            {
                var x = band.X + (band.Width - row.Width) / 2;
                foreach (var node in row.Nodes)
                {
                    node.X = x;
                    node.Y = y + (row.Height - node.Height) / 2;
                    x += node.Width + (node == row.Nodes[^1] ? 0 : GapBetween(node, row.Nodes[row.Nodes.IndexOf(node) + 1]));
                }
                y += row.Height + rowGap;
            }
            bandY += band.Height + bandGap;
        }

        prepared.BandLeft = bandX;
        prepared.BandRight = bandX + maxBandWidth;
        prepared.TotalWidth = bandX + maxBandWidth + sideChannel + FramePad;
        prepared.TotalHeight = Math.Max(240, bandY - bandGap + 20 + LegendHeight + FramePad);
        prepared.ViewBoxX = 10;
        prepared.ViewBoxY = FramePad + HeaderHeight + 2;
        prepared.ViewBoxWidth = Math.Max(100, prepared.TotalWidth - prepared.ViewBoxX - 10);
        prepared.ViewBoxHeight = Math.Max(100, prepared.TotalHeight - prepared.ViewBoxY - FramePad + 4);
    }

    private static List<List<Node>> ComputeRows(Band band, IReadOnlyList<Edge> edges, IReadOnlyList<UmlClassRelationship> relations)
    {
        var byId = band.Nodes.ToDictionary(n => n.Class.Id, StringComparer.Ordinal);
        foreach (var node in band.Nodes) node.Rank = 0;
        var rankEdges = new List<(string Parent, string Child)>();
        foreach (var relationship in relations)
        {
            if (!byId.ContainsKey(relationship.SourceId) || !byId.ContainsKey(relationship.TargetId)) continue;
            if (relationship.Kind == UmlRelationshipKind.Generalization || relationship.Kind == UmlRelationshipKind.Association && relationship.Ends.Any(e => e.Aggregation != UmlAggregationKind.None))
                rankEdges.Add((relationship.Kind == UmlRelationshipKind.Generalization ? relationship.TargetId : relationship.SourceId, relationship.Kind == UmlRelationshipKind.Generalization ? relationship.SourceId : relationship.TargetId));
        }
        var childrenByParent = rankEdges.GroupBy(e => e.Parent).ToDictionary(g => g.Key, g => g.Select(e => e.Child).ToList(), StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new HashSet<string>(StringComparer.Ordinal);
        var dag = new List<(string Parent, string Child)>();
        void Visit(string id)
        {
            if (!visited.Add(id)) return;
            stack.Add(id);
            if (childrenByParent.TryGetValue(id, out var children))
                foreach (var child in children)
                {
                    if (stack.Contains(child)) continue;
                    dag.Add((id, child));
                    Visit(child);
                }
            stack.Remove(id);
        }
        foreach (var node in band.Nodes) Visit(node.Class.Id);
        var dagByParent = dag.GroupBy(e => e.Parent).ToDictionary(g => g.Key, g => g.Select(e => e.Child).ToList(), StringComparer.Ordinal);
        var inDegree = band.Nodes.ToDictionary(n => n.Class.Id, _ => 0, StringComparer.Ordinal);
        foreach (var edge in dag) inDegree[edge.Child]++;
        var queue = new Queue<string>(inDegree.Where(x => x.Value == 0).Select(x => x.Key));
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            if (!dagByParent.TryGetValue(parent, out var children)) continue;
            foreach (var child in children)
            {
                byId[child].Rank = Math.Max(byId[child].Rank, byId[parent].Rank + 1);
                if (--inDegree[child] == 0) queue.Enqueue(child);
            }
        }

        var rows = new List<List<Node>>();
        var maxRank = band.Nodes.Count == 0 ? 0 : band.Nodes.Max(n => n.Rank);
        for (var rank = 0; rank <= maxRank; rank++)
        {
            var row = band.Nodes.Where(n => n.Rank == rank).OrderBy(n => n.Order).ToList();
            for (var i = 0; i < row.Count; i += 6) rows.Add(row.Skip(i).Take(6).ToList());
        }
        return rows;
    }

    private static void ApplyManualLayout(Prepared prepared, UmlClassViewLayout? layout, UmlLayout? coordinates)
    {
        prepared.HasManualLayout = true;
        var maxBottom = FramePad + HeaderHeight + 60;
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in prepared.Nodes)
        {
            if (layout?.Nodes.TryGetValue(node.Class.Id, out var value) == true)
            {
                node.X = value.X;
                node.Y = value.Y;
                if (value.Width is > 40) node.Width = value.Width.Value;
                if (value.Height is > 0) node.Height = Math.Max(node.Height, value.Height.Value);
            }
            else if (coordinates?.Shapes.TryGetValue(node.Class.Id, out var shape) == true)
            {
                node.X = shape.X;
                node.Y = shape.Y;
                if (shape.Width > 40) node.Width = shape.Width;
                if (shape.Height > 0) node.Height = Math.Max(node.Height, shape.Height);
            }
            else continue;
            placed.Add(node.Class.Id);
            maxBottom = Math.Max(maxBottom, node.Bottom);
        }
        var x = FramePad + 40;
        var y = maxBottom + 60;
        foreach (var node in prepared.Nodes.Where(n => !placed.Contains(n.Class.Id)).OrderBy(n => n.Order))
        {
            node.X = x;
            node.Y = y;
            x += node.Width + 30;
        }

        foreach (var band in prepared.Bands)
        {
            if (layout?.Packages.TryGetValue(band.Name, out var packageLayout) == true)
            {
                band.X = packageLayout.X;
                band.Y = packageLayout.Y;
                band.Width = packageLayout.Width;
                band.Height = packageLayout.Height;
            }
            else if (band.PackageId is { } packageId && coordinates?.Shapes.TryGetValue(packageId, out var packageShape) == true)
            {
                band.X = packageShape.X;
                band.Y = packageShape.Y;
                band.Width = packageShape.Width;
                band.Height = packageShape.Height;
            }
            else if (band.Nodes.Count > 0)
            {
                band.X = Math.Max(FramePad + 12, band.Nodes.Min(n => n.X) - 22);
                band.Y = Math.Max(FramePad + HeaderHeight + 12, band.Nodes.Min(n => n.Y) - 38);
                band.Width = Math.Max(220, band.Nodes.Max(n => n.Right) + 22 - band.X);
                band.Height = Math.Max(100, band.Nodes.Max(n => n.Bottom) + 22 - band.Y);
            }
        }

        var minX = prepared.Nodes.Count > 0 ? prepared.Nodes.Min(n => n.X) : 10;
        var minY = prepared.Nodes.Count > 0 ? prepared.Nodes.Min(n => n.Y) : FramePad + HeaderHeight + 2;
        var maxX = prepared.Nodes.Count > 0 ? prepared.Nodes.Max(n => n.Right) : 640;
        var maxY = prepared.Nodes.Count > 0 ? prepared.Nodes.Max(n => n.Bottom) : 240;
        if (prepared.Bands.Count > 0)
        {
            minX = Math.Min(minX, prepared.Bands.Min(b => b.X));
            minY = Math.Min(minY, prepared.Bands.Min(b => b.Y));
            maxX = Math.Max(maxX, prepared.Bands.Max(b => b.X + b.Width));
            maxY = Math.Max(maxY, prepared.Bands.Max(b => b.Y + b.Height));
        }
        foreach (var edge in layout?.Edges ?? [])
        {
            foreach (var point in edge.Points)
            {
                minX = Math.Min(minX, point.X - 20);
                minY = Math.Min(minY, point.Y - 20);
                maxX = Math.Max(maxX, point.X + 40);
                maxY = Math.Max(maxY, point.Y + 24);
            }
            if (edge.LabelPosition is { } labelPosition)
            {
                var labelSize = SvgHelper.LabelPillSize(edge.Label ?? "");
                minX = Math.Min(minX, labelPosition.X - labelSize.Width / 2 - 8);
                minY = Math.Min(minY, labelPosition.Y - labelSize.Height / 2 - 8);
                maxX = Math.Max(maxX, labelPosition.X + labelSize.Width / 2 + 8);
                maxY = Math.Max(maxY, labelPosition.Y + labelSize.Height / 2 + 8);
            }
        }
        var inheritanceLayouts = layout is null
            ? Enumerable.Empty<UmlClassInheritanceLayout>()
            : layout.Inheritances.Values;
        foreach (var inheritance in inheritanceLayouts)
        {
            if (inheritance.LabelPosition is not { Count: 2 } position) continue;
            var labelSize = SvgHelper.LabelPillSize(inheritance.Label ?? "");
            minX = Math.Min(minX, position[0] - labelSize.Width / 2 - 8);
            minY = Math.Min(minY, position[1] - labelSize.Height / 2 - 8);
            maxX = Math.Max(maxX, position[0] + labelSize.Width / 2 + 8);
            maxY = Math.Max(maxY, position[1] + labelSize.Height / 2 + 8);
        }
        if (coordinates is not null)
        {
            foreach (var points in coordinates.Edges.Values)
                foreach (var point in points)
                {
                    minX = Math.Min(minX, point.X - 20);
                    minY = Math.Min(minY, point.Y - 20);
                    maxX = Math.Max(maxX, point.X + 40);
                    maxY = Math.Max(maxY, point.Y + 24);
                }
            foreach (var label in coordinates.Labels.Values)
            {
                minX = Math.Min(minX, label.X - 8);
                minY = Math.Min(minY, label.Y - 8);
                maxX = Math.Max(maxX, label.Right + 8);
                maxY = Math.Max(maxY, label.Bottom + 8);
            }
        }
        prepared.BandLeft = prepared.Bands.Count > 0 ? prepared.Bands.Min(b => b.X) : FramePad + 24;
        prepared.BandRight = prepared.Bands.Count > 0 ? prepared.Bands.Max(b => b.X + b.Width) : maxX;
        prepared.TotalWidth = Math.Max(720, maxX + FramePad + 28);
        prepared.TotalHeight = Math.Max(260, maxY + 24 + LegendHeight + FramePad);
        prepared.ViewBoxX = Math.Min(10, minX - 16);
        prepared.ViewBoxY = Math.Min(FramePad + HeaderHeight + 2, minY - 16);
        prepared.ViewBoxWidth = Math.Max(100, prepared.TotalWidth - prepared.ViewBoxX - 10);
        prepared.ViewBoxHeight = Math.Max(100, prepared.TotalHeight - prepared.ViewBoxY - FramePad + 4);
    }

    private sealed class RoutedEdge
    {
        public required Edge Edge { get; init; }
        public required List<(double X, double Y)> Points { get; init; }
        public required string LabelText { get; init; }
        public required string LabelCss { get; init; }
        public required (double X, double Y) LabelPosition { get; init; }
        public bool RespectLabelPosition { get; init; }
    }

    private static List<RoutedEdge> RouteEdges(Prepared prepared, bool includeLabels)
    {
        var result = new List<RoutedEdge>();
        var pairGroups = prepared.Edges.GroupBy(e => SvgHelper.MakeUndirectedPair(e.From.Class.Id, e.To.Class.Id))
            .ToDictionary(g => g.Key, g => g.ToList());
        var manual = prepared.Options.Layout?.Edges.ToList() ?? [];
        var used = new HashSet<UmlClassEdgeLayout>();
        var leftLane = 0;
        var rightLane = 0;
        var interBand = new Dictionary<int, int>();
        var bandIndex = prepared.Bands.SelectMany((band, i) => band.Nodes.Select(node => (node.Class.Id, i))).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var inheritanceParents = prepared.Diagram.Relationships.Where(r => r.Kind == UmlRelationshipKind.Generalization).Select(r => r.TargetId).ToHashSet(StringComparer.Ordinal);

        foreach (var edge in prepared.Edges)
        {
            if (prepared.Options.Coordinates is { } importedCoordinates)
            {
                if (!importedCoordinates.Edges.TryGetValue(edge.Relationship.Id, out var coordinatePoints)
                    || coordinatePoints.Count < 2)
                    continue;
                var coordinateManualEdge = FindManualEdge(manual, edge, used);
                if (coordinateManualEdge?.Hide == true) continue;
                var coordinateRoute = coordinatePoints.Select(point => (point.X, point.Y)).ToList();
                var coordinateLabel = importedCoordinates.Labels.TryGetValue(edge.Relationship.Id, out var bounds)
                    ? (bounds.Cx, bounds.Cy)
                    : ComputePolylineMidpoint(coordinateRoute);
                if (edge.IsCrossPackage && CrossesOtherNode(coordinateRoute, edge, prepared))
                {
                    (coordinateRoute, coordinateLabel) = RouteCrossPackageEdge(
                        edge,
                        offset: 0,
                        prepared,
                        bandIndex,
                        interBand,
                        ref leftLane,
                        ref rightLane);
                    if (importedCoordinates.Labels.ContainsKey(edge.Relationship.Id))
                        coordinateLabel = (bounds.Cx, bounds.Cy);
                }
                var coordinateText = BuildRelationshipLabel(edge.Relationship);
                result.Add(new RoutedEdge
                {
                    Edge = edge,
                    Points = coordinateRoute,
                    LabelPosition = coordinateLabel,
                    LabelText = coordinateText,
                    LabelCss = edge.Relationship.Kind is UmlRelationshipKind.Dependency or UmlRelationshipKind.Realization ? "ft ft-loop" : "ft",
                    RespectLabelPosition = importedCoordinates.Labels.ContainsKey(edge.Relationship.Id),
                });
                continue;
            }

            var manualEdge = FindManualEdge(manual, edge, used);
            if (manualEdge?.Hide == true) continue;
            var pair = pairGroups[SvgHelper.MakeUndirectedPair(edge.From.Class.Id, edge.To.Class.Id)];
            var idx = pair.IndexOf(edge);
            var offset = (idx - (pair.Count - 1) / 2.0) * 24;
            List<(double X, double Y)> points;
            (double X, double Y) label;
            var respect = false;
            if (manualEdge is not null)
            {
                (points, label) = RouteManualEdge(edge, manualEdge);
                respect = manualEdge.LabelPosition is not null;
            }
            else if (prepared.HasManualLayout)
            {
                (points, label) = RouteSmartManualEdge(edge, offset, idx, inheritanceParents);
            }
            else
            {
                (points, label) = RouteAutomaticEdge(edge, offset, idx, prepared, bandIndex, interBand, inheritanceParents, ref leftLane, ref rightLane);
            }
            var text = BuildRelationshipLabel(edge.Relationship);
            result.Add(new RoutedEdge
            {
                Edge = edge,
                Points = points,
                LabelPosition = label,
                LabelText = text,
                LabelCss = edge.Relationship.Kind is UmlRelationshipKind.Dependency or UmlRelationshipKind.Realization ? "ft ft-loop" : "ft",
                RespectLabelPosition = respect,
            });
        }
        return result;
    }

    private static UmlClassEdgeLayout? FindManualEdge(List<UmlClassEdgeLayout> layouts, Edge edge, HashSet<UmlClassEdgeLayout> used)
    {
        foreach (var layout in layouts)
        {
            if (used.Contains(layout) || layout.From != edge.From.Class.Id || layout.To != edge.To.Class.Id) continue;
            if (!string.IsNullOrWhiteSpace(layout.Label) && layout.Label != edge.Relationship.Name) continue;
            used.Add(layout);
            return layout;
        }
        return null;
    }

    private static (List<(double X, double Y)> Points, (double X, double Y) Label) RouteManualEdge(Edge edge, UmlClassEdgeLayout layout)
    {
        var fromSide = layout.FromSide?.ToLowerInvariant() ?? GuessBestSide(edge.From, edge.To);
        var toSide = layout.ToSide?.ToLowerInvariant() ?? GuessBestSide(edge.To, edge.From);
        var start = GetSidePoint(edge.From, fromSide, layout.FromPosition);
        var end = GetSidePoint(edge.To, toSide, layout.ToPosition);
        var points = new List<(double, double)> { start };
        if (layout.Points.Count > 0)
            points.AddRange(layout.Points.Select(p => (p.X, p.Y)));
        else
            points.AddRange(BuildOrthogonalMidpoints(start, fromSide, end, toSide));
        points.Add(end);
        var label = layout.LabelPosition is { } labelPoint
            ? (labelPoint.X, labelPoint.Y)
            : ComputePolylineMidpoint(points);
        return (points, label);
    }

    private static (List<(double X, double Y)> Points, (double X, double Y) Label) RouteSmartManualEdge(Edge edge, double offset, int pairIndex, HashSet<string> inheritanceParents)
    {
        if (edge.From == edge.To) return BuildSelfLoop(edge.From, pairIndex, 26, 20);
        var fromSide = GuessBestSide(edge.From, edge.To);
        var toSide = GuessBestSide(edge.To, edge.From);
        var start = GetSidePointWithOffset(edge.From, fromSide, offset, fromSide == "bottom" && inheritanceParents.Contains(edge.From.Class.Id));
        var end = GetSidePointWithOffset(edge.To, toSide, offset, false);
        var points = new List<(double, double)> { start };
        points.AddRange(BuildOrthogonalMidpoints(start, fromSide, end, toSide));
        points.Add(end);
        var middle = ComputePolylineMidpoint(points);
        return (points, (middle.X, middle.Y - 8));
    }

    private static (List<(double X, double Y)> Points, (double X, double Y) Label) RouteAutomaticEdge(
        Edge edge,
        double offset,
        int pairIndex,
        Prepared prepared,
        Dictionary<string, int> bandIndex,
        Dictionary<int, int> interBand,
        HashSet<string> inheritanceParents,
        ref int leftLane,
        ref int rightLane)
    {
        if (edge.From == edge.To) return BuildSelfLoop(edge.From, pairIndex, 28, 18);
        if (edge.IsCrossPackage
            && bandIndex.ContainsKey(edge.From.Class.Id)
            && bandIndex.ContainsKey(edge.To.Class.Id))
            return RouteCrossPackageEdge(edge, offset, prepared, bandIndex, interBand, ref leftLane, ref rightLane);
        var sameRow = Math.Abs(edge.From.Cy - edge.To.Cy) < 28;
        var fromAbove = edge.From.Bottom < edge.To.Y - 8;
        var toAbove = edge.To.Bottom < edge.From.Y - 8;
        if (sameRow && !HasNodeBetweenHorizontal(edge.From, edge.To, prepared.Nodes))
        {
            var leftToRight = edge.From.Cx < edge.To.Cx;
            var sx = leftToRight ? edge.From.Right : edge.From.X;
            var ex = leftToRight ? edge.To.X : edge.To.Right;
            var y = Math.Clamp(edge.From.Cy + offset, Math.Max(edge.From.Y + 10, edge.To.Y + 10), Math.Min(edge.From.Bottom - 10, edge.To.Bottom - 10));
            return ([(sx, y), (ex, y)], ((sx + ex) / 2, y - 10));
        }
        if (!edge.IsCrossPackage && (fromAbove || toAbove) && !HasNodeBetweenVertical(edge.From, edge.To, prepared.Nodes))
        {
            var startShift = offset;
            if (fromAbove && inheritanceParents.Contains(edge.From.Class.Id) && Math.Abs(startShift) < 22) startShift = edge.To.Cx >= edge.From.Cx ? 34 : -34;
            var sx = Math.Clamp(edge.From.Cx + startShift, edge.From.X + 16, edge.From.Right - 16);
            var ex = Math.Clamp(edge.To.Cx + offset, edge.To.X + 16, edge.To.Right - 16);
            var sy = fromAbove ? edge.From.Bottom : edge.From.Y;
            var ey = fromAbove ? edge.To.Y : edge.To.Bottom;
            var middleY = (sy + ey) / 2 + offset * 0.25;
            var points = Math.Abs(sx - ex) < 2
                ? new List<(double, double)> { (sx, sy), (ex, ey) }
                : new List<(double, double)> { (sx, sy), (sx, middleY), (ex, middleY), (ex, ey) };
            return (points, (Math.Abs(sx - ex) < 2 ? sx + (offset >= 0 ? 22 : -22) : (sx + ex) / 2, middleY - 8));
        }
        var useLeft = (edge.From.Cx + edge.To.Cx) / 2 < (prepared.BandLeft + prepared.BandRight) / 2;
        var lane = useLeft ? prepared.BandLeft - 22 - (leftLane++ % 6) * 14 : prepared.BandRight + 22 + (rightLane++ % 6) * 14;
        var startX = useLeft ? edge.From.X : edge.From.Right;
        var endX = useLeft ? edge.To.X : edge.To.Right;
        var startY = Math.Clamp(edge.From.Cy + offset * 0.6, edge.From.Y + 12, edge.From.Bottom - 12);
        var endY = Math.Clamp(edge.To.Cy + offset * 0.6, edge.To.Y + 12, edge.To.Bottom - 12);
        return ([(startX, startY), (lane, startY), (lane, endY), (endX, endY)], (lane, (startY + endY) / 2 + offset * 0.35));
    }

    private static (List<(double X, double Y)> Points, (double X, double Y) Label) RouteCrossPackageEdge(
        Edge edge,
        double offset,
        Prepared prepared,
        Dictionary<string, int> bandIndex,
        Dictionary<int, int> interBand,
        ref int leftLane,
        ref int rightLane)
    {
        if (!bandIndex.TryGetValue(edge.From.Class.Id, out var fromBand)
            || !bandIndex.TryGetValue(edge.To.Class.Id, out var toBand))
            return ([(edge.From.Cx, edge.From.Cy), (edge.To.Cx, edge.To.Cy)], ((edge.From.Cx + edge.To.Cx) / 2, (edge.From.Cy + edge.To.Cy) / 2));

        var upperBandIndex = Math.Min(fromBand, toBand);
        var lowerBandIndex = Math.Max(fromBand, toBand);
        var upperBand = prepared.Bands[upperBandIndex];
        var lowerBand = prepared.Bands[lowerBandIndex];
        var index = interBand.GetValueOrDefault(upperBandIndex);
        interBand[upperBandIndex] = index + 1;
        var useLeft = (edge.From.Cx + edge.To.Cx) / 2 < (prepared.BandLeft + prepared.BandRight) / 2;
        var lane = useLeft
            ? prepared.BandLeft - 22 - (leftLane++ % 6) * 14
            : prepared.BandRight + 22 + (rightLane++ % 6) * 14;
        var upper = fromBand == upperBandIndex ? edge.From : edge.To;
        var lower = fromBand == lowerBandIndex ? edge.From : edge.To;
        var upperX = Math.Clamp(upper.Cx + offset,
            upperBand.X + 16, upperBand.X + upperBand.Width - 16);
        var lowerX = Math.Clamp(lower.Cx + offset,
            lowerBand.X + 16, lowerBand.X + lowerBand.Width - 16);
        var gapY = fromBand == lowerBandIndex
            ? upperBand.Y + upperBand.Height + 12 + (index % 3) * 8
            : lowerBand.Y - 12 - (index % 3) * 8;
        var outsideY = fromBand == lowerBandIndex
            ? upperBand.Y - 22 - (index % 3) * 8
            : lowerBand.Y + lowerBand.Height + 22 + (index % 3) * 8;

        if (fromBand == lowerBandIndex)
        {
            var points = new List<(double, double)>
            {
                (lowerX, edge.From.Y),
                (lowerX, gapY),
                (lane, gapY),
                (lane, outsideY),
                (upperX, outsideY),
                (upperX, edge.To.Y),
            };
            return (points, (lane, (gapY + outsideY) / 2));
        }

        var descending = new List<(double, double)>
        {
            (upperX, edge.From.Bottom),
            (upperX, gapY),
            (lane, gapY),
            (lane, outsideY),
            (lowerX, outsideY),
            (lowerX, edge.To.Bottom),
        };
        return (descending, (lane, (gapY + outsideY) / 2));
    }

    private static bool CrossesOtherNode(IReadOnlyList<(double X, double Y)> points, Edge edge, Prepared prepared)
    {
        foreach (var node in prepared.Nodes)
        {
            if (node == edge.From || node == edge.To) continue;
            for (var i = 1; i < points.Count; i++)
            {
                var x1 = Math.Min(points[i - 1].X, points[i].X);
                var x2 = Math.Max(points[i - 1].X, points[i].X);
                var y1 = Math.Min(points[i - 1].Y, points[i].Y);
                var y2 = Math.Max(points[i - 1].Y, points[i].Y);
                if (x2 > node.X + 2 && x1 < node.Right - 2 && y2 > node.Y + 2 && y1 < node.Bottom - 2)
                    return true;
            }
        }
        return false;
    }

    private static (List<(double X, double Y)> Points, (double X, double Y) Label) BuildSelfLoop(Node node, int index, double baseOffset, double labelOffset)
    {
        var x0 = node.Right;
        var y0 = node.Y + Math.Min(18, node.Height * 0.3);
        var y1 = node.Y + Math.Max(node.Height - 16, node.Height * 0.72);
        var loopX = node.Right + baseOffset + index * 24;
        return ([(x0, y0), (loopX, y0), (loopX, y1), (x0, y1)], (loopX + labelOffset, (y0 + y1) / 2));
    }

    private static string GuessBestSide(Node from, Node to)
    {
        var dx = to.Cx - from.Cx;
        var dy = to.Cy - from.Cy;
        var overlapX = Math.Min(from.Right, to.Right) - Math.Max(from.X, to.X);
        var overlapY = Math.Min(from.Bottom, to.Bottom) - Math.Max(from.Y, to.Y);
        if (overlapY > 12) return dx >= 0 ? "right" : "left";
        if (overlapX > 12) return dy >= 0 ? "bottom" : "top";
        return Math.Abs(dx) >= Math.Abs(dy) ? (dx >= 0 ? "right" : "left") : (dy >= 0 ? "bottom" : "top");
    }

    private static (double X, double Y) GetSidePoint(Node node, string side, double? position)
    {
        if (side is "top" or "bottom")
        {
            var y = side == "top" ? node.Y : node.Bottom;
            var x = !position.HasValue ? node.Cx : position.Value <= 1 ? node.X + node.Width * Math.Clamp(position.Value, 0.05, 0.95) : Math.Clamp(position.Value, node.X + 8, node.Right - 8);
            return (x, y);
        }
        var xSide = side == "left" ? node.X : node.Right;
        var ySide = !position.HasValue ? node.Cy : position.Value <= 1 ? node.Y + node.Height * Math.Clamp(position.Value, 0.05, 0.95) : Math.Clamp(position.Value, node.Y + 8, node.Bottom - 8);
        return (xSide, ySide);
    }

    private static (double X, double Y) GetSidePointWithOffset(Node node, string side, double offset, bool avoidCenter)
    {
        if (avoidCenter && Math.Abs(offset) < 20) offset = 30;
        return side is "top" or "bottom"
            ? (Math.Clamp(node.Cx + offset, node.X + 14, node.Right - 14), side == "top" ? node.Y : node.Bottom)
            : (side == "left" ? node.X : node.Right, Math.Clamp(node.Cy + offset, node.Y + 12, node.Bottom - 12));
    }

    private static List<(double X, double Y)> BuildOrthogonalMidpoints((double X, double Y) start, string fromSide, (double X, double Y) end, string toSide)
    {
        var fromHorizontal = fromSide is "left" or "right";
        var toHorizontal = toSide is "left" or "right";
        if (fromHorizontal && toHorizontal)
            return Math.Abs(start.Y - end.Y) < 2 ? [] : [((start.X + end.X) / 2, start.Y), ((start.X + end.X) / 2, end.Y)];
        if (!fromHorizontal && !toHorizontal)
            return Math.Abs(start.X - end.X) < 2 ? [] : [(start.X, (start.Y + end.Y) / 2), (end.X, (start.Y + end.Y) / 2)];
        return fromHorizontal ? [(end.X, start.Y)] : [(start.X, end.Y)];
    }

    private static (double X, double Y) ComputePolylineMidpoint(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count == 0) return (0, 0);
        if (points.Count == 1) return points[0];
        var lengths = new double[points.Count - 1];
        var total = 0.0;
        for (var i = 0; i < lengths.Length; i++)
        {
            lengths[i] = Math.Sqrt(Math.Pow(points[i + 1].X - points[i].X, 2) + Math.Pow(points[i + 1].Y - points[i].Y, 2));
            total += lengths[i];
        }
        var half = total / 2;
        var soFar = 0.0;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (soFar + lengths[i] >= half && lengths[i] > 0.001)
            {
                var ratio = (half - soFar) / lengths[i];
                return (points[i].X + (points[i + 1].X - points[i].X) * ratio, points[i].Y + (points[i + 1].Y - points[i].Y) * ratio);
            }
            soFar += lengths[i];
        }
        return points[points.Count / 2];
    }

    private static bool HasNodeBetweenHorizontal(Node a, Node b, IEnumerable<Node> nodes) =>
        nodes.Any(n => n != a && n != b && n.Right > Math.Min(a.Right, b.Right) + 2 && n.X < Math.Max(a.X, b.X) - 2 && n.Bottom > Math.Min(a.Y, b.Y) + 4 && n.Y < Math.Max(a.Bottom, b.Bottom) - 4);

    private static bool HasNodeBetweenVertical(Node a, Node b, IEnumerable<Node> nodes) =>
        nodes.Any(n => n != a && n != b && n.Bottom > Math.Min(a.Bottom, b.Bottom) + 6 && n.Y < Math.Max(a.Y, b.Y) - 6 && n.Right > Math.Min(a.Cx, b.Cx) - 24 && n.X < Math.Max(a.Cx, b.Cx) + 24);

    private static (double X, double Y) ResolveLabelCollision(double x, double y, string text, double minX, double minY, double maxX, double maxY, List<(double X1, double Y1, double X2, double Y2)> occupied)
    {
        var (width, height) = SvgHelper.LabelPillSize(text);
        var cx = Math.Clamp(x, minX + width / 2, Math.Max(minX + width / 2, maxX - width / 2));
        var cy = Math.Clamp(y, minY + height / 2, Math.Max(minY + height / 2, maxY - height / 2));
        for (var offset = 0; offset <= 160; offset += 10)
        {
            if (TryPlace(cx, cy - offset, out var result)) return result;
            if (offset == 0) continue;
            if (TryPlace(cx, cy + offset, out result)) return result;
            if (TryPlace(cx - offset, cy, out result)) return result;
            if (TryPlace(cx + offset, cy, out result)) return result;
        }
        occupied.Add(SvgHelper.LabelRect(cx, cy, text));
        return (cx, cy);

        bool TryPlace(double tx, double ty, out (double X, double Y) result)
        {
            var rect = SvgHelper.LabelRect(tx, ty, text);
            if (rect.X1 < minX || rect.X2 > maxX || rect.Y1 < minY || rect.Y2 > maxY || occupied.Any(p => SvgHelper.RectOverlaps(rect, p, 2)))
            {
                result = default;
                return false;
            }
            occupied.Add(rect);
            result = (tx, ty);
            return true;
        }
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
