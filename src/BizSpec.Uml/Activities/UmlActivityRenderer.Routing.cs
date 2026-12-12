namespace BizSpec.Uml;

public sealed partial class UmlActivityRenderer
{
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
}
