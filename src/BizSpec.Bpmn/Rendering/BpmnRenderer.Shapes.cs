using System.Text;
using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Bpmn;

public sealed partial class BpmnRenderer
{
    private static string Box(BpmnBounds b) =>
        $"x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(b.Height)}\"";

    private static void DrawSwimlane(StringBuilder sb, BpmnElement element, BpmnShape shape)
    {
        var b = shape.Bounds;
        var horizontal = shape.Horizontal != false;
        var blackBox = element is BpmnParticipant { ProcessRef: null };
        var heading = element is BpmnParticipant ? 26 : 27;
        sb.Append($"<rect class=\"pl\" {Box(b)}/>");
        if (element is BpmnParticipant && !blackBox)
        {
            var line = horizontal
                ? $"M{F(b.X + heading)} {F(b.Y)} V{F(b.Bottom)}"
                : $"M{F(b.X)} {F(b.Y + heading)} H{F(b.Right)}";
            sb.Append($"<path class=\"pl\" d=\"{line}\"/>");
        }
        if (!shape.LabelVisible || element.Name.Length == 0) return;
        if (shape.Label is { } label)
        {
            if (horizontal && !blackBox && label.Height > label.Width)
            {
                sb.Append($"<g transform=\"translate({F(label.Cx)} {F(label.Cy)}) rotate(-90)\">");
                DrawLabel(sb, element.Name, new(-label.Height / 2, -label.Width / 2, label.Height, label.Width), "ll");
                sb.Append("</g>");
            }
            else DrawLabel(sb, element.Name, label, "ll");
        }
        else
        {
            var cx = !blackBox && horizontal ? b.X + heading / 2d : b.Cx;
            var cy = !blackBox && !horizontal ? b.Y + heading / 2d : b.Cy;
            var angle = !blackBox && horizontal ? -90 : 0;
            var available = (angle == -90 ? b.Height : b.Width) - 10;
            var fit = EstimateTextWidth(element.Name, 13) > available && available > 0
                ? $" textLength=\"{F(available)}\" lengthAdjust=\"spacingAndGlyphs\"" : "";
            sb.Append($"<text class=\"ll\" transform=\"translate({F(cx)} {F(cy)}) rotate({angle})\" y=\"4\" text-anchor=\"middle\"{fit}>{Esc(element.Name)}</text>");
        }
    }

    private static void DrawNode(StringBuilder sb, BpmnNode node, BpmnShape shape, string name, BpmnLink? link,
        IReadOnlyDictionary<string, BpmnElement> elements)
    {
        var box = shape.Bounds;
        if (node.IsActivity)
        {
            var global = node.CalledElement is { } called ? elements.GetValueOrDefault(called) as BpmnGlobalTask : null;
            DrawActivity(sb, node, shape, link, global);
            return;
        }
        if (node.IsGateway) DrawGateway(sb, node, shape);
        else if (node.IsEvent) DrawEvent(sb, node, shape);
        else if (node.IsData)
        {
            var collection = node.IsCollection || node.Kind == BpmnKind.DataObjectReference &&
                node.Reference is { } id && elements[id] is BpmnNode { IsCollection: true };
            DrawData(sb, node, box, collection);
        }
        else if (node.Kind == BpmnKind.Group)
        {
            sb.Append($"<rect {Box(box)} rx=\"9\" fill=\"none\" stroke=\"#475569\" stroke-width=\"1.6\" stroke-dasharray=\"10 4 2 4\"/>");
            sb.Append($"<text class=\"ft\" x=\"{F(shape.Label?.Cx ?? box.Cx)}\" y=\"{F(shape.Label?.Cy + 4 ?? box.Y + 14)}\" text-anchor=\"middle\">{Esc(name)}</text>");
            return;
        }
        else
        {
            sb.Append($"<path class=\"fg\" d=\"M{F(box.X + 10)} {F(box.Y)} H{F(box.X)} V{F(box.Bottom)} H{F(box.X + 10)}\"/>");
            if (shape.Label is { } textBounds)
            {
                DrawLabel(sb, name, textBounds, "ft");
                return;
            }
            var y = box.Y + 16;
            foreach (var line in name.Split('\n').SelectMany(t => WrapText(t.TrimEnd('\r'), Math.Max(1, (int)((box.Width - 16) / 12.5)))))
            {
                sb.Append($"<text class=\"ft\" x=\"{F(box.X + 10)}\" y=\"{F(y)}\">{Esc(line)}</text>");
                y += 16;
            }
            return;
        }

        if (name.Length == 0) return;
        var label = shape.Label ?? LabelAt(name, box.Cx, box.Bottom + 14);
        DrawLabel(sb, name, label, "fs");
    }

