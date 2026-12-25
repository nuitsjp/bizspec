using System.Text;
using System.Text.Json;
using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Bpmn;

public sealed record BpmnLink(string Target, string Title);
public sealed record BpmnEdgeStyle(string? Key, bool Uncovered, IReadOnlyList<string>? RelatedKeys = null);

/// <summary>Prepares fixed geometry once, then renders any number of highlighted paths.</summary>
public sealed partial class BpmnRenderer
{
    private readonly string _id;
    private readonly string _name;
    private readonly string _viewBox;
    private readonly string _frames;
    private readonly string _shapes;
    private readonly List<Line> _lines = [];

    private sealed record Line(BpmnFlow Flow, BpmnEdge Edge, string Label, bool Default, bool Conditional, BpmnEdgeStyle? Style)
    {
        // シナリオごとに強調する線を切り替えても、経路、検索用のキー、ラベルの位置は変わらない。
        public string PathData { get; } = BuildPolylineData(Edge.Points.Select(p => (p.X, p.Y)).ToArray());
        public string KeyAttribute { get; } = FormatKeys(Style);
        public BpmnBounds? LabelBounds { get; } = Label.Length == 0 ? null : Edge.Label ?? EdgeLabel(Edge, Label);

        private static string FormatKeys(BpmnEdgeStyle? style)
        {
            var keys = style?.RelatedKeys ?? (style?.Key is { } key ? [key] : null);
            return keys is null ? "" : $" data-flow-keys=\"{Esc(JsonSerializer.Serialize(keys))}\"";
        }

        public bool Highlighted(IReadOnlySet<string> keys) =>
            Style?.RelatedKeys?.Any(keys.Contains) ?? keys.Contains(Style?.Key ?? Flow.Id);
    }

    public BpmnRenderer(BpmnModel model, BpmnDiagram diagram,
        IReadOnlyDictionary<string, BpmnLink>? links = null,
        IReadOnlyDictionary<string, BpmnEdgeStyle>? styles = null)
    {
        var elements = model.Elements().ToDictionary(e => e.Id);
        _id = diagram.Id;
        _name = diagram.Name.Length > 0 ? diagram.Name : elements[diagram.Root].Name;
        var frames = new StringBuilder();
        var shapes = new StringBuilder();
        var left = 0d;
        var top = 0d;
        var right = 1d;
        var bottom = 1d;
        void Include(BpmnBounds rect, double padding)
        {
            left = Math.Min(left, rect.X - padding);
            top = Math.Min(top, rect.Y - padding);
            right = Math.Max(right, rect.Right + padding);
            bottom = Math.Max(bottom, rect.Bottom + padding);
        }

        // Pools, parent lanes and expanded subprocesses must precede their contents regardless of XML order.
        foreach (var shape in diagram.Shapes.OrderBy(s => Layer(elements[s.Element], s))
                     .ThenByDescending(s => s.Bounds.Width * s.Bounds.Height)
                     .ThenByDescending(s => s.Bounds.Y)) // Keep labels under stacked data objects in the foreground.
        {
            var element = elements[shape.Element];
            var target = Layer(element, shape) <= 3 ? frames : shapes;
            Include(shape.Bounds, 3);
            if (shape.Label is { } label) Include(label, 3);
            target.Append($"<g data-bpmn-id=\"{Esc(element.Id)}\">");
            if (element.Documentation is { Length: > 0 } doc) target.Append($"<title>{Esc(doc)}</title>");
            if (element is BpmnNode node)
            {
                var text = node.DisplayName(elements);
                if (!shape.LabelVisible && node.Kind != BpmnKind.Annotation) text = "";
                DrawNode(target, node, shape, text, links?.GetValueOrDefault(node.Id), elements);
                if (shape.Label is null && text.Length != 0 && (node.IsEvent || node.IsGateway || node.IsData))
                    Include(LabelAt(text, shape.Bounds.Cx, shape.Bounds.Bottom + 14), 3);
            }
            else DrawSwimlane(target, element, shape);
            target.Append("</g>");
        }
        _frames = frames.ToString();
        _shapes = shapes.ToString();

        foreach (var edge in diagram.Edges)
        {
            var flow = (BpmnFlow)elements[edge.Element];
            var label = !edge.LabelVisible ? "" : flow.Name.Length > 0 ? flow.Name : flow.MessageRef is { } id ? elements[id].Name : "";
            var source = elements[flow.From] as BpmnNode;
            var line = new Line(flow, edge, label, source?.DefaultFlow == flow.Id,
                source?.IsActivity == true && flow.Condition is not null, styles?.GetValueOrDefault(flow.Id));
            _lines.Add(line);
            foreach (var point in edge.Points) Include(new(point.X, point.Y, 0, 0), 10);
            if (line.LabelBounds is { } bounds) Include(bounds, 4);
        }
        _viewBox = $"{F(left)} {F(top)} {F(right - left)} {F(bottom - top)}";
    }

