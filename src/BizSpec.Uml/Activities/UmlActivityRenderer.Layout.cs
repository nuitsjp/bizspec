namespace BizSpec.Uml;

public sealed partial class UmlActivityRenderer
{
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