    private static void DrawActivity(StringBuilder sb, BpmnNode node, BpmnShape shape, BpmnLink? link, BpmnGlobalTask? global)
    {
        var b = shape.Bounds;
        var call = node.Kind == BpmnKind.CallActivity;
        var expanded = shape.Expanded == true;
        var plus = !expanded && (call && node.CalledElement is not null && global is null || node.Kind == BpmnKind.SubProcess);
        var looping = node.Loop != BpmnLoop.None;
        var taskKind = global?.Kind ?? node.Kind;
        var tag = taskKind switch
        {
            BpmnKind.UserTask => "ユーザー", BpmnKind.ServiceTask => "サービス", BpmnKind.ManualTask => "マニュアル",
            BpmnKind.SendTask => "送信", BpmnKind.ReceiveTask => "受信", BpmnKind.BusinessRuleTask => "業務ルール",
            BpmnKind.CallActivity => "コールアクティビティ", BpmnKind.SubProcess => "サブプロセス", _ => "",
        };
        if (link is not null)
            sb.Append($"<g class=\"task-link\" data-nav=\"{Esc(link.Target)}\" role=\"link\" tabindex=\"0\"><title>{Esc(link.Title)}</title>");
        var cls = "fb" + (link is null ? "" : " fb-linked") + (call ? " call-activity" : "");
        var thick = call ? " stroke-width=\"2.8\"" : "";
        sb.Append($"<rect class=\"{cls}\" {Box(b)} rx=\"9\"{thick}/>");
        var header = 0d;
        if (tag.Length > 0 && !expanded)
        {
            var icon = TaskIcon(taskKind, node.Instantiate);
            if (icon.Length > 0)
            {
                var compact = shape.Label is { } title && title.Y < b.Y + 22 && title.Bottom > b.Y;
                header = compact ? 17 : 23;
                var position = compact
                    ? $"translate({F(b.X + 12)} {F(b.Y + 10)}) scale(.7)"
                    : $"translate({F(b.X + 15)} {F(b.Y + 13)})";
                sb.Append($"<g transform=\"{position}\" stroke=\"#1e293b\" fill=\"white\" stroke-width=\"1.2\" stroke-linejoin=\"round\">{icon}</g>");
            }
            var offset = icon.Length > 0 ? 28 : 8;
            if (shape.Label is null && b.Width >= offset + EstimateTextWidth(tag, 10.5) + (link is null ? 6 : 42))
                sb.Append($"<text class=\"fy\" x=\"{F(b.X + offset)}\" y=\"{F(b.Y + 16)}\">{Esc(tag)}</text>");
            else sb.Append($"<title>{Esc(tag)}</title>");
        }
        if (link is not null)
            sb.Append($"<text class=\"link-ind\" x=\"{F(b.Right - 9)}\" y=\"{F(b.Y + 16)}\" text-anchor=\"end\">詳細 ↗</text>");

        if (shape.LabelVisible && shape.Label is { } label)
        {
            // Retain the DI label's center and wrap width, leaving room for the task and loop markers.
            var space = Math.Min(label.Cy - b.Y - header, b.Bottom - label.Cy - (plus || looping ? 17 : 0));
            var inside = label.Cx > b.X && label.Cx < b.Right && space > 0;
            DrawLabel(sb, node.Name, label, "fn", inside ? 2 * space : label.Height);
        }
        else if (shape.LabelVisible)
        {
            var lines = WrapText(node.Name, Math.Max(1, (int)((b.Width - 8) / 12.5)));
            var center = expanded ? b.Y + 14 : b.Cy + (tag.Length == 0 ? 0 : 10) - (plus || looping ? 7 : 0);
            AppendCenteredTextLines(sb, b.Cx, center - (lines.Count - 1) * 8 + 4.5, 16, lines, "fn");
        }
        if (plus || looping)
        {
            var markerY = b.Bottom - 10;
            if (plus)
            {
                var x = b.Cx + (looping ? 10 : 0);
                sb.Append($"<g transform=\"translate({F(x)} {F(markerY)})\"><rect class=\"fb\" x=\"-6\" y=\"-6\" width=\"12\" height=\"12\" rx=\"1\"/><path class=\"fg\" d=\"M-4 0 H4 M0 -4 V4\"/></g>");
            }
            if (looping)
            {
                var path = node.Loop switch
                {
                    BpmnLoop.Standard => "M-5 -3 A6 6 0 1 1 -6 2 M-6 2 L-8 6 M-6 2 L-2 4",
                    BpmnLoop.Sequential => "M-6 -4 H6 M-6 0 H6 M-6 4 H6",
                    _ => "M-4 -6 V6 M0 -6 V6 M4 -6 V6",
                };
                sb.Append($"<path class=\"fg\" transform=\"translate({F(b.Cx - (plus ? 10 : 0))} {F(markerY)})\" d=\"{path}\"/>");
            }
        }
        if (link is not null) sb.Append("</g>");
    }

