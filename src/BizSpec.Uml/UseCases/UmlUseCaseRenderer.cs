using System.Text;

namespace BizSpec.Uml;

public sealed class UmlUseCaseRenderer
{
    public UmlLayout Layout(UmlUseCaseDiagram diagram)
    {
        UmlValidator.RequireValid(diagram);
        var actors = diagram.Actors.OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
        var cases = diagram.UseCases.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var actorIds = actors.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var associations = diagram.Relationships.Where(r => r.Kind == UmlUseCaseLinkKind.Association)
            .Select(r => actorIds.Contains(r.Source) ? (r.Source, r.Target) : (r.Target, r.Source)).ToArray();
        var links = associations.ToLookup(e => e.Item1, e => e.Item2, StringComparer.Ordinal);
        var inverse = associations.ToLookup(e => e.Item2, e => e.Item1, StringComparer.Ordinal);
        for (var pass = 0; pass < Math.Max(actors.Count, cases.Count); pass++)
        {
            var changed = Sweep(actors, a => links[a.Id], cases.Select(c => c.Id));
            changed |= Sweep(cases, c => inverse[c.Id], actors.Select(a => a.Id));
            if (!changed) break;
        }

        var layout = new UmlLayout();
        var actorWidth = actors.Select(a => SvgHelper.EstimateTextWidth(a.Name) + 12).Prepend(64).Max();
        var leftMargin = diagram.Relationships.Count(r => r.Kind == UmlUseCaseLinkKind.Generalization && actorIds.Contains(r.Source)) * 28;
        var actorLeft = 26 + leftMargin;
        var boundaryX = actorLeft + (actors.Count == 0 ? 0 : actorWidth + 84);
        var ovals = cases.Select(c =>
        {
            var lines = Lines(c);
            var rx = Math.Max(120, lines.Max(l => SvgHelper.EstimateTextWidth(l)) / 2.0 + 44);
            return (c.Id, Rx: rx, Ry: lines.Count == 1 ? 30 : 20 + lines.Count * 11.5);
        }).ToList();
        var maxRx = ovals.Select(o => o.Rx).Prepend(120).Max();
        var titleWidth = SvgHelper.EstimateTextWidth(diagram.Subject?.Name ?? "", 13) + 60;
        var innerWidth = Math.Max(maxRx * 2 + 72, titleWidth);
        var extraRelations = diagram.Relationships.Where(r => r.Kind != UmlUseCaseLinkKind.Association && !actorIds.Contains(r.Source)).ToArray();
        var laneWidths = extraRelations.ToDictionary(r => r.Id, r =>
            RelationLines(diagram, r).Select(line => SvgHelper.EstimateTextWidth(line, 11)).Prepend(16).Max() + 54);
        var lanes = laneWidths.Values.Sum();
        var actorHeight = actors.Count == 0 ? 80 : (actors.Count - 1) * 112 + 76;
        var ovalHeight = ovals.Count == 0 ? 60 : ovals.Sum(o => o.Ry * 2) + (ovals.Count - 1) * 26;
        var topPad = diagram.Subject is null ? 16 : 42;
        var maxNoteHeight = extraRelations.Select(r => RelationLines(diagram, r).Count * 17 + 18).Prepend(0).Max();
        var height = Math.Max(Math.Max(ovalHeight, maxNoteHeight) + topPad + 28, actorHeight + 20);
        var subject = new UmlBounds(boundaryX, 16, innerWidth + lanes, height);
        if (diagram.Subject is not null) layout.Shapes.Add(diagram.Subject.Id, subject);

        for (var i = 0; i < actors.Count; i++)
            layout.Shapes.Add(actors[i].Id, new(actorLeft, 16 + (height - actorHeight) / 2 + i * 112, actorWidth, 84));
        var y = 16 + topPad + (height - topPad - 28 - ovalHeight) / 2;
        foreach (var oval in ovals)
        {
            layout.Shapes.Add(oval.Id, new(boundaryX + innerWidth / 2 - oval.Rx, y, oval.Rx * 2, oval.Ry * 2));
            y += oval.Ry * 2 + 26;
        }

        var leftLane = 0;
        var rightLane = boundaryX + innerWidth;
        var ports = extraRelations.SelectMany(r => new[] { (Id: r.Source, Relation: r.Id), (Id: r.Target, Relation: r.Id) })
            .ToLookup(p => p.Id, p => p.Relation, StringComparer.Ordinal);
        UmlPoint Port(string id, string relation, bool end)
        {
            var oval = layout.Shapes[id];
            var list = ports[id].ToList();
            var index = end ? list.LastIndexOf(relation) : list.IndexOf(relation);
            var fraction = list.Count == 1 ? 0 : (double)index / (list.Count - 1) - .5;
            return new(oval.Cx + oval.Width / 2 * Math.Sqrt(1 - fraction * fraction),
                oval.Cy + fraction * oval.Height / 2);
        }
        foreach (var link in diagram.Relationships)
        {
            var source = layout.Shapes[link.Source];
            var target = layout.Shapes[link.Target];
            if (link.Kind == UmlUseCaseLinkKind.Association)
            {
                var reverse = actorIds.Contains(link.Target);
                var (actor, oval) = reverse ? (target, source) : (source, target);
                var start = new UmlPoint(actor.Cx + 15, actor.Y + 29);
                var dx = start.X - oval.Cx;
                var dy = start.Y - oval.Cy;
                var scale = 2 * Math.Sqrt(Math.Pow(dx / oval.Width, 2) + Math.Pow(dy / oval.Height, 2));
                var end = new UmlPoint(oval.Cx + dx / scale, oval.Cy + dy / scale);
                layout.Edges[link.Id] = reverse ? [end, start] : [start, end];
                if (!string.IsNullOrEmpty(link.Name))
                    layout.Labels[link.Id] = LabelBounds(link.Name, (start.X + end.X) / 2, (start.Y + end.Y) / 2 - 10);
            }
            else if (actorIds.Contains(link.Source))
            {
                var x = actorLeft - (++leftLane * 28);
                layout.Edges[link.Id] = [new(source.Cx - 15, source.Y + 29), new(x, source.Y + 29),
                    new(x, target.Y + 29), new(target.Cx - 15, target.Y + 29)];
            }
            else
            {
                var start = Port(link.Source, link.Id, false);
                var end = Port(link.Target, link.Id, true);
                var x = rightLane;
                rightLane += laneWidths[link.Id];
                layout.Edges[link.Id] = [start, new(x, start.Y), new(x, end.Y), end];
                var lines = RelationLines(diagram, link);
                if (lines.Count > 0)
                {
                    var h = lines.Count == 1 ? 18 : lines.Count * 17 + 18;
                    var cy = Math.Clamp((start.Y + end.Y) / 2, subject.Y + topPad + h / 2, subject.Bottom - h / 2 - 6);
                    layout.Labels[link.Id] = new(x + 14, cy - h / 2, laneWidths[link.Id] - 30, h);
                }
            }
        }
        return layout;
    }

