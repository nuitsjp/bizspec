using System.Text;
using BizSpec.Core.Models;

namespace BizSpec.Core.Generation;

public sealed class ActivitySvgRenderer
{
    private sealed class LayoutNode
    {
        public required ServiceNode Node { get; init; }
        public string Label { get; init; } = "";
        public int Col { get; set; }
        public int Row { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    public string Render(BizSpecModel model, SystemUseCase suc, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null)
    {
        var task = model.Tasks.First(t => t.Id == suc.Refines);
        var outcomesById = task.Outcomes.ToDictionary(o => o.Id, o => o.Name, StringComparer.Ordinal);

        var nodes = new Dictionary<string, LayoutNode>(StringComparer.Ordinal);
        foreach (var n in suc.Nodes)
        {
            if (n.Kind == "action")
            {
                var lines = SvgHelper.WrapText(n.Name ?? n.Id, 13);
                var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
                nodes[n.Id] = new LayoutNode
                {
                    Node = n,
                    Label = n.Name ?? n.Id,
                    W = Math.Clamp(maxW + 30, 160, 230),
                    H = lines.Count > 1 ? 58 : 44,
                };
            }
            else if (n.Kind == "decision" || n.Kind == "merge")
            {
                nodes[n.Id] = new LayoutNode { Node = n, W = 32, H = 32 };
            }
            else if (n.Kind == "start")
            {
                nodes[n.Id] = new LayoutNode { Node = n, W = 20, H = 20 };
            }
            else if (n.Kind == "end")
            {
                var ocLabel = n.Outcome is not null && outcomesById.TryGetValue(n.Outcome, out var nm) ? nm : (n.Outcome ?? "");
                nodes[n.Id] = new LayoutNode { Node = n, Label = ocLabel, W = 22, H = 22 };
            }
        }

        // Compute longest-path column from start (for DAGs; guard against cycles with depth cap)
        var adj = suc.Transitions.GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var inDeg = suc.Nodes.ToDictionary(n => n.Id, _ => 0, StringComparer.Ordinal);
        foreach (var tr in suc.Transitions)
        {
            if (inDeg.ContainsKey(tr.To)) inDeg[tr.To]++;
        }

        var topo = new List<string>();
        var q = new Queue<string>(suc.Nodes.Where(n => inDeg[n.Id] == 0).Select(n => n.Id));
        while (q.Count > 0)
        {
            var u = q.Dequeue();
            topo.Add(u);
            if (!adj.TryGetValue(u, out var outs)) continue;
            foreach (var tr in outs)
            {
                inDeg[tr.To]--;
                if (inDeg[tr.To] == 0) q.Enqueue(tr.To);
            }
        }
        // Fallback for any remaining nodes
        foreach (var n in suc.Nodes.Where(n => !topo.Contains(n.Id))) topo.Add(n.Id);

        foreach (var u in topo)
        {
            if (!adj.TryGetValue(u, out var outs)) continue;
            var curCol = nodes[u].Col;
            foreach (var tr in outs)
            {
                if (nodes[tr.To].Col < curCol + 1)
                {
                    nodes[tr.To].Col = curCol + 1;
                }
            }
        }

        // Assign rows deterministically: main path stays on row 0; secondary branches step down
        var assignedRow = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var u in topo)
        {
            if (!assignedRow.ContainsKey(u)) assignedRow[u] = 0;
            var curRow = assignedRow[u];
            if (!adj.TryGetValue(u, out var outs)) continue;

            if (nodes[u].Node.Kind == "decision")
            {
                // Keep the non-merge / deeper continuation on the current row when possible
                var ordered = outs
                    .OrderBy(t => nodes[t.To].Node.Kind == "merge" ? 1 : 0)
                    .ThenBy(t => t.Id, StringComparer.Ordinal)
                    .ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    var target = ordered[i].To;
                    var proposed = curRow + i;
                    if (!assignedRow.TryGetValue(target, out var existing) || proposed > existing)
                    {
                        assignedRow[target] = proposed;
                    }
                }
            }
            else
            {
                foreach (var tr in outs)
                {
                    if (!assignedRow.TryGetValue(tr.To, out var existing) || curRow > existing)
                    {
                        assignedRow[tr.To] = curRow;
                    }
                }
            }
        }

        foreach (var (id, row) in assignedRow)
        {
            nodes[id].Row = row;
        }

