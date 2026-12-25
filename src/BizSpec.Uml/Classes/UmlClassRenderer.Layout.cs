namespace BizSpec.Uml;

public sealed partial class UmlClassRenderer
{
    private static Prepared Prepare(UmlClassDiagram diagram, UmlClassRenderOptions options)
    {
        var packageNameById = diagram.Packages.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        var focus = options.FocusClassId is { } id ? diagram.Classes.FirstOrDefault(c => c.Id == id) : null;
        var primary = diagram.Classes;
        if (focus is not null)
        {
            var neighbors = new HashSet<string>(StringComparer.Ordinal) { focus.Id };
            foreach (var relation in diagram.Relationships)
            {
                if (relation.SourceId == focus.Id) neighbors.Add(relation.TargetId);
                else if (relation.TargetId == focus.Id) neighbors.Add(relation.SourceId);
            }
            primary = diagram.Classes.Where(c => neighbors.Contains(c.Id))
                .OrderBy(c => c.Id == focus.Id ? 0 : 1).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        }
        else if (!string.IsNullOrWhiteSpace(options.PackageFilter))
        {
            primary = diagram.Classes.Where(c => packageNameById.GetValueOrDefault(c.PackageId ?? "") == options.PackageFilter
                || c.PackageId == options.PackageFilter).ToList();
        }

        var included = new Dictionary<string, Node>(primary.Count, StringComparer.Ordinal);
        for (var i = 0; i < primary.Count; i++)
        {
            var classifier = primary[i];
            included.Add(classifier.Id, BuildNode(classifier, packageNameById.GetValueOrDefault(classifier.PackageId ?? "", options.DefaultPackageName ?? DefaultPackage), false, i));
        }

        if (focus is null && !string.IsNullOrWhiteSpace(options.PackageFilter))
        {
            var classesById = diagram.Classes.ToDictionary(c => c.Id, StringComparer.Ordinal);
            // Keep external classes in first-reference order, visiting the primary classes in diagram order.
            var externalByClass = diagram.Relationships
                .Where(r => included.ContainsKey(r.SourceId) != included.ContainsKey(r.TargetId))
                .ToLookup(r => included.ContainsKey(r.SourceId) ? r.SourceId : r.TargetId, StringComparer.Ordinal);
            var externalOrder = 1000;
            foreach (var classifier in primary)
            {
                foreach (var relationship in externalByClass[classifier.Id])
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
            var byPackage = included.Values.ToLookup(n => n.Class.PackageId, StringComparer.Ordinal);
            foreach (var package in diagram.Packages)
            {
                if (!byPackage.Contains(package.Id)) continue;
                var band = new Band { Name = package.Name, PackageId = package.Id, IsExternal = false };
                band.Nodes.AddRange(byPackage[package.Id]);
                bands.Add(band);
            }
            foreach (var node in included.Values)
            {
                if (node.Class.PackageId is { } packageId && packageNameById.ContainsKey(packageId)) continue;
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
            Options = options,
            Nodes = included.Values.OrderBy(n => n.Order).ToList(),
            Bands = bands,
            ManualEdges = options.Layout?.Edges.ToLookup(e => (e.From, e.To)),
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

        var rankEdges = new List<(string Parent, string Child)>();
        foreach (var relation in diagram.Relationships)
        {
            if (!included.TryGetValue(relation.TargetId, out var target)) continue;
            // Leave space for inheritance at the parent even if a child is outside this view.
            if (relation.Kind == UmlRelationshipKind.Generalization) prepared.InheritanceParents.Add(relation.TargetId);
            if (!included.TryGetValue(relation.SourceId, out var source)) continue;
            if (relation.Kind == UmlRelationshipKind.Generalization)
            {
                rankEdges.Add((relation.TargetId, relation.SourceId));
                if (options.Coordinates is { } coordinates && !coordinates.Edges.ContainsKey(relation.Id)) continue;
                if (IsHidden(prepared, relation)) continue;
                prepared.Generalizations.Add(relation);
            }
            else
            {
                prepared.Edges.Add(new Edge(source, target, relation, source.Class.PackageId != target.Class.PackageId));
                if (relation.Kind == UmlRelationshipKind.Association && relation.Ends.Any(e => e.Aggregation != UmlAggregationKind.None))
                    rankEdges.Add((relation.SourceId, relation.TargetId));
            }
        }

        if ((options.Layout is { Nodes.Count: > 0 }) || (options.Coordinates is { Shapes.Count: > 0 }))
            ApplyManualLayout(prepared, options.Layout, options.Coordinates);
        else
            ApplyAutomaticLayout(prepared, rankEdges);
        return prepared;
    }

    private static bool IsHidden(Prepared prepared, UmlClassRelationship relation)
    {
        if (prepared.ManualEdges is null) return false;
        foreach (var edge in prepared.ManualEdges[(relation.SourceId, relation.TargetId)])
            if (edge.Hide && (string.IsNullOrWhiteSpace(edge.Label) || edge.Label == relation.Name)) return true;
        return false;
    }

    private static void ExpandViewBoxForRoutes(Prepared prepared, List<RoutedEdge> routes)
    {
        var minX = prepared.ViewBoxX;
        var minY = prepared.ViewBoxY;
        var maxX = prepared.ViewBoxX + prepared.ViewBoxWidth;
        var maxY = prepared.ViewBoxY + prepared.ViewBoxHeight;

        foreach (var route in routes)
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

    private static void ApplyAutomaticLayout(Prepared prepared, List<(string Parent, string Child)> rankEdges)
    {
        const double bandPadX = 28;
        const double bandTopPad = 42;
        const double bandBottomPad = 28;
        const double columnGap = 34;
        const double rowGap = 68;
        const double bandGap = 58;
        const double sideChannel = 132;
        var gaps = new Dictionary<(string, string), double>();
        foreach (var edge in prepared.Edges)
        {
            var width = SvgHelper.EstimateTextWidth(BuildRelationshipLabel(edge.Relationship), 11.5);
            if (width <= 0) continue;
            var key = SvgHelper.MakeUndirectedPair(edge.From.Class.Id, edge.To.Class.Id);
            gaps[key] = Math.Max(gaps.GetValueOrDefault(key, columnGap), width + 36);
        }

        double GapBetween(Node a, Node b) =>
            gaps.GetValueOrDefault(SvgHelper.MakeUndirectedPair(a.Class.Id, b.Class.Id), columnGap);

        var maxBandWidth = 680.0;
        var rowsByBand = new Dictionary<Band, List<(List<Node> Nodes, double Width, double Height)>>();
        foreach (var band in prepared.Bands)
        {
            var rows = ComputeRows(band, rankEdges);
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
                for (var i = 0; i < row.Nodes.Count; i++)
                {
                    var node = row.Nodes[i];
                    node.X = x;
                    node.Y = y + (row.Height - node.Height) / 2;
                    if (i + 1 < row.Nodes.Count) x += node.Width + GapBetween(node, row.Nodes[i + 1]);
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

    private static List<List<Node>> ComputeRows(Band band, List<(string Parent, string Child)> rankEdges)
    {
        var byId = band.Nodes.ToDictionary(n => n.Class.Id, StringComparer.Ordinal);
        var childrenByParent = rankEdges.Where(e => byId.ContainsKey(e.Parent) && byId.ContainsKey(e.Child))
            .ToLookup(e => e.Parent, e => e.Child, StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new HashSet<string>(StringComparer.Ordinal);
        var dag = new List<(string Parent, string Child)>();
        void Visit(string id)
        {
            if (!visited.Add(id)) return;
            stack.Add(id);
            foreach (var child in childrenByParent[id])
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
}