    private static UmlBounds LabelBounds(string text, double x, double y)
    {
        var w = SvgHelper.EstimateTextWidth(text, 11) + 8;
        return new(x - w / 2, y - 9, w, 18);
    }

    private static string Label(UmlUseCaseLink link) => link.Kind switch
    {
        UmlUseCaseLinkKind.Include => "«include»",
        UmlUseCaseLinkKind.Extend => "«extend»",
        _ => link.Name ?? ""
    };

    private static List<string> RelationLines(UmlUseCaseDiagram diagram, UmlUseCaseLink link)
    {
        var label = Label(link);
        if (link.Kind != UmlUseCaseLinkKind.Extend) return label.Length == 0 ? [] : [label];
        var locations = diagram.UseCases.First(c => c.Id == link.Target).ExtensionPoints.ToDictionary(p => p.Id);
        var names = string.Join(", ", link.ExtensionLocations.Select(id => locations[id].Name));
        var lines = new List<string> { label };
        lines.AddRange(SvgHelper.WrapText("extension point: " + names, 22));
        if (link.Condition is not null) lines.AddRange(SvgHelper.WrapText("condition: {" + link.Condition + "}", 22));
        return lines;
    }

    private static List<string> Lines(UmlUseCase c)
    {
        var lines = SvgHelper.WrapText(c.Name, 14);
        if (c.ExtensionPoints.Count > 0)
        {
            lines.Add("extension points");
            foreach (var p in c.ExtensionPoints) lines.AddRange(SvgHelper.WrapText(p.Name, 14));
        }
        return lines;
    }