    private static int Layer(BpmnElement e, BpmnShape shape) => e switch
    {
        BpmnParticipant => 0, BpmnLane => 1,
        BpmnNode { Kind: BpmnKind.SubProcess or BpmnKind.CallActivity } when shape.Expanded == true => 2,
        BpmnNode { Kind: BpmnKind.Group } => 3, BpmnNode { Kind: BpmnKind.Boundary } => 5, _ => 4,
    };

    public string Render(IReadOnlySet<string>? highlight = null) =>
        RenderCore(_name, highlight, null, sharedMarkers: false, standalone: true);

    public string RenderInline(string title, IReadOnlySet<string>? highlight = null, string? markerSuffix = null, bool useSharedMarkers = false) =>
        RenderCore(title, highlight, markerSuffix, useSharedMarkers, standalone: false);

    private string RenderCore(string title, IReadOnlySet<string>? highlight, string? suffix, bool sharedMarkers, bool standalone)
    {
        var sb = new StringBuilder(_frames.Length + _shapes.Length + 512);
        var marker = sharedMarkers ? SharedBpmnMarker : "fa-" + SanitizeId(_id) + (suffix is null ? "" : "__" + SanitizeId(suffix));
        var ns = standalone ? " xmlns=\"http://www.w3.org/2000/svg\"" : "";
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"{_viewBox}\" role=\"img\" aria-label=\"{Esc(title)}\" data-bpmn=\"{Esc(_id)}\"{ns}>");
        if (standalone) sb.Append(StandaloneStyles);
        if (!sharedMarkers)
        {
            sb.Append("<defs>");
            AppendFilledArrowMarker(sb, marker, "fa");
            AppendFilledArrowMarker(sb, marker + "-hi", "fa-hi");
            AppendFilledArrowMarker(sb, marker + "-unc", "fa-unc");
            sb.Append("</defs>");
        }

