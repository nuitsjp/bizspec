namespace BizSpec.Bpmn;

internal static partial class BpmnLayoutEngine
{
    internal sealed class VNode
    {
        public required string Id { get; init; }
        public required string Kind { get; init; }
        public string Label { get; init; } = "";
        public string ActorId { get; set; } = "";
        public int Col { get; set; }
        public int SubRow { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    internal sealed record VEdge(
        string From,
        string To,
        string Label,
        string TransitionId);

    internal sealed record RoutedEdge(
        VEdge Edge,
        bool IsLoop,
        List<(double X, double Y)> Points,
        double LabelX,
        double LabelY,
        int TrackIndex);

    internal const double HeaderWidth = 54;

    internal sealed record Lane(string ActorId, double Top, double Bottom);

    internal sealed record Diagram(
        double Width, double Height, List<Lane> Lanes,
        List<RoutedEdge> Forward, List<RoutedEdge> Backward);

    internal static Diagram Arrange(
        IEnumerable<string> actorIds,
        string defaultActor,
        Dictionary<string, VNode> vNodes,
        List<VEdge> vEdges,
        BpmnPositions? view,
        double headerWidth = HeaderWidth)
    {
        var laneOrder = actorIds.ToList();
        if (laneOrder.Count == 0) laneOrder.Add(defaultActor);

        // Cycle removal DFS + longest-path DAG columns
        var dag = DirectedFlowLayout.ComputeColumns(
            vNodes.Keys,
            id => vNodes[id].Kind == "start",
            id => vNodes[id].Kind == "end",
            vEdges,
            e => e.From,
            e => e.To,
            e => e.TransitionId);
        foreach (var (id, col) in dag.Columns) vNodes[id].Col = col;

        // Place end nodes to the right of all incoming predecessors so merging end flows stay forward
        var vIncoming = new Dictionary<string, List<VEdge>>(StringComparer.Ordinal);
        foreach (var e in vEdges)
        {
            if (!vIncoming.TryGetValue(e.To, out var list)) vIncoming[e.To] = list = [];
            list.Add(e);
        }
        foreach (var vn in vNodes.Values)
        {
            if (vn.Kind != "end" || !vIncoming.TryGetValue(vn.Id, out var ins)) continue;
            var maxPredCol = vn.Col - 1;
            foreach (var e in ins)
            {
                var fc = vNodes[e.From].Col;
                if (fc > maxPredCol) maxPredCol = fc;
            }
            vn.Col = Math.Max(vn.Col, maxPredCol + 1);
        }

        // Resolve (lane, col) collisions by assigning SubRow within the lane
        var nodesByLaneCol = new Dictionary<(string ActorId, int Col), List<VNode>>();
        var nodesByLane = new Dictionary<string, List<VNode>>(StringComparer.Ordinal);
        var maxCol = 0;
        foreach (var vn in vNodes.Values)
        {
            if (vn.Col > maxCol) maxCol = vn.Col;
            var key = (vn.ActorId, vn.Col);
            if (!nodesByLaneCol.TryGetValue(key, out var lcList)) nodesByLaneCol[key] = lcList = [];
            lcList.Add(vn);
            if (!nodesByLane.TryGetValue(vn.ActorId, out var lList)) nodesByLane[vn.ActorId] = lList = [];
            lList.Add(vn);
        }
        foreach (var list in nodesByLaneCol.Values)
        {
            list.Sort((a, b) =>
            {
                var c = (a.Kind == "end" ? 1 : 0).CompareTo(b.Kind == "end" ? 1 : 0);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a.Id, b.Id);
            });
            for (var i = 0; i < list.Count; i++) list[i].SubRow = i;
        }

        // Compute column X centers dynamically from node widths
        var colWidths = new double[maxCol + 1];
        for (var c = 0; c <= maxCol; c++) colWidths[c] = 40;
        var colHasNode = new bool[maxCol + 1];
        foreach (var vn in vNodes.Values)
        {
            var reqW = Math.Max(vn.W, vn.Kind != "task" ? SvgHelper.EstimateTextWidth(vn.Label, 11.5) + 12 : 0);
            if (!colHasNode[vn.Col] || reqW > colWidths[vn.Col])
            {
                colWidths[vn.Col] = reqW;
                colHasNode[vn.Col] = true;
            }
        }

        const double leftPad = 36;
        const double minColGap = 64;

        var colGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++) colGaps[c] = minColGap;
        foreach (var e in vEdges)
        {
            if (string.IsNullOrEmpty(e.Label)) continue;
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            if (t.Col == f.Col + 1)
            {
                var labelW = SvgHelper.EstimateTextWidth(e.Label, 11.5) + 30;
                if (labelW > colGaps[f.Col]) colGaps[f.Col] = labelW;
            }
        }

        var (colCenterX, curX) = DirectedFlowLayout.ComputeColumnCenters(headerWidth + leftPad, colWidths, colGaps);
        var totalW = curX + 44;

