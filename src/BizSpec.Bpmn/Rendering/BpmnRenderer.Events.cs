using System.Text;
using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Bpmn;

public sealed partial class BpmnRenderer
{
    private static void DrawGateway(StringBuilder sb, BpmnNode node, BpmnShape shape)
    {
        var b = shape.Bounds;
        var scale = Math.Min(b.Width, b.Height) / 36;
        sb.Append($"<polygon class=\"fb\" points=\"{F(b.Cx)},{F(b.Y)} {F(b.Right)},{F(b.Cy)} {F(b.Cx)},{F(b.Bottom)} {F(b.X)},{F(b.Cy)}\"/>");
        sb.Append($"<g transform=\"translate({F(b.Cx)} {F(b.Cy)}) scale({F(scale)})\" stroke=\"#1e293b\" fill=\"none\" stroke-width=\"2.8\">");
        switch (node.Kind)
        {
            case BpmnKind.Exclusive when shape.MarkerVisible == true:
                sb.Append("""<path d="M-6 -7 L6 7 M6 -7 L-6 7"/>""");
                break;
            case BpmnKind.Parallel:
                sb.Append("""<path d="M-9 0 H9 M0 -9 V9"/>""");
                break;
            case BpmnKind.Inclusive:
                sb.Append("""<circle r="8.5"/>""");
                break;
            case BpmnKind.EventBased:
                sb.Append("""<g stroke-width="1"><circle r="10.5"/>""");
                if (!node.Instantiate) sb.Append("""<circle r="8.5"/>""");
                sb.Append(node.ParallelEvents
                    ? """<path d="M-7 -2 H-2 V-7 H2 V-2 H7 V2 H2 V7 H-2 V2 H-7 Z"/>"""
                    : """<path d="M0 -6 L6 -2 L4 5 H-4 L-6 -2 Z"/>""");
                sb.Append("</g>");
                break;
        }
        sb.Append("</g>");
    }

    private static void DrawEvent(StringBuilder sb, BpmnNode node, BpmnShape shape)
    {
        var b = shape.Bounds;
        var radius = Math.Min(b.Width, b.Height) / 2;
        var dash = node.Kind == BpmnKind.Boundary && !node.CancelActivity ? " stroke-dasharray=\"4 3\"" : "";
        var end = node.Kind == BpmnKind.End;
        var intermediate = node.Kind is BpmnKind.Catch or BpmnKind.Throw or BpmnKind.Boundary;
        var throwing = node.Kind is BpmnKind.Throw or BpmnKind.End;
        sb.Append($"<g transform=\"translate({F(b.Cx)} {F(b.Cy)})\">");
        sb.Append($"<circle class=\"{(end ? "fe" : "fb")}\" r=\"{F(radius * (end ? .91 : .95))}\"{dash}/>");
        if (intermediate) sb.Append($"<circle r=\"{F(radius * .77)}\" stroke=\"#1e293b\" fill=\"none\" stroke-width=\"1.1\"{dash}/>");
        sb.Append($"<g transform=\"scale({F(radius / 18)})\" stroke=\"#1e293b\" stroke-width=\"1.4\" fill=\"{(throwing ? "#1e293b" : "white")}\" stroke-linejoin=\"round\">");
        switch (node.Event)
        {
            case BpmnEvent.None: break;
            case BpmnEvent.Terminate: sb.Append("""<circle r="8.5" class="fk"/>"""); break;
            case BpmnEvent.Message: sb.Append(Envelope(throwing)); break;
            case BpmnEvent.Signal: sb.Append("""<path d="M0 -9 L9 7 H-9 Z"/>"""); break;
            case BpmnEvent.Error: sb.Append("""<path d="M-9 8 L-4 -9 L2 1 L8 -8 L4 9 L-2 0 Z"/>"""); break;
            case BpmnEvent.Escalation: sb.Append("""<path d="M0 -10 L8 9 L0 2 L-8 9 Z"/>"""); break;
            case BpmnEvent.Link: sb.Append("""<path d="M-9 -4 H1 V-8 L10 0 L1 8 V4 H-9 Z"/>"""); break;
            case BpmnEvent.Conditional:
                sb.Append("""<rect x="-7" y="-9" width="14" height="18"/><path d="M-5 -6 H5 M-5 -3 H5 M-5 0 H5 M-5 3 H5 M-5 6 H5"/>""");
                break;
            case BpmnEvent.Timer:
                sb.Append("""<circle r="10.5"/><path d="M0 -7 V0 L5 3" fill="none"/>""");
                for (var i = 0; i < 12; i++) sb.Append($"<path transform=\"rotate({i * 30})\" d=\"M0 -10 V-8\"/>");
                break;
        }
        sb.Append("</g></g>");
    }

    private static string Envelope(bool throwing) => throwing
        ? """<rect x="-8" y="-5.5" width="16" height="11" fill="#1e293b"/><path d="M-8 -5 L0 1 L8 -5" fill="none" stroke="white"/>"""
        : """<rect x="-8" y="-5.5" width="16" height="11"/><path d="M-8 -5 L0 1 L8 -5" fill="none"/>""";
}
