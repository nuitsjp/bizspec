using static BizSpec.Bpmn.BpmnLayoutEngine;

namespace BizSpec.Bpmn;

/// <summary>Produces BPMN DI. Pinned coordinates are relative to the plane, also inside a pool or subprocess.</summary>
public static partial class BpmnAutoLayout
{
    public static BpmnDocument CreateAll(BpmnModel model, Func<string, BpmnPositions?>? positions = null)
    {
        var elements = model.Elements().ToDictionary(e => e.Id);
        var pooled = model.Collaborations.SelectMany(c => c.Participants).Select(p => p.ProcessRef).ToHashSet();
        var roots = model.Collaborations.Cast<BpmnElement>()
            .Concat(model.Processes.Where(p => !pooled.Contains(p.Id))).ToList();
        var diagrams = new List<BpmnDiagram>();
        for (var i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            var diagram = new Builder(elements, positions?.Invoke(root.Id) ?? new()).Create(root);
            diagrams.Add(diagram);
            foreach (var shape in diagram.Shapes.Where(s => s.Expanded == false))
                if (elements[shape.Element] is BpmnNode { Body: not null } child && !roots.Contains(child))
                    roots.Add(child);
        }
        return new(model, diagrams);
    }

    public static BpmnDiagram Create(BpmnModel model, string root, BpmnPositions? positions = null)
    {
        var elements = model.Elements().ToDictionary(e => e.Id);
        return new Builder(elements, positions ?? new()).Create(elements[root]);
    }

    private sealed partial class Builder(Dictionary<string, BpmnElement> elements, BpmnPositions view)
    {
        private const double Heading = 27;
        private readonly Dictionary<string, BpmnBounds> _bounds = new();
        private readonly Dictionary<string, string> _collapsed = new();
        private readonly Dictionary<BpmnProcess, (double Width, double Height)> _sizes = new();
        private readonly List<BpmnFlow> _connections = [];
        private BpmnDiagram _diagram = null!;

        public BpmnDiagram Create(BpmnElement root)
        {
            var id = root.Id + "_diagram";
            while (elements.ContainsKey(id)) id += "_";
            _diagram = new() { Id = id, Root = root.Id, Name = root.Name };
            switch (root)
            {
                case BpmnProcess process: ArrangeProcess(process, null, 0, 0, measure: false); break;
                case BpmnNode { Body: { } body }: ArrangeProcess(body, null, 0, 0, measure: false); break;
                case BpmnCollaboration collaboration: ArrangePools(collaboration); break;
                default: throw new ArgumentException($"図を構成できない要素です。{root.Id}", nameof(root));
            }
            // Associations may point to other connectors, including ones declared later.
            var pending = _connections.GroupBy(f => SvgHelper.MakeUndirectedPair(Visible(f.From), Visible(f.To)))
                .SelectMany(g => g.Select((flow, index) => (Flow: flow, Index: index + 1, Count: g.Count()))).ToList();
            while (pending.Count > 0)
            {
                var drawn = pending.RemoveAll(c => TryDrawConnection(c.Flow, c.Index, c.Count));
                if (drawn == 0)
                    throw new InvalidDataException($"図「{root.Id}」で線「{pending[0].Flow.Id}」の接続先を配置できません。循環参照や別の図への参照を確認してください。");
            }
            return _diagram;
        }

        private void ArrangePools(BpmnCollaboration collaboration)
        {
            var y = 0d;
            foreach (var pool in collaboration.Participants)
            {
                var pin = view.Nodes.GetValueOrDefault(pool.Id);
                var x = pin?.X ?? 1;
                var top = pin?.Y ?? y + 2;
                if (pool.ProcessRef is { } process)
                    ArrangeProcess((BpmnProcess)elements[process], pool, x - 1, top - 2, measure: false);
                else
                    Add(new BpmnShape(pool.Id, Place(pool.Id, new(x, top, 460, 76))) { Horizontal = true });
                y = _bounds[pool.Id].Bottom + 64;
            }
            var span = _bounds.Count == 0 ? (Width: 360d, Height: 120d) : Extent();
            PlaceArtifacts(collaboration.Artifacts, new(Heading, 0, Math.Max(280, span.Width - Heading), span.Height));
            _connections.AddRange(collaboration.Flows);
        }

        private static IEnumerable<(BpmnLane Lane, int Depth)> Lanes(List<BpmnLane> lanes, int depth = 1)
        {
            foreach (var lane in lanes)
            {
                yield return (lane, depth);
                foreach (var child in Lanes(lane.Children, depth + 1)) yield return child;
            }
        }

