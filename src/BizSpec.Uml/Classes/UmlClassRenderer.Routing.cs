namespace BizSpec.Uml;

public sealed partial class UmlClassRenderer
{
    private sealed class RoutedEdge
    {
        public required Edge Edge { get; init; }
        public required List<(double X, double Y)> Points { get; init; }
        public required string LabelText { get; init; }
        public required string LabelCss { get; init; }
        public required (double X, double Y) LabelPosition { get; init; }
        public bool RespectLabelPosition { get; init; }
    }

    private static List<RoutedEdge> RouteEdges(Prepared prepared)
    {
        var result = new List<RoutedEdge>(prepared.Edges.Count);
        if (prepared.Edges.Count == 0) return result;
        var pairs = new Dictionary<(string, string), (int Count, int Next)>();
        if (prepared.Options.Coordinates is null)
        {
            foreach (var edge in prepared.Edges)
            {
                var key = SvgHelper.MakeUndirectedPair(edge.From.Class.Id, edge.To.Class.Id);
                pairs[key] = (pairs.GetValueOrDefault(key).Count + 1, 0);
            }
        }
        var manual = prepared.ManualEdges;
        var used = new HashSet<UmlClassEdgeLayout>();
        var leftLane = 0;
        var rightLane = 0;
        var interBand = new Dictionary<int, int>();
        var bandIndex = prepared.Bands.SelectMany((band, i) => band.Nodes.Select(node => (node.Class.Id, i))).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var inheritanceParents = prepared.InheritanceParents;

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

            var key = SvgHelper.MakeUndirectedPair(edge.From.Class.Id, edge.To.Class.Id);
            var (count, idx) = pairs[key];
            pairs[key] = (count, idx + 1);
            var manualEdge = FindManualEdge(manual, edge, used);
            if (manualEdge?.Hide == true) continue;
            var offset = (idx - (count - 1) / 2.0) * 24;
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

    private static UmlClassEdgeLayout? FindManualEdge(ILookup<(string, string), UmlClassEdgeLayout>? layouts, Edge edge, HashSet<UmlClassEdgeLayout> used)
    {
        if (layouts is null) return null;
        foreach (var layout in layouts[(edge.From.Class.Id, edge.To.Class.Id)])
        {
            if (used.Contains(layout)) continue;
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
        for (var i = 1; i < points.Count; i++)
        {
            var x1 = Math.Min(points[i - 1].X, points[i].X);
            var x2 = Math.Max(points[i - 1].X, points[i].X);
            var y1 = Math.Min(points[i - 1].Y, points[i].Y);
            var y2 = Math.Max(points[i - 1].Y, points[i].Y);
            foreach (var node in prepared.Nodes)
            {
                if (node == edge.From || node == edge.To) continue;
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

    private static bool HasNodeBetweenHorizontal(Node a, Node b, List<Node> nodes) =>
        HasNodeBetween(a, b, nodes, Math.Min(a.Right, b.Right) + 2, Math.Max(a.X, b.X) - 2,
            Math.Min(a.Y, b.Y) + 4, Math.Max(a.Bottom, b.Bottom) - 4);

    private static bool HasNodeBetweenVertical(Node a, Node b, List<Node> nodes) =>
        HasNodeBetween(a, b, nodes, Math.Min(a.Cx, b.Cx) - 24, Math.Max(a.Cx, b.Cx) + 24,
            Math.Min(a.Bottom, b.Bottom) + 6, Math.Max(a.Y, b.Y) - 6);

    private static bool HasNodeBetween(Node a, Node b, List<Node> nodes, double left, double right, double top, double bottom)
    {
        foreach (var node in nodes)
            if (node != a && node != b && node.Right > left && node.X < right && node.Bottom > top && node.Y < bottom)
                return true;
        return false;
    }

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
        occupied.Add(Rect(cx, cy));
        return (cx, cy);

        (double X1, double Y1, double X2, double Y2) Rect(double tx, double ty) =>
            (tx - width / 2, ty - height / 2, tx + width / 2, ty + height / 2);

        bool TryPlace(double tx, double ty, out (double X, double Y) result)
        {
            result = default;
            var rect = Rect(tx, ty);
            if (rect.X1 < minX || rect.X2 > maxX || rect.Y1 < minY || rect.Y2 > maxY) return false;
            foreach (var other in occupied)
                if (SvgHelper.RectOverlaps(rect, other, 2)) return false;
            occupied.Add(rect);
            result = (tx, ty);
            return true;
        }
    }
}