        BpmnPosition? Position(VNode n) => view?.Nodes.GetValueOrDefault(n.Id);

        foreach (var n in vNodes.Values)
        {
            var position = Position(n);
            n.Cx = position?.X + n.W / 2 ?? colCenterX[n.Col];
            if (position is not null)
                totalW = Math.Max(totalW, n.Cx + Math.Max(n.W, colWidths[n.Col]) / 2 + 44);
        }

        // Choose routes from the actual horizontal positions, including pinned nodes.
        var backwardEdges = new List<VEdge>();
        var forwardEdges = new List<VEdge>();
        foreach (var e in vEdges)
        {
            var from = vNodes[e.From];
            var to = vNodes[e.To];
            var pinned = Position(from) is not null || Position(to) is not null;
            var backward = pinned ? to.Cx + to.W / 2 < from.Cx - from.W / 2 || from == to : to.Col <= from.Col;
            if (backward) backwardEdges.Add(e);
            else forwardEdges.Add(e);
        }

        const double trackSpacing = 26;
        const double topPadBase = 14;
        var topTracksHeight = backwardEdges.Count > 0 ? backwardEdges.Count * trackSpacing + 14 : 0;

        // Compute lane Y coordinates
        const double lanePadTop = 26;
        const double lanePadBottom = 34;
        var lanes = new List<Lane>(laneOrder.Count);
        double curY = 2;

        for (var i = 0; i < laneOrder.Count; i++)
        {
            var actorId = laneOrder[i];
            var extraTop = i == 0 ? topTracksHeight : 0;
            var laneNodes = nodesByLane.GetValueOrDefault(actorId) ?? [];
            var maxSubRow = laneNodes.Count == 0 ? 0 : laneNodes.Max(n => n.SubRow);
            var maxNodeH = laneNodes.Count == 0 ? 0 : laneNodes.Max(n => n.H);
            var rowH = Math.Max(96.0, maxNodeH + 34.0);
            var laneH = lanePadTop + extraTop + (maxSubRow + 1) * rowH + lanePadBottom;
            foreach (var n in laneNodes)
            {
                if (Position(n)?.Y is { } top)
                {
                    n.Cy = top + n.H / 2;
                    laneH = Math.Max(laneH, top + n.H + lanePadBottom - curY);
                }
                else n.Cy = curY + lanePadTop + extraTop + n.SubRow * rowH + rowH / 2;
            }
            lanes.Add(new Lane(actorId, curY, curY + laneH));
            curY += laneH;
        }
        var totalH = curY + 4;

        // Pre-route forward edges
        var forwardPairGroups = new Dictionary<(string From, string To), List<VEdge>>();
        foreach (var e in forwardEdges)
        {
            var key = (e.From, e.To);
            if (!forwardPairGroups.TryGetValue(key, out var list)) forwardPairGroups[key] = list = [];
            list.Add(e);
        }
        var rowBypassCount = new Dictionary<(string ActorId, int SubRow), int>();
        var routedForward = new List<RoutedEdge>(forwardEdges.Count);
        for (var idx = 0; idx < forwardEdges.Count; idx++)
        {
            var e = forwardEdges[idx];
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            var pairGroup = forwardPairGroups[(e.From, e.To)];
            var pairIdx = pairGroup.IndexOf(e);
            var pairCount = pairGroup.Count;
            var yMultiOffset = pairCount > 1 ? (pairIdx - (pairCount - 1) / 2.0) * 18.0 : 0.0;

            var x1 = f.Cx + f.W / 2.0;
            var y1 = f.Cy + yMultiOffset;
            var x2 = t.Cx - t.W / 2.0 - 2;
            var y2 = t.Cy + yMultiOffset;

            List<(double X, double Y)> pts;
            double lx, ly;

            if (x2 <= x1 && Math.Abs(t.Cy - f.Cy) > (f.H + t.H) / 2)
            {
                var direction = Math.Sign(t.Cy - f.Cy);
                var exitY = f.Cy + direction * f.H / 2;
                var entryY = t.Cy - direction * (t.H / 2 + 2);
                var midY = (exitY + entryY) / 2;
                pts = [(f.Cx, exitY), (f.Cx, midY), (t.Cx, midY), (t.Cx, entryY)];
                lx = (f.Cx + t.Cx) / 2.0;
                ly = midY - 14;
            }
            else if (Math.Abs(f.Cy - t.Cy) < 1.0)
            {
                double maxObstacleH = 0;
                var hasObstacle = false;
                foreach (var n in vNodes.Values)
                {
                    if (n.Cx > f.Cx && n.Cx < t.Cx && Math.Abs(n.Cy - f.Cy) < Math.Max(f.H, n.H) / 2.0 + 4)
                    {
                        hasObstacle = true;
                        if (n.H > maxObstacleH) maxObstacleH = n.H;
                    }
                }
                if (hasObstacle)
                {
                    var key = (f.ActorId, f.SubRow);
                    var bIdx = rowBypassCount.GetValueOrDefault(key);
                    rowBypassCount[key] = bIdx + 1;
                    var maxH = Math.Max(Math.Max(f.H, t.H), maxObstacleH);
                    var bypassY = f.Cy + maxH / 2.0 + 20.0 + bIdx * 18.0;
                    var c1x = x1 + 14;
                    var c2x = x2 - 14;
                    pts = [(x1, f.Cy), (c1x, f.Cy), (c1x, bypassY), (c2x, bypassY), (c2x, t.Cy), (x2, t.Cy)];
                    lx = (c1x + c2x) / 2.0;
                    ly = bypassY - 11;
                }
                else
                {
                    pts = [(x1, y1), (x2, y2)];
                    lx = (x1 + x2) / 2.0;
                    ly = pairCount > 1 && pairIdx > 0 ? y1 + 14 : y1 - 14;
                }
            }
            else if (f.Kind == "xgw" || f.Kind == "fork")
            {
                var exitY = y2 > f.Cy ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
                pts = [(f.Cx, exitY), (f.Cx, y2), (x2, y2)];
                lx = (f.Cx + x2) / 2.0;
                ly = y2 - 14;
            }
            else
            {
                var midX = x1 + Math.Min(26, (x2 - x1) / 2.0) + pairIdx * 10;
                pts = [(x1, y1), (midX, y1), (midX, y2), (x2, y2)];
                lx = (midX + x2) / 2.0;
                ly = y2 - 14;
            }

            routedForward.Add(new RoutedEdge(e, IsLoop: false, pts, lx, ly, idx));
        }