        private (double Width, double Height) ArrangeProcess(BpmnProcess process, BpmnParticipant? pool, double x, double y, bool measure)
        {
            if (measure && _sizes.TryGetValue(process, out var size)) return size;
            var lanes = Lanes(process.Lanes).ToList();
            var leafIds = lanes.Where(l => l.Lane.Children.Count == 0).Select(l => l.Lane.Id).ToList();
            var first = leafIds.FirstOrDefault() ?? "";
            var header = (pool is null ? 0 : Heading) + (lanes.Count == 0 ? 0 : Heading * lanes.Max(l => l.Depth));
            var nodes = new Dictionary<string, VNode>();
            var pins = new BpmnPositions();
            var boundaries = process.Nodes.Where(n => n.Kind == BpmnKind.Boundary).ToDictionary(n => n.Id);
            var attached = boundaries.Values.ToLookup(n => n.AttachedTo!);
            var artifacts = process.Nodes.Where(n => n.IsData || n.IsArtifact).ToList();
            var main = process.Nodes.Where(n => !n.IsData && !n.IsArtifact && n.Kind != BpmnKind.Boundary).ToList();
            foreach (var node in main)
            {
                var pin = view.Nodes.GetValueOrDefault(node.Id);
                var (w, h) = NodeSize(node);
                var lane = node.Lane is { } laneId ? (BpmnLane)elements[laneId] : null;
                while (lane?.Children.Count > 0) lane = lane.Children[0];
                nodes[node.Id] = new()
                {
                    Id = node.Id, ActorId = lane?.Id ?? first, Label = node.Name,
                    Kind = node.Kind switch
                    {
                        BpmnKind.Start => "start", BpmnKind.End => "end",
                        _ when node.IsGateway => "xgw", _ when node.IsActivity => "task", _ => "event",
                    },
                    W = pin?.W ?? Math.Max(w, attached[node.Id].Count() * 48 + 12),
                    H = pin?.H ?? h,
                };
                if (pin?.X is not null) pins.Nodes[node.Id] = new() { X = pin.X - x, Y = pin.Y - y };
            }
            var edges = new List<VEdge>();
            foreach (var flow in process.Flows.Where(f => f.Kind == BpmnFlowKind.Sequence))
            {
                var from = boundaries.TryGetValue(flow.From, out var boundary) ? boundary.AttachedTo! : flow.From;
                edges.Add(new(from, flow.To, flow.Name, flow.Id));
                if (view.Edges.TryGetValue(flow.Id, out var edge))
                    pins.Edges[flow.Id] = new()
                    {
                        Points = edge.Points.Select(p => new List<double> { p[0] - x, p[1] - y }).ToList(),
                        LabelPos = edge.LabelPos is { } label ? [label[0] - x, label[1] - y] : null,
                    };
            }
            var layout = Arrange(leafIds, first, nodes, edges, pins, header);
            var width = Math.Max(140, layout.Width);
            var height = layout.Height;
            var items = artifacts.Where(n => n.Kind != BpmnKind.Group).ToList();
            if (items.Count > 0)
            {
                width = Math.Max(width, header + 36 + items.Sum(n => ArtifactSpace(n) + 36));
                height += items.Max(n => ArtifactSize(n).Height) + 60;
            }
            foreach (var item in items)
            {
                if (view.Nodes.GetValueOrDefault(item.Id) is not { X: { } px, Y: { } py }) continue;
                var (w, h) = ArtifactSize(item);
                width = Math.Max(width, px - x + w + 16);
                height = Math.Max(height, py - y + h + 32);
            }

            if (measure) return _sizes[process] = (width, height);
            var frame = new BpmnBounds(x + 1, y + 2, width - 2, height - 6);
            if (pool is not null)
            {
                frame = Place(pool.Id, frame);
                Add(new BpmnShape(pool.Id, frame) { Horizontal = true });
            }
            if (lanes.Count > 0)
            {
                var rows = layout.Lanes.ToDictionary(l => l.ActorId);
                rows[leafIds[^1]] = rows[leafIds[^1]] with { Bottom = frame.Bottom - y };
                foreach (var (lane, depth) in lanes)
                {
                    var leaves = Lanes([lane]).Where(l => l.Lane.Children.Count == 0).ToList();
                    var top = rows[leaves[0].Lane.Id].Top;
                    var bottom = rows[leaves[^1].Lane.Id].Bottom;
                    var left = x + (pool is null ? 1 : Heading) + Heading * (depth - 1);
                    var bounds = Place(lane.Id, new(left, top + y, frame.Right - left, bottom - top));
                    Add(new BpmnShape(lane.Id, bounds) { Horizontal = true });
                }
            }

            foreach (var node in main)
            {
                var box = nodes[node.Id];
                var bounds = new BpmnBounds(x + box.Cx - box.W / 2, y + box.Cy - box.H / 2, box.W, box.H);
                bool? expanded = node.Kind == BpmnKind.SubProcess ? Expanded(node) : null;
                Add(new BpmnShape(node.Id, bounds)
                {
                    Expanded = expanded, MarkerVisible = node.Kind == BpmnKind.Exclusive ? true : null,
                    Label = node.IsActivity ? null : ExternalLabel(node.Name, bounds),
                });
                if (expanded == true && node.Body is not null)
                    ArrangeProcess(node.Body, null, bounds.X + 8, bounds.Y + 28, measure: false);
                else if (expanded == false && node.Body is not null)
                    HideContents(node.Body, node.Id);

                var count = attached[node.Id].Count();
                var index = 0;
                foreach (var boundary in attached[node.Id])
                {
                    var cx = bounds.X + (++index * bounds.Width / (count + 1));
                    var eventBounds = Place(boundary.Id, new(cx - 15, bounds.Bottom - 15, 30, 30));
                    Add(new BpmnShape(boundary.Id, eventBounds) { Label = ExternalLabel(boundary.Name, eventBounds) });
                }
            }

            PlaceArtifacts(artifacts, new(x + header, frame.Y, frame.Width - header, frame.Height), y + layout.Height + 4);
            foreach (var route in layout.Forward.Concat(layout.Backward))
            {
                var flow = (BpmnFlow)elements[route.Edge.TransitionId];
                if (boundaries.ContainsKey(flow.From) && view.Edges.GetValueOrDefault(flow.Id)?.Points.Count is not > 0)
                {
                    _connections.Add(flow);
                    continue;
                }
                var waypoints = route.Points.Select(p => new BpmnPoint(p.X + x, p.Y + y)).ToList();
                AddEdge(flow, waypoints, new BpmnPoint(route.LabelX + x, route.LabelY + y), route.IsLoop);
            }
            _connections.AddRange(process.Flows.Where(f => f.Kind != BpmnFlowKind.Sequence));
            return (frame.Width, frame.Height);
        }