        // Resolve any (col, row) collisions
        foreach (var grp in nodes.Values.GroupBy(n => (n.Col, n.Row)))
        {
            var list = grp.OrderBy(n => n.Node.Id, StringComparer.Ordinal).ToList();
            for (var i = 1; i < list.Count; i++)
            {
                list[i].Row += i;
            }
        }

        // Coordinates
        var maxCol = nodes.Values.Max(n => n.Col);
        var maxRow = nodes.Values.Max(n => n.Row);
        var colWidths = new double[maxCol + 1];
        for (var c = 0; c <= maxCol; c++)
        {
            var inCol = nodes.Values.Where(n => n.Col == c).ToList();
            colWidths[c] = inCol.Count > 0 ? inCol.Max(n => Math.Max(n.W, n.Node.Kind == "end" ? SvgHelper.EstimateTextWidth(n.Label, 11.5) + 12 : 0)) : 40;
        }

        const double leftPad = 42;
        const double minColGap = 76;
        const double frameTop = 38;
        const double topPad = 48;
        const double rowStep = 112;

        // Compute per-column gap considering horizontal guard label widths so pills never overlap neighbor boxes
        var colGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++)
        {
            double gap = minColGap;
            foreach (var tr in suc.Transitions)
            {
                if (string.IsNullOrWhiteSpace(tr.Guard)) continue;
                var f = nodes[tr.From];
                var t = nodes[tr.To];
                if (f.Col == c && t.Col == c + 1 && f.Row == t.Row)
                {
                    var labelW = SvgHelper.EstimateTextWidth($"[{tr.Guard}]", 11.5) + 34;
                    if (labelW > gap) gap = labelW;
                }
            }
            colGaps[c] = gap;
        }

        var colCenterX = new double[maxCol + 1];
        double curX = leftPad;
        for (var c = 0; c <= maxCol; c++)
        {
            colCenterX[c] = curX + colWidths[c] / 2.0;
            curX += colWidths[c] + (c < maxCol ? colGaps[c] : 0);
        }

        var totalW = Math.Max(curX + 48, 360);
        var totalH = frameTop + topPad + (maxRow + 1) * rowStep + 26;

        foreach (var ln in nodes.Values)
        {
            ln.Cx = colCenterX[ln.Col];
            ln.Cy = frameTop + topPad + ln.Row * rowStep + 34;
        }