    private static string TaskIcon(BpmnKind kind, bool instantiate) => kind switch
    {
        BpmnKind.UserTask => """
            <path d="M-7 7 V4 Q-7 1 -3 0 L-2 -1 Q-4 -3 -3 -6 Q0 -9 3 -6 Q4 -3 2 -1 L3 0 Q7 1 7 4 V7 Z M-4 7 V4 M4 7 V4"/>
            <path d="M-3 -4 Q0 -4 1 -6 L3 -4 Q3 -8 0 -8 Q-3 -8 -3 -4" fill="#1e293b"/>
            """,
        BpmnKind.ServiceTask => """
            <g stroke-width="1.3"><path d="M-3 -9 H0 L1 -7 L3 -8 L5 -6 L4 -4 L6 -3 V0 L4 1 L5 3 L3 5 L1 4 L0 6 H-3 L-4 4 L-6 5 L-8 3 L-7 1 L-9 0 V-3 L-7 -4 L-8 -6 L-6 -8 L-4 -7 Z"/>
            <circle cx="-1.5" cy="-1.5" r="3"/><circle cx="4" cy="4" r="4" stroke-width="2.5" stroke-dasharray="2 1"/><circle cx="4" cy="4" r="2"/></g>
            """,
        BpmnKind.ManualTask => """
            <path d="M-8 -4 H-5 L-1 -7 H5 Q7 -6 5 -5 H1 V-4 H8 Q10 -3 8 -2 H3 H7 Q9 -1 7 0 H3 H6 Q8 1 6 2 H3 H5 Q7 3 5 4 H1 L-2 5 L-5 4 H-8 Z"/>
            """,
        BpmnKind.BusinessRuleTask => """
            <rect x="-8" y="-6" width="16" height="12"/><path fill="#94a3b8" d="M-8 -6 H8 V-2 H-8 Z"/>
            <path d="M-8 2 H8 M-3 -2 V6"/>
            """,
        BpmnKind.SendTask => Envelope(true),
        BpmnKind.ReceiveTask when instantiate => "<circle r=\"10\"/><g transform=\"scale(.75)\">" + Envelope(false) + "</g>",
        BpmnKind.ReceiveTask => Envelope(false),
        _ => "",
    };

    private static void DrawData(StringBuilder sb, BpmnNode node, BpmnBounds box, bool collection)
    {
        sb.Append($"<g transform=\"translate({F(box.X)} {F(box.Y)}) scale({F(box.Width / 40)} {F(box.Height / 48)})\" stroke=\"#1e293b\" stroke-width=\"1.6\" fill=\"white\">");
        if (node.Kind == BpmnKind.DataStore)
            sb.Append("""<path d="M0 7 A20 7 0 0 1 40 7 V41 A20 7 0 0 1 0 41 Z M0 7 A20 7 0 0 0 40 7 M0 12 A20 7 0 0 0 40 12 M0 17 A20 7 0 0 0 40 17"/>""");
        else
            sb.Append("""<path d="M0 0 H29 L40 11 V48 H0 Z M29 0 V11 H40"/>""");
        if (node.IsProcessPort)
        {
            var fill = node.Kind == BpmnKind.DataInput ? "white" : "#1e293b";
            sb.Append($"<path fill=\"{fill}\" d=\"M5 7 H14 V4 L21 10 L14 16 V13 H5 Z\"/>");
        }
        if (collection)
            sb.Append("""<path d="M16 36 V45 M20 36 V45 M24 36 V45" stroke-width="2"/>""");
        sb.Append("</g>");
    }
}
