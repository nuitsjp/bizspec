using System.Text;
using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Uml;

internal static class UmlRegionRenderer
{
    public static string Render(UmlStateMachine machine, UmlLayout layout, string? markerSuffix,
        IReadOnlySet<string>? scope, IReadOnlySet<string>? covered, IReadOnlySet<string>? highlight)
    {
        var view = UmlSvg.ViewBox(layout);
        var marker = "state-" + SanitizeId(markerSuffix ?? machine.Id);
        var sb = new StringBuilder();
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"{UmlSvg.Bounds(view)}\" style=\"max-width:{F(view.Width)}px;margin:0 auto\" role=\"img\" aria-label=\"{Esc(machine.Name)}\">");
        sb.Append("<defs>");
        AppendOpenArrowMarker(sb, marker, "fmo");
        sb.Append("</defs>");
        if (machine.ConnectionPoints.Count > 0 || machine.Regions.Count > 1)
        {
            var roots = machine.Regions.Select(r => layout.Shapes[r.Id]).ToArray();
            var frame = new UmlBounds(roots.Min(b => b.X), roots.Min(b => b.Y),
                roots.Max(b => b.Right) - roots.Min(b => b.X), roots.Max(b => b.Bottom) - roots.Min(b => b.Y));
            Rect(frame);
        }
        DrawRegions(machine.Regions);
        foreach (var p in machine.ConnectionPoints) Vertex(p);
        var routes = UmlRegionLayout.Regions(machine.Regions).SelectMany(r => r.Transitions)
            .Where(t => t.Kind != UmlTransitionKind.Internal).ToList();
        foreach (var t in routes)
        {
            var css = scope != null && !scope.Contains(t.Id) ? "fl fl-out" :
                highlight?.Contains(t.Id) == true ? "fl fl2" :
                covered != null && !covered.Contains(t.Id) ? "fl fl-uncovered" : "fl";
            var points = layout.Edges[t.Id].Select(p => (p.X, p.Y)).ToArray();
            sb.Append($"<path data-tid=\"{Esc(t.Id)}\" class=\"{css}\" d=\"{BuildPolylineData(points)}\" marker-end=\"url(#{marker})\"/>");
        }
        foreach (var t in routes)
            if (layout.Labels.TryGetValue(t.Id, out var box) && t.FormatLabel() is { Length: > 0 } label)
                sb.Append(LabelPillLines(box.Cx, box.Cy, WrapText(label, 20)));
        sb.Append("</svg>");
        return sb.ToString();

        void Rect(UmlBounds b) =>
            sb.Append($"<rect class=\"fb\" x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(b.Height)}\" rx=\"12\"/>");

        void DrawRegions(IReadOnlyList<UmlRegion> regions)
        {
            foreach (var (index, r) in regions.Index())
            {
                sb.Append($"<g data-region-id=\"{Esc(r.Id)}\">");
                if (layout.Shapes.TryGetValue(r.Id, out var area))
                {
                    if (index > 0)
                        sb.Append($"<path class=\"fl\" stroke-dasharray=\"7 5\" d=\"M{F(area.X)} {F(area.Y)} V{F(area.Bottom)}\"/>");
                    if (r.Name.Length > 0)
                        sb.Append($"<text class=\"ft-eff\" x=\"{F(area.X + 10)}\" y=\"{F(area.Y + 16)}\">{Esc(r.Name)}</text>");
                }
                foreach (var state in r.States)
                {
                    var b = layout.Shapes[state.Id];
                    sb.Append($"<g data-element-id=\"{Esc(state.Id)}\">");
                    if (state.Description.Length > 0) sb.Append($"<title>{Esc(state.Description)}</title>");
                    Rect(b);
                    sb.Append($"<text class=\"fn\" x=\"{F(b.Cx)}\" y=\"{F(b.Y + 23)}\" text-anchor=\"middle\">{Esc(state.Name)}</text>");
                    var body = UmlRegionLayout.Body(state, r).ToArray();
                    if (body.Length > 0 || state.IsComposite)
                        sb.Append($"<path class=\"fl\" d=\"M{F(b.X)} {F(b.Y + 34)} H{F(b.Right)}\"/>");
                    foreach (var (row, text) in body.Index())
                        sb.Append($"<text class=\"ft\" x=\"{F(b.X + 12)}\" y=\"{F(b.Y + 51 + row * 18)}\">{Esc(text)}</text>");
                    if (body.Length > 0 && state.IsComposite)
                        sb.Append($"<path class=\"fl\" d=\"M{F(b.X)} {F(b.Y + 44 + body.Length * 18)} H{F(b.Right)}\"/>");
                    DrawRegions(state.Regions);
                    foreach (var point in state.ConnectionPoints) Vertex(point);
                    sb.Append("</g>");
                }
                foreach (var p in r.Pseudostates) Vertex(p);
                foreach (var end in r.FinalStates) Vertex(end);
                sb.Append("</g>");
            }
        }

        void Vertex(UmlVertex vertex)
        {
            var b = layout.Shapes[vertex.Id];
            var radius = Math.Min(b.Width, b.Height) / 2;
            void Circle(string css, double r) =>
                sb.Append($"<circle class=\"{css}\" cx=\"{F(b.Cx)}\" cy=\"{F(b.Cy)}\" r=\"{F(r)}\"/>");
            void Cross(double d) =>
                sb.Append($"<path class=\"fg\" d=\"M{F(b.Cx - d)} {F(b.Cy - d)} l{F(d * 2)} {F(d * 2)} M{F(b.Cx + d)} {F(b.Cy - d)} l{F(-d * 2)} {F(d * 2)}\"/>");

            sb.Append($"<g data-element-id=\"{Esc(vertex.Id)}\">");
            if (vertex.Name.Length > 0) sb.Append($"<title>{Esc(vertex.Name)}</title>");
            switch (vertex)
            {
                case UmlFinalState:
                    Circle("fb", radius);
                    Circle("fk", radius * .62);
                    break;
                case UmlPseudostate { Kind: UmlPseudostateKind.Initial or UmlPseudostateKind.Junction }:
                    Circle("fk", radius);
                    break;
                case UmlPseudostate { Kind: UmlPseudostateKind.Choice }:
                    sb.Append($"<polygon class=\"fb\" points=\"{F(b.Cx)},{F(b.Y)} {F(b.Right)},{F(b.Cy)} {F(b.Cx)},{F(b.Bottom)} {F(b.X)},{F(b.Cy)}\"/>");
                    break;
                case UmlPseudostate { Kind: UmlPseudostateKind.Join or UmlPseudostateKind.Fork }:
                    sb.Append($"<rect class=\"fk\" x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(b.Height)}\" rx=\"2\"/>");
                    break;
                case UmlPseudostate { Kind: UmlPseudostateKind.DeepHistory or UmlPseudostateKind.ShallowHistory } history:
                    Circle("fb", radius);
                    sb.Append($"<text class=\"fn\" x=\"{F(b.Cx)}\" y=\"{F(b.Cy + 4)}\" text-anchor=\"middle\">{(history.Kind == UmlPseudostateKind.DeepHistory ? "H*" : "H")}</text>");
                    break;
                case UmlPseudostate { Kind: UmlPseudostateKind.Terminate }:
                    Cross(radius);
                    break;
                case UmlPseudostate connection:
                    Circle("fb", radius);
                    if (connection.Kind == UmlPseudostateKind.ExitPoint) Cross(radius * .707);
                    break;
            }
            sb.Append("</g>");
        }
    }
}
