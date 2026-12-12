namespace BizSpec.Bpmn;

public static partial class BpmnAutoLayout
{
    private sealed partial class Builder
    {
        private (double Width, double Height) ArtifactSize(BpmnNode node)
        {
            var pin = view.Nodes.GetValueOrDefault(node.Id);
            var (w, h) = node.Kind switch
            {
                BpmnKind.Annotation => (180d, Math.Max(48d, 16 + SvgHelper.WrapText(node.Name, 12).Count * 16)),
                BpmnKind.DataStore => (50d, 44d),
                _ => (36d, 46d),
            };
            return (pin?.W ?? w, pin?.H ?? h);
        }

        private double ArtifactSpace(BpmnNode node) =>
            Math.Max(ArtifactSize(node).Width, node.IsData ? SvgHelper.LabelPillSize(node.DisplayName(elements)).Width : 0);

        private void PlaceArtifacts(List<BpmnNode> artifacts, BpmnBounds frame, double? top = null)
        {
            var x = frame.X + 24;
            foreach (var node in artifacts)
            {
                if (node.Kind == BpmnKind.Group)
                {
                    var group = Place(node.Id, new(frame.X + 6, frame.Y + 8, frame.Width - 12, frame.Height - 16));
                    Add(new(node.Id, group));
                    continue;
                }
                var (w, h) = ArtifactSize(node);
                var space = ArtifactSpace(node);
                var bounds = Place(node.Id, new(x + (space - w) / 2, top ?? frame.Bottom + 22, w, h));
                Add(new BpmnShape(node.Id, bounds) { Label = node.IsData ? ExternalLabel(node.DisplayName(elements), bounds) : null });
                x += space + 36;
            }
        }

        private string Visible(string id) => _collapsed.GetValueOrDefault(id) ?? id;

        private bool TryDrawConnection(BpmnFlow flow, int index, int count)
        {
            var pin = view.Edges.GetValueOrDefault(flow.Id);
            if (pin?.Points.Count > 0)
            {
                AddEdge(flow, pin.Points.Select(p => new BpmnPoint(p[0], p[1])).ToList());
                return true;
            }
            var from = Visible(flow.From);
            var to = Visible(flow.To);
            if (!_bounds.TryGetValue(from, out var a) || !_bounds.TryGetValue(to, out var b)) return false;
            var vertical = a.Bottom <= b.Y || b.Bottom <= a.Y;
            var points = new List<BpmnPoint>();
            var fraction = index / (count + 1d);
            if (vertical)
            {
                var x1 = a.Cx;
                var x2 = b.Cx;
                if (elements[from] is BpmnParticipant) x1 = Math.Clamp(x2, a.X, a.Right);
                if (elements[to] is BpmnParticipant) x2 = Math.Clamp(x1, b.X, b.Right);
                if (count > 1)
                {
                    var start = Math.Max(a.X, b.X);
                    var end = Math.Min(a.Right, b.Right);
                    if (end > start) x1 = x2 = start + (end - start) * fraction;
                    else
                    {
                        x1 = a.X + a.Width * fraction;
                        x2 = b.X + b.Width * fraction;
                    }
                }
                var y1 = a.Cy < b.Cy ? a.Bottom : a.Y;
                var y2 = a.Cy < b.Cy ? b.Y : b.Bottom;
                points.Add(new(x1, y1));
                if (x1 != x2)
                {
                    var middle = Math.Min(y1, y2) + Math.Abs(y1 - y2) * fraction;
                    points.Add(new(x1, middle));
                    points.Add(new(x2, middle));
                }
                points.Add(new(x2, y2));
            }
            else
            {
                var x1 = a.Cx < b.Cx ? a.Right : a.X;
                var x2 = a.Cx < b.Cx ? b.X : b.Right;
                var y1 = a.Y + a.Height * fraction;
                var y2 = b.Y + b.Height * fraction;
                points.Add(new(x1, y1));
                if (y1 != y2)
                {
                    var middle = Math.Min(x1, x2) + Math.Abs(x1 - x2) * fraction;
                    points.Add(new(middle, y1));
                    points.Add(new(middle, y2));
                }
                points.Add(new(x2, y2));
            }

            AddEdge(flow, points);
            return true;
        }

        private void AddEdge(BpmnFlow flow, List<BpmnPoint> points, BpmnPoint? labelPosition = null, bool loop = false)
        {
            // An association can end on another connector. Anchor it on the longest segment.
            var (a, b) = points.Zip(points.Skip(1)).MaxBy(p => Math.Abs(p.First.X - p.Second.X) + Math.Abs(p.First.Y - p.Second.Y));
            var middle = new BpmnBounds((a.X + b.X) / 2, (a.Y + b.Y) / 2, 0, 0);
            _bounds[flow.Id] = middle;
            var pin = view.Edges.GetValueOrDefault(flow.Id);
            var center = pin?.LabelPos is { } pos ? new BpmnPoint(pos[0], pos[1]) : labelPosition ?? new BpmnPoint(middle.X, middle.Y - 14);
            var label = flow.Name.Length > 0 ? flow.Name : flow.MessageRef is { } id ? elements[id].Name : "";
            _diagram.Edges.Add(new BpmnEdge(flow.Id, points)
            {
                SourceElement = _collapsed.GetValueOrDefault(flow.From),
                TargetElement = _collapsed.GetValueOrDefault(flow.To),
                LabelVisible = label.Length > 0,
                MessageVisibleKind = pin?.MessageVisibleKind,
                Label = label.Length == 0 ? null : LabelBounds(label, center.X, center.Y, pin?.LabelPos is not null),
                IsLoop = loop,
            });
        }
    }
}