        private bool Expanded(BpmnNode node) => view.Nodes.GetValueOrDefault(node.Id)?.Expanded ?? node.Body is not null;

        private void HideContents(BpmnProcess body, string visible)
        {
            foreach (var node in body.Nodes)
            {
                _collapsed[node.Id] = visible;
                if (node.Body is not null) HideContents(node.Body, visible);
            }
        }

        private (double Width, double Height) NodeSize(BpmnNode node)
        {
            if (node.IsGateway) return node.Kind == BpmnKind.EventBased ? (48, 48) : (36, 36);
            if (node.IsEvent) return node.Event is BpmnEvent.None or BpmnEvent.Terminate ? (24, 24) : (36, 36);
            if (node.Body is not null && Expanded(node))
            {
                var (w, h) = ArrangeProcess(node.Body, null, 0, 0, measure: true);
                return (w + 16, h + 48);
            }
            var lines = SvgHelper.WrapText(node.Name, 11);
            var textWidth = lines.Max(line => SvgHelper.EstimateTextWidth(line, 12.5));
            var marker = node.Loop != BpmnLoop.None || node.Kind == BpmnKind.SubProcess ||
                node.CalledElement is { } called && elements.GetValueOrDefault(called) is not BpmnGlobalTask;
            return (Math.Clamp(textWidth + 28, 144, 340), Math.Max(56, 26 + lines.Count * 16 + 12) + (marker ? 14 : 0));
        }

        private BpmnBounds Place(string id, BpmnBounds auto) =>
            view.Nodes.GetValueOrDefault(id) is { } p ? new(p.X ?? auto.X, p.Y ?? auto.Y, p.W ?? auto.Width, p.H ?? auto.Height) : auto;

        private void Add(BpmnShape shape)
        {
            var element = elements[shape.Element];
            if (view.Nodes.GetValueOrDefault(element.Id) is { } pin)
            {
                if (pin.MarkerVisible is not null) shape = shape with { MarkerVisible = pin.MarkerVisible };
                if (pin.LabelPos is { } pos)
                {
                    var name = element is BpmnNode node ? node.DisplayName(elements) : element.Name;
                    shape = shape with { Label = LabelBounds(name, pos[0], pos[1], pinned: true) };
                }
            }
            var label = shape.Label is not null || element is BpmnNode { Kind: BpmnKind.Group } ||
                element is not BpmnNode { Kind: BpmnKind.Annotation } && element.Name.Length > 0;
            _diagram.Shapes.Add(shape with { LabelVisible = label });
            _bounds[shape.Element] = shape.Bounds;
        }

        private (double Width, double Height) Extent() =>
            (_bounds.Values.Max(b => b.Right), _bounds.Values.Max(b => b.Bottom));

        private static BpmnBounds? ExternalLabel(string label, BpmnBounds box) =>
            string.IsNullOrWhiteSpace(label) ? null : LabelBounds(label, box.Cx, box.Bottom + 14);

        private static BpmnBounds LabelBounds(string label, double cx, double cy, bool pinned = false)
        {
            var (width, height) = SvgHelper.LabelPillSize(label);
            var x = cx - width / 2;
            var y = cy - height / 2;
            return new(pinned ? x : Math.Max(0, x), pinned ? y : Math.Max(0, y), width, height);
        }
    }
}