        sb.Append(_frames);
        var labels = new StringBuilder();
        IEnumerable<Line> ordered = highlight is null ? _lines : _lines.OrderBy(l => l.Highlighted(highlight));
        foreach (var line in ordered)
        {
            var hi = highlight is not null && line.Highlighted(highlight);
            var dim = highlight is not null && !hi;
            var uncovered = line.Style?.Uncovered == true;
            var coverage = uncovered ? "uncovered" : line.Style?.Key is null ? null : "covered";
            var edge = line.Edge;
            var flow = line.Flow;
            var keyAttribute = line.KeyAttribute;
            sb.Append($"<g data-bpmn-id=\"{Esc(flow.Id)}\"{keyAttribute}>");
            if (flow.Documentation is { Length: > 0 } doc) sb.Append($"<title>{Esc(doc)}</title>");
            if (flow.Kind == BpmnFlowKind.Sequence)
            {
                var cls = edge.IsLoop ? "fl fl-loop" : "fl";
                if (uncovered && !hi) cls += " fl-uncovered";
                cls += hi ? " is-highlighted" : dim ? " is-dimmed" : "";
                var arrow = hi ? marker + "-hi" : uncovered ? marker + "-unc" : marker;
                sb.Append(PolylinePath(line.PathData, cls, arrow, line.Style?.Key, coverage));
                if (line.Default)
                    sb.Append($"<path transform=\"{At(edge.Points[0], edge.Points[1])}\" class=\"fg\" d=\"M-14 -6 L-9 6\"/>");
                else if (line.Conditional)
                    sb.Append($"<path transform=\"{At(edge.Points[0], edge.Points[1])}\" fill=\"white\" stroke=\"#1e293b\" stroke-width=\"1.5\" d=\"M0 0 L-7 -5 L-14 0 L-7 5 Z\"/>");
                if (uncovered && !hi)
                {
                    labels.Append($"<g{keyAttribute}>");
                    DrawBadge(labels, edge, dim);
                    labels.Append("</g>");
                }
            }
            else DrawConnector(sb, line);
            sb.Append("</g>");
            if (line.LabelBounds is not { } pos) continue;
            labels.Append($"<g{keyAttribute}>");
            var labelClass = (edge.IsLoop ? "ft ft-loop" : "ft") + (hi ? " ft-hi" : dim ? " is-dimmed" : "");
            if (line.Label.Contains('\n') || EstimateTextWidth(line.Label, 11.5) > pos.Width)
            {
                var attr = coverage is null ? "" : $" data-coverage=\"{coverage}\"";
                labels.Append($"<g class=\"pill\"{attr}><rect {Box(pos)} rx=\"4\"/>");
                DrawLabel(labels, line.Label, pos, labelClass);
                labels.Append("</g>");
            }
            else labels.Append(LabelPill(pos.Cx, pos.Cy, line.Label, labelClass, coverage));
            labels.Append("</g>");
        }
        return sb.Append(_shapes).Append(labels).Append("</svg>").ToString();
    }

    // Respect hard line breaks and DI label bounds. An editor may supply a very narrow
    // single-line label, in which case SVG textLength keeps it inside that box.
    private static void DrawLabel(StringBuilder sb, string text, BpmnBounds box, string css, double maxHeight = double.PositiveInfinity)
    {
        var font = css is "fn" or "ll" ? 12.5 : 11.5;
        var paragraphs = text.ReplaceLineEndings("\n").Split('\n');
        var rows = Math.Max(1, Math.Floor(box.Height / font));
        var width = Math.Max(1, Math.Ceiling(box.Width / font));
        var lines = new List<string>();
        foreach (var part in paragraphs)
        {
            if (rows == 1 || EstimateTextWidth(part, font) <= box.Width)
                lines.Add(part);
            else
            {
                var units = Math.Max(width, Math.Ceiling(EstimateTextWidth(part, 1) / rows));
                lines.AddRange(WrapText(part, (int)units).Select(line => line.Trim()).Where(line => line.Length > 0));
            }
        }
        if (lines.Count == 0) return;
        var step = Math.Min(16, Math.Min(box.Height, maxHeight) / lines.Count);
        var size = Math.Min(font, step * .91);
        var style = size < font ? $" style=\"font-size:{F(size)}px\"" : "";
        var halo = css == "fs" ? " paint-order=\"stroke\" stroke=\"white\" stroke-width=\"2.5\"" : "";
        var y = box.Cy - (lines.Count - 1) * step / 2 + Math.Min(css == "fn" ? 4.5 : 4, size * .37);
        foreach (var line in lines)
        {
            var fit = EstimateTextWidth(line, size) > box.Width
                ? $" textLength=\"{F(box.Width)}\" lengthAdjust=\"spacingAndGlyphs\"" : "";
            sb.Append($"<text class=\"{css}\" x=\"{F(box.Cx)}\" y=\"{F(y)}\" text-anchor=\"middle\"{style}{fit}{halo}>{Esc(line)}</text>");
            y += step;
        }
    }

    private static void DrawConnector(StringBuilder sb, Line line)
    {
        var points = line.Edge.Points;
        var flow = line.Flow;
        var message = flow.Kind == BpmnFlowKind.Message;
        var path = line.PathData;
        var dash = message ? "9 6" : "1 5";
        sb.Append($"<path d=\"{path}\" fill=\"none\" stroke=\"#1e293b\" stroke-width=\"1.6\" stroke-dasharray=\"{dash}\" stroke-linecap=\"round\"/>");
        if (message)
        {
            sb.Append($"<circle class=\"fb\" transform=\"{At(points[0], points[1])}\" cx=\"-4\" cy=\"0\" r=\"4\"/>");
            sb.Append($"<path class=\"fb\" transform=\"{At(points[^1], points[^2])}\" d=\"M0 0 L-12 -5 L-12 5 Z\"/>");
            if (line.Edge.MessageVisibleKind is { } decoration)
            {
                var center = Midpoint(points);
                sb.Append($"<g transform=\"translate({F(center.X)} {F(center.Y)}) scale(1.3)\" stroke=\"#1e293b\" fill=\"white\">");
                sb.Append(Envelope(decoration == BpmnMessageVisibleKind.NonInitiating)).Append("</g>");
            }
        }
        else
        {
            if (flow.Kind == BpmnFlowKind.DataAssociation || flow.Direction != BpmnDirection.None)
                sb.Append($"<path class=\"fg\" transform=\"{At(points[^1], points[^2])}\" d=\"M-9 -5 L0 0 L-9 5\"/>");
            if (flow.Direction == BpmnDirection.Both)
                sb.Append($"<path class=\"fg\" transform=\"{At(points[0], points[1])}\" d=\"M-9 -5 L0 0 L-9 5\"/>");
        }
    }

    private static string At(BpmnPoint p, BpmnPoint previous) =>
        $"translate({F(p.X)} {F(p.Y)}) rotate({F(Math.Atan2(p.Y - previous.Y, p.X - previous.X) * 180 / Math.PI)})";

    private static BpmnPoint Midpoint(IReadOnlyList<BpmnPoint> points)
    {
        var lengths = points.Zip(points.Skip(1), (a, b) => double.Hypot(b.X - a.X, b.Y - a.Y)).ToArray();
        var remaining = lengths.Sum() / 2;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] > 0 && remaining <= lengths[i])
            {
                var a = points[i];
                var b = points[i + 1];
                var fraction = remaining / lengths[i];
                return new(a.X + (b.X - a.X) * fraction, a.Y + (b.Y - a.Y) * fraction);
            }
            remaining -= lengths[i];
        }
        return points[0];
    }

    private static void DrawBadge(StringBuilder sb, BpmnEdge edge, bool dim)
    {
        var (a, b) = LongestSegment(edge);
        var x = a.X + (b.X - a.X) * .34;
        var y = a.Y + (b.Y - a.Y) * .34;
        sb.Append($"<g transform=\"translate({F(x)} {F(y)})\" data-coverage=\"uncovered\" opacity=\"{(dim ? "0.18" : "1")}\"><title>未確認の遷移</title>");
        sb.Append("<circle r=\"7\" fill=\"#b45309\" stroke=\"white\"/><text y=\"4\" text-anchor=\"middle\" font-size=\"11\" font-weight=\"bold\" fill=\"white\">!</text></g>");
    }

    private static (BpmnPoint, BpmnPoint) LongestSegment(BpmnEdge edge) =>
        edge.Points.Zip(edge.Points.Skip(1)).MaxBy(p => Math.Abs(p.First.X - p.Second.X) + Math.Abs(p.First.Y - p.Second.Y));

    private static BpmnBounds EdgeLabel(BpmnEdge edge, string text)
    {
        var (a, b) = LongestSegment(edge);
        return LabelAt(text, (a.X + b.X) / 2, (a.Y + b.Y) / 2 - 14);
    }

    private static BpmnBounds LabelAt(string text, double cx, double cy)
    {
        var (width, height) = LabelPillSize(text);
        return new(cx - width / 2, cy - height / 2, width, height);
    }

    private const string StandaloneStyles = """
        <style>
        text{font:12px sans-serif;fill:#1e293b}.pl,.fb,.fe{fill:white;stroke:#1e293b;stroke-width:1.6}
        .pl{stroke:#64748b;stroke-width:1.3}.fe{stroke-width:3}.call-activity{stroke-width:2.8}
        .fg,.fl{stroke:#1e293b;stroke-width:1.7;fill:none}.fk,.fa{fill:#1e293b}
        .fn,.ll{font-weight:600}.ft,.fs{font-size:11.5px}.fy{font-size:10.5px;fill:#64748b}
        .pill rect{fill:#fff;fill-opacity:.94}.fa-hi,.ft-hi{fill:#2563eb}.is-highlighted{stroke:#2563eb;stroke-width:3}
        .is-dimmed{opacity:.18}.fa-unc{fill:#b45309}.fl-uncovered{stroke:#b45309;stroke-width:2.4}
        </style>
        """;
}