        // Render SVG
        var sb = new StringBuilder();
        var suffix = string.IsNullOrEmpty(markerSuffix) ? "" : "-" + SanitizeId(markerSuffix);
        var markerId = $"msv-{SanitizeId(suc.Id)}{suffix}";
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc("サービスユースケース「" + suc.Name + "」のアクティビティ図")}\">");
        sb.Append($"<defs><marker id=\"{markerId}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmo\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker></defs>");

        // UML Frame
        var frameTitle = $"act {suc.Name}";
        var tabW = Math.Max(SvgHelper.EstimateTextWidth(frameTitle, 12) + 28, 160);
        sb.Append($"<rect class=\"ffr\" x=\"1\" y=\"1\" width=\"{SvgHelper.F(totalW - 2)}\" height=\"{SvgHelper.F(totalH - 2)}\"/>");
        sb.Append($"<polygon class=\"fft\" points=\"1,1 {SvgHelper.F(tabW)},1 {SvgHelper.F(tabW)},18 {SvgHelper.F(tabW - 12)},29 1,29\"/>");
        sb.Append($"<text class=\"ffn\" x=\"10\" y=\"19\">{SvgHelper.Esc(frameTitle)}</text>");

        // Edges
        var coveredTids = suc.Scenarios.SelectMany(s => s.Path).ToHashSet(StringComparer.Ordinal);
        var labels = new List<string>();
        foreach (var tr in suc.Transitions)
        {
            var f = nodes[tr.From];
            var t = nodes[tr.To];
            List<(double X, double Y)> pts;
            double lx, ly;

            if (Math.Abs(f.Cy - t.Cy) < 1.0)
            {
                var x1 = f.Cx + f.W / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                pts = [(x1, f.Cy), (x2, t.Cy)];
                lx = (x1 + x2) / 2.0;
                ly = f.Cy - 14;
            }
            else if (f.Node.Kind == "decision")
            {
                var exitY = t.Cy > f.Cy ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                pts = [(f.Cx, exitY), (f.Cx, t.Cy), (x2, t.Cy)];
                lx = f.Cx + Math.Min(72, (x2 - f.Cx) / 2.0);
                ly = t.Cy - 14;
            }
            else if (t.Node.Kind == "merge")
            {
                var x1 = f.Cx + f.W / 2.0;
                var enterY = f.Cy < t.Cy ? t.Cy - t.H / 2.0 - 2 : t.Cy + t.H / 2.0 + 2;
                pts = [(x1, f.Cy), (t.Cx, f.Cy), (t.Cx, enterY)];
                lx = (x1 + t.Cx) / 2.0;
                ly = f.Cy - 14;
            }
            else
            {
                var x1 = f.Cx + f.W / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                var midX = (x1 + x2) / 2.0;
                pts = [(x1, f.Cy), (midX, f.Cy), (midX, t.Cy), (x2, t.Cy)];
                lx = midX;
                ly = (f.Cy + t.Cy) / 2.0;
            }

            var uncovered = suc.Scenarios.Count > 0 && !coveredTids.Contains(tr.Id);
            var cls = uncovered ? "fl fl-uncovered" : "fl";
            if (highlightTransitions is not null)
            {
                cls += highlightTransitions.Contains(tr.Id) ? " is-highlighted" : " is-dimmed";
            }
            sb.Append(SvgHelper.PolylinePath(pts, cls, markerId, tr.Id));
            if (!string.IsNullOrWhiteSpace(tr.Guard))
            {
                labels.Add(SvgHelper.LabelPill(lx, ly, $"[{tr.Guard}]"));
            }
        }

        // Nodes
        foreach (var ln in nodes.Values)
        {
            switch (ln.Node.Kind)
            {
                case "start":
                    sb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(ln.Cx)}\" cy=\"{SvgHelper.F(ln.Cy)}\" r=\"9\"/>");
                    break;
                case "end":
                    sb.Append($"<circle class=\"fb\" cx=\"{SvgHelper.F(ln.Cx)}\" cy=\"{SvgHelper.F(ln.Cy)}\" r=\"10.5\"/>");
                    sb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(ln.Cx)}\" cy=\"{SvgHelper.F(ln.Cy)}\" r=\"6\"/>");
                    sb.Append($"<text class=\"fs\" x=\"{SvgHelper.F(ln.Cx)}\" y=\"{SvgHelper.F(ln.Cy + 26)}\" text-anchor=\"middle\">{SvgHelper.Esc(ln.Label)}</text>");
                    break;
                case "decision":
                case "merge":
                    const double r = 16;
                    sb.Append($"<polygon class=\"fb\" points=\"{SvgHelper.F(ln.Cx)},{SvgHelper.F(ln.Cy - r)} {SvgHelper.F(ln.Cx + r)},{SvgHelper.F(ln.Cy)} {SvgHelper.F(ln.Cx)},{SvgHelper.F(ln.Cy + r)} {SvgHelper.F(ln.Cx - r)},{SvgHelper.F(ln.Cy)}\"/>");
                    break;
                case "action":
                    var x = ln.Cx - ln.W / 2.0;
                    var y = ln.Cy - ln.H / 2.0;
                    var lines = SvgHelper.WrapText(ln.Label, 13);
                    sb.Append($"<rect class=\"fb\" x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(y)}\" width=\"{SvgHelper.F(ln.W)}\" height=\"{SvgHelper.F(ln.H)}\" rx=\"16\"/>");
                    if (lines.Count == 1)
                    {
                        sb.Append($"<text class=\"fna\" x=\"{SvgHelper.F(ln.Cx)}\" y=\"{SvgHelper.F(ln.Cy + 4.5)}\" text-anchor=\"middle\">{SvgHelper.Esc(lines[0])}</text>");
                    }
                    else
                    {
                        var startY = ln.Cy - (lines.Count - 1) * 7.5 + 4;
                        for (var i = 0; i < lines.Count; i++)
                        {
                            sb.Append($"<text class=\"fna\" x=\"{SvgHelper.F(ln.Cx)}\" y=\"{SvgHelper.F(startY + i * 16)}\" text-anchor=\"middle\">{SvgHelper.Esc(lines[i])}</text>");
                        }
                    }
                    break;
            }
        }

        foreach (var l in labels) sb.Append(l);
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string SanitizeId(string id) =>
        new(id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
}