        // Pre-route backward edges in O(B)
        var sources = backwardEdges.ToLookup(e => e.From);
        var targets = backwardEdges.ToLookup(e => e.To);
        var sourceSlots = new Dictionary<string, int>();
        var targetSlots = new Dictionary<string, int>();
        var routedBackward = new List<RoutedEdge>(backwardEdges.Count);
        for (var i = 0; i < backwardEdges.Count; i++)
        {
            var e = backwardEdges[i];
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            var trackY = topPadBase + 10 + i * trackSpacing;

            var (startX, startY) = TopPort(f, sources[e.From].Count(), sourceSlots);
            var (endX, endY) = TopPort(t, targets[e.To].Count(), targetSlots);
            endY = Math.Max(0, endY - 2);
            var pts = new List<(double X, double Y)> { (startX, startY), (startX, trackY), (endX, trackY), (endX, endY) };
            if (f == t)
            {
                startX = f.Cx + f.W / 2 + 24;
                endX = f.Cx;
                pts = [(f.Cx + f.W / 2, f.Cy), (startX, f.Cy), (startX, trackY), (endX, trackY), (endX, endY)];
            }
            routedBackward.Add(new RoutedEdge(e, IsLoop: true, pts, (startX + endX) / 2.0, trackY, i));
        }

        SeparateRoutes(vNodes, routedForward, routedBackward, view);
        if (view is not null)
        {
            ApplyRoutes(routedForward, view);
            ApplyRoutes(routedBackward, view);
            lanes[^1] = lanes[^1] with { Bottom = totalH - 4 };
        }
        return new Diagram(totalW, totalH, lanes, routedForward, routedBackward);

        void ApplyRoutes(List<RoutedEdge> routes, BpmnPositions layout)
        {
            for (var i = 0; i < routes.Count; i++)
            {
                var route = routes[i];
                if (layout.Edges.TryGetValue(route.Edge.TransitionId, out var edge))
                    routes[i] = route = WithCoordinates(route, edge);
                foreach (var (x, y) in route.Points)
                {
                    totalW = Math.Max(totalW, x + 16);
                    totalH = Math.Max(totalH, y + 16);
                }
                if (route.Edge.Label.Length == 0) continue;
                var rect = SvgHelper.LabelRect(route.LabelX, route.LabelY, route.Edge.Label);
                totalW = Math.Max(totalW, rect.X2 + 16);
                totalH = Math.Max(totalH, rect.Y2 + 16);
            }
        }
    }

    internal static RoutedEdge WithCoordinates(RoutedEdge route, BpmnEdgeLayout edge)
    {
        if (edge.Points.Count > 0)
        {
            var points = edge.Points.Select(p => (X: p[0], Y: p[1])).ToList();
            var (a, b) = points.Zip(points.Skip(1)).MaxBy(pair =>
                Math.Abs(pair.First.X - pair.Second.X) + Math.Abs(pair.First.Y - pair.Second.Y));
            route = route with { Points = points, LabelX = (a.X + b.X) / 2, LabelY = (a.Y + b.Y) / 2 - 14 };
        }
        return edge.LabelPos is { } label ? route with { LabelX = label[0], LabelY = label[1] } : route;
    }
}
