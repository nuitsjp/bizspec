namespace BizSpec.Bpmn;

internal static partial class BpmnLayoutEngine
{
    private static (double X, double Y) TopPort(VNode node, int count, Dictionary<string, int> slots)
    {
        var index = slots.GetValueOrDefault(node.Id);
        slots[node.Id] = index + 1;
        var offset = (index - (count - 1) / 2d) * Math.Min(26, node.W / (count + 1));
        var height = node.Kind switch
        {
            "xgw" or "fork" => node.H / 2 * (1 - 2 * Math.Abs(offset) / node.W),
            "task" => node.H / 2,
            _ => node.H / 2 * Math.Sqrt(1 - Math.Pow(2 * offset / node.W, 2)),
        };
        return (node.Cx + offset, node.Cy - height);
    }

    // Reserve pinned paths and straight-through lines first. Choose an unused side of a
    // gateway when a bend would run through another node or coincide with a different flow.
    private static void SeparateRoutes(Dictionary<string, VNode> nodes, List<RoutedEdge> forward,
        List<RoutedEdge> backward, BpmnPositions? positions)
    {
        var reserved = new List<Segment>();
        var candidates = new List<int>();
        foreach (var route in forward.Concat(backward))
        {
            if (positions?.Edges.GetValueOrDefault(route.Edge.TransitionId) is { Points.Count: > 0 } pin)
                Reserve(pin.Points.Select(p => (p[0], p[1])).ToList());
            else if (route.IsLoop || route.Points.Count == 2)
                Reserve(route.Points);
            else
                candidates.Add(route.TrackIndex);
        }

        foreach (var index in candidates)
        {
            var route = forward[index];
            var from = nodes[route.Edge.From];
            var to = nodes[route.Edge.To];
            var best = route;
            var bestScore = Score(route);
            if (bestScore > 0)
            {
                foreach (var option in Alternatives(route, from, to))
                {
                    var score = Score(option);
                    if (score >= bestScore) continue;
                    best = option;
                    bestScore = score;
                    if (score == 0) break;
                }
            }
            forward[index] = best;
            Reserve(best.Points);
        }

        void Reserve(List<(double X, double Y)> path)
        {
            for (var i = 1; i < path.Count; i++) reserved.Add(new(path[i - 1], path[i]));
        }

        int Score(RoutedEdge route)
        {
            var score = 0;
            for (var i = 1; i < route.Points.Count; i++)
            {
                var segment = new Segment(route.Points[i - 1], route.Points[i]);
                foreach (var n in nodes.Values)
                {
                    if (n.Id == route.Edge.From || n.Id == route.Edge.To) continue;
                    if (segment.Left < n.Cx + n.W / 2 + 2 && segment.Right > n.Cx - n.W / 2 - 2 &&
                        segment.Top < n.Cy + n.H / 2 + 2 && segment.Bottom > n.Cy - n.H / 2 - 2)
                        score += 100;
                }
                foreach (var other in reserved)
                    if (segment.Overlaps(other)) score += 10;
            }
            return score;
        }
    }

    private readonly record struct Segment((double X, double Y) A, (double X, double Y) B)
    {
        public double Left => Math.Min(A.X, B.X);
        public double Top => Math.Min(A.Y, B.Y);
        public double Right => Math.Max(A.X, B.X);
        public double Bottom => Math.Max(A.Y, B.Y);
        public bool Overlaps(Segment other) =>
            Left == Right && other.Left == other.Right && Math.Abs(Left - other.Left) < 4 &&
                Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top) > 3 ||
            Top == Bottom && other.Top == other.Bottom && Math.Abs(Top - other.Top) < 4 &&
                Math.Min(Right, other.Right) - Math.Max(Left, other.Left) > 3;
    }

    private static IEnumerable<RoutedEdge> Alternatives(RoutedEdge route, VNode from, VNode to)
    {
        var direction = Math.Sign(to.Cy - from.Cy);
        var x1 = from.Cx + from.W / 2;
        var x2 = to.Cx - to.W / 2 - 2;
        var y1 = from.Cy + direction * from.H / 2;
        var y2 = to.Cy - direction * (to.H / 2 + 2);
        if (x2 <= x1 || direction * (y2 - y1) < 12) yield break;

        yield return route with
        {
            Points = [(x1, from.Cy), (to.Cx, from.Cy), (to.Cx, y2)],
            LabelX = (x1 + to.Cx) / 2, LabelY = from.Cy - 14,
        };
        var midY = y2 - direction * Math.Min(32, Math.Abs(y2 - y1) / 2);
        yield return route with
        {
            Points = [(from.Cx, y1), (from.Cx, midY), (to.Cx, midY), (to.Cx, y2)],
            LabelX = (from.Cx + to.Cx) / 2, LabelY = midY - 14,
        };
        var midX = x1 + Math.Min(20, (x2 - x1) / 2);
        yield return route with
        {
            Points = [(x1, from.Cy), (midX, from.Cy), (midX, to.Cy), (x2, to.Cy)],
            LabelX = (midX + x2) / 2, LabelY = to.Cy - 14,
        };
    }
}