    public string Render(UmlUseCaseDiagram diagram, Func<string, string?>? navigate = null, UmlLayout? layout = null)
    {
        UmlValidator.RequireValid(diagram);
        layout ??= Layout(diagram);
        var sb = new StringBuilder();
        var view = UmlSvg.ViewBox(layout);
        sb.Append($"<svg class=\"diagram-svg\" style=\"max-width:{SvgHelper.F(view.Width)}px;margin:0 auto\" viewBox=\"{UmlSvg.Bounds(view)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(diagram.Name)}\">");
        if (diagram.Subject is { } subject)
        {
            var bounds = layout.Shapes[subject.Id];
            sb.Append($"<rect class=\"uc-boundary\" x=\"{SvgHelper.F(bounds.X)}\" y=\"{SvgHelper.F(bounds.Y)}\" width=\"{SvgHelper.F(bounds.Width)}\" height=\"{SvgHelper.F(bounds.Height)}\"/>");
            sb.Append($"<text class=\"uc-boundary-title\" x=\"{SvgHelper.F(bounds.Cx)}\" y=\"{SvgHelper.F(bounds.Y + 24)}\" text-anchor=\"middle\">{SvgHelper.Esc(subject.Name)}</text>");
        }

        var suffix = SvgHelper.SanitizeId(diagram.Id);
        if (diagram.Relationships.Any(r => r.Kind != UmlUseCaseLinkKind.Association))
        {
            sb.Append("<defs>");
            SvgHelper.AppendOpenArrowMarker(sb, "uc-dep-" + suffix, "fmo");
            sb.Append($"<marker id=\"uc-gen-{suffix}\" viewBox=\"0 0 14 14\" refX=\"13\" refY=\"7\" markerWidth=\"11\" markerHeight=\"11\" orient=\"auto\"><path d=\"M1,1 L13,7 L1,13 Z\" fill=\"white\" stroke=\"#334155\"/></marker></defs>");
        }
        foreach (var r in diagram.Relationships)
        {
            var points = layout.Edges[r.Id];
            if (r.Kind == UmlUseCaseLinkKind.Association && points.Count == 2)
                sb.Append($"<line class=\"uc-assoc\" x1=\"{SvgHelper.F(points[0].X)}\" y1=\"{SvgHelper.F(points[0].Y)}\" x2=\"{SvgHelper.F(points[1].X)}\" y2=\"{SvgHelper.F(points[1].Y)}\"/>");
            else
            {
                var arrow = r.Kind switch
                {
                    UmlUseCaseLinkKind.Generalization => $" marker-end=\"url(#uc-gen-{suffix})\"",
                    UmlUseCaseLinkKind.Association => "",
                    _ => $" stroke-dasharray=\"6 4\" marker-end=\"url(#uc-dep-{suffix})\""
                };
                var path = string.Join(" ", points.Select(p => $"{SvgHelper.F(p.X)},{SvgHelper.F(p.Y)}"));
                sb.Append($"<polyline class=\"uc-assoc\" fill=\"none\" points=\"{path}\"{arrow}>");
                if (r.Kind == UmlUseCaseLinkKind.Extend)
                {
                    var locations = diagram.UseCases.First(c => c.Id == r.Target).ExtensionPoints.ToDictionary(p => p.Id);
                    var description = string.Join(", ", r.ExtensionLocations.Select(id => locations[id].Name));
                    sb.Append($"<title>{SvgHelper.Esc(description + (r.Condition is null ? "" : " [" + r.Condition + "]"))}</title>");
                }
                sb.Append("</polyline>");
            }
            if (layout.Labels.TryGetValue(r.Id, out var label))
            {
                var lines = RelationLines(diagram, r);
                if (lines.Count > 1)
                {
                    var y = label.Y + 19;
                    var x = label.Right - 10;
                    var mid = (y + label.Bottom) / 2;
                    var anchor = points[points.Count / 2];
                    sb.Append($"<path class=\"uc-assoc\" fill=\"none\" stroke-dasharray=\"3 3\" d=\"M{SvgHelper.F(anchor.X)} {SvgHelper.F(label.Cy)} L{SvgHelper.F(label.X)} {SvgHelper.F(mid)}\"/>");
                    sb.Append($"<path class=\"pl\" d=\"M{SvgHelper.F(label.X)} {SvgHelper.F(y)} H{SvgHelper.F(x)} l10 10 V{SvgHelper.F(label.Bottom)} H{SvgHelper.F(label.X)} Z M{SvgHelper.F(x)} {SvgHelper.F(y)} v10 h10\"/>");
                    SvgHelper.AppendCenteredTextLines(sb, label.Cx, label.Y + 12, 17, [lines[0]], "ft");
                    SvgHelper.AppendCenteredTextLines(sb, label.Cx, y + 19, 17, lines.Skip(1).ToArray(), "ft");
                }
                else SvgHelper.AppendCenteredTextLines(sb, label.Cx, label.Cy + 4, 17, lines, "ft");
            }
        }

        foreach (var actor in diagram.Actors)
        {
            var bounds = layout.Shapes[actor.Id];
            var (ax, ay) = (bounds.Cx, bounds.Y + 24);
            sb.Append(actor.IsAbstract ? "<g class=\"uc-actor\" font-style=\"italic\">" : "<g class=\"uc-actor\">");
            sb.Append($"<circle class=\"uc-actor-line\" cx=\"{SvgHelper.F(ax)}\" cy=\"{SvgHelper.F(ay - 12)}\" r=\"9\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax)}\" y1=\"{SvgHelper.F(ay - 3)}\" x2=\"{SvgHelper.F(ax)}\" y2=\"{SvgHelper.F(ay + 20)}\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax - 15)}\" y1=\"{SvgHelper.F(ay + 5)}\" x2=\"{SvgHelper.F(ax + 15)}\" y2=\"{SvgHelper.F(ay + 5)}\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax)}\" y1=\"{SvgHelper.F(ay + 20)}\" x2=\"{SvgHelper.F(ax - 12)}\" y2=\"{SvgHelper.F(ay + 36)}\"/>");
            sb.Append($"<line class=\"uc-actor-line\" x1=\"{SvgHelper.F(ax)}\" y1=\"{SvgHelper.F(ay + 20)}\" x2=\"{SvgHelper.F(ax + 12)}\" y2=\"{SvgHelper.F(ay + 36)}\"/>");
            sb.Append($"<text class=\"fn\" x=\"{SvgHelper.F(ax)}\" y=\"{SvgHelper.F(ay + 54)}\" text-anchor=\"middle\">{SvgHelper.Esc(actor.Name)}</text>");
            sb.Append("</g>");
        }

        foreach (var c in diagram.UseCases)
        {
            var b = layout.Shapes[c.Id];
            var href = navigate?.Invoke(c.Id);
            sb.Append(href is null ? "<g>" : $"<g class=\"uc-link\" data-nav=\"{SvgHelper.Esc(href)}\" role=\"link\" tabindex=\"0\" aria-label=\"{SvgHelper.Esc(c.Name)} を開く\">");
            sb.Append($"<ellipse class=\"uc-oval\" cx=\"{SvgHelper.F(b.Cx)}\" cy=\"{SvgHelper.F(b.Cy)}\" rx=\"{SvgHelper.F(b.Width / 2)}\" ry=\"{SvgHelper.F(b.Height / 2)}\"/>");
            var lines = Lines(c);
            const double lineH = 17.5;
            var first = b.Cy - (lines.Count - 1) * lineH / 2.0 + 4.5;
            var nameLines = SvgHelper.WrapText(c.Name, 14).Count;
            if (c.IsAbstract) sb.Append("<g font-style=\"italic\">");
            SvgHelper.AppendCenteredTextLines(sb, b.Cx, first, lineH, lines.Take(nameLines).ToList(), "fn");
            if (c.IsAbstract) sb.Append("</g>");
            if (c.ExtensionPoints.Count > 0)
            {
                var lineY = first + (nameLines - 1) * lineH + 6;
                var half = b.Width / 2 * Math.Sqrt(Math.Max(0, 1 - Math.Pow(2 * (lineY - b.Cy) / b.Height, 2)));
                sb.Append($"<line class=\"uc-assoc\" x1=\"{SvgHelper.F(b.Cx - half)}\" y1=\"{SvgHelper.F(lineY)}\" x2=\"{SvgHelper.F(b.Cx + half)}\" y2=\"{SvgHelper.F(lineY)}\"/>");
                SvgHelper.AppendCenteredTextLines(sb, b.Cx, first + nameLines * lineH, lineH, lines.Skip(nameLines).ToList(), "ft");
            }
            sb.Append("</g>");
        }
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static bool Sweep<T>(List<T> items, Func<T, IEnumerable<string>> links, IEnumerable<string> opposite)
    {
        var rank = opposite.Index().ToDictionary(p => p.Item, p => p.Index, StringComparer.Ordinal);
        var changed = false;
        for (var i = 1; i < items.Count; i++)
        {
            var reduction = 0;
            foreach (var first in links(items[i - 1]))
                foreach (var second in links(items[i]))
                    if (rank.TryGetValue(first, out var a) && rank.TryGetValue(second, out var b))
                        reduction += a.CompareTo(b);
            if (reduction <= 0) continue;
            (items[i - 1], items[i]) = (items[i], items[i - 1]);
            changed = true;
        }
        return changed;
    }
}
