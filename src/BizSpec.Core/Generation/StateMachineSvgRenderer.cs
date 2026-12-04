using System.Text;
using BizSpec.Core.Models;

namespace BizSpec.Core.Generation;

public sealed class StateMachineSvgRenderer
{
    private sealed class ScreenBox
    {
        public required Screen Screen { get; init; }
        public required List<string> Lines { get; init; }
        public int Col { get; set; }
        public int Row { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    public string Render(
        UserInterface ui,
        IReadOnlySet<string>? scopeTransitions = null,
        string? entryTransitionId = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null)
    {
        var isScoped = scopeTransitions is not null;
        var boxes = new Dictionary<string, ScreenBox>(StringComparer.Ordinal);
        foreach (var sc in ui.Screens)
        {
            var lines = SvgHelper.WrapText(sc.Name, 12);
            var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
            boxes[sc.Id] = new ScreenBox
            {
                Screen = sc,
                Lines = lines,
                W = Math.Clamp(maxW + 28, 148, 210),
                H = lines.Count > 1 ? 60 : 48,
            };
        }

        // BFS from initial_screen to arrange screens left-to-right
        var adj = ui.Transitions.GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var q = new Queue<string>();
        if (boxes.ContainsKey(ui.InitialScreen))
        {
            boxes[ui.InitialScreen].Col = 0;
            visited.Add(ui.InitialScreen);
            q.Enqueue(ui.InitialScreen);
        }
        while (q.Count > 0)
        {
            var u = q.Dequeue();
            if (!adj.TryGetValue(u, out var outs)) continue;
            foreach (var tr in outs)
            {
                if (visited.Add(tr.To))
                {
                    boxes[tr.To].Col = boxes[u].Col + 1;
                    q.Enqueue(tr.To);
                }
            }
        }
        foreach (var sc in ui.Screens.Where(s => !visited.Contains(s.Id))) boxes[sc.Id].Col = 0;

        var byCol = ui.Screens.GroupBy(s => boxes[s.Id].Col).OrderBy(g => g.Key).ToList();
        var maxCol = byCol.Count > 0 ? byCol[^1].Key : 0;
        var colWidths = new double[maxCol + 1];
        foreach (var grp in byCol)
        {
            var list = grp.ToList();
            for (var r = 0; r < list.Count; r++) boxes[list[r].Id].Row = r;
            colWidths[grp.Key] = list.Max(s => boxes[s.Id].W);
        }

        // Classify transitions: self-loops, adjacent-column, and long-span
        var selfLoops = new List<ScreenTransition>();
        var longTop = new List<ScreenTransition>();
        var longBottom = new List<ScreenTransition>();
        var adjacent = new List<ScreenTransition>();
        foreach (var tr in ui.Transitions)
        {
            if (string.Equals(tr.From, tr.To, StringComparison.Ordinal))
            {
                selfLoops.Add(tr);
                continue;
            }
            var dc = boxes[tr.To].Col - boxes[tr.From].Col;
            if (Math.Abs(dc) == 1)
            {
                adjacent.Add(tr);
            }
            else if (boxes[tr.From].Row == 0 && boxes[tr.To].Row == 0 && dc > 1)
            {
                longTop.Add(tr);
            }
            else
            {
                longBottom.Add(tr);
            }
        }

        // Dynamic column gaps based on adjacent transition label widths
        const double minColGap = 136;
        var colGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++)
        {
            double gap = minColGap;
            foreach (var tr in adjacent)
            {
                var minC = Math.Min(boxes[tr.From].Col, boxes[tr.To].Col);
                if (minC == c)
                {
                    var needed = SvgHelper.EstimateTextWidth(tr.Event, 11.5) + 46;
                    if (tr.Id == entryTransitionId) needed += 36;
                    if (needed > gap) gap = needed;
                }
            }
            colGaps[c] = gap;
        }

        const double frameTop = 34;
        const double trackSpacing = 32;
        var hasTopSelfLoop = selfLoops.Any(tr => boxes[tr.From].Row == 0);
        var topTrackSpace = Math.Max(longTop.Count > 0 ? longTop.Count * trackSpacing + 22 : 18, hasTopSelfLoop ? 56 : 18);
        var bottomTrackSpace = longBottom.Count > 0 ? longBottom.Count * trackSpacing + 26 : 18;

        const double startX = 44;
        const double rowStep = 156;
        var maxRows = byCol.Count > 0 ? byCol.Max(g => g.Count()) : 1;

        double curX = isScoped ? 46 : startX + 66;
        foreach (var grp in byCol)
        {
            var list = grp.ToList();
            var c = grp.Key;
            var colW = colWidths[c];
            var startY = frameTop + topTrackSpace + 34 + ((maxRows - list.Count) * rowStep) / 2.0;
            for (var r = 0; r < list.Count; r++)
            {
                var b = boxes[list[r].Id];
                b.Cx = curX + colW / 2.0;
                b.Cy = startY + r * rowStep;
            }
            curX += colW + (c < maxCol ? colGaps[c] : 0);
        }

        var contentBottom = frameTop + topTrackSpace + 34 + (maxRows - 1) * rowStep + 52;
        var totalW = Math.Max(curX + 54, 480);
        var totalH = contentBottom + bottomTrackSpace + (isScoped ? 74 : 20);

        var scopedScreens = new HashSet<string>(StringComparer.Ordinal);
        if (isScoped)
        {
            foreach (var tr in ui.Transitions.Where(t => scopeTransitions!.Contains(t.Id)))
            {
                scopedScreens.Add(tr.From);
                scopedScreens.Add(tr.To);
            }
        }

        var sb = new StringBuilder();
        var idSuffix = SanitizeId(ui.Id + (entryTransitionId ?? "") + (string.IsNullOrEmpty(markerSuffix) ? "" : "-" + markerSuffix));
        var mIn = $"min-{idSuffix}";
        var mOut = $"mout-{idSuffix}";
        var mUi = $"mui-{idSuffix}";
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(ui.Name + " のステートマシン図")}\">");
        sb.Append("<defs>");
        sb.Append($"<marker id=\"{mIn}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmi\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append($"<marker id=\"{mOut}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmm\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append($"<marker id=\"{mUi}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmo\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append("</defs>");

        // Frame
        var frameTitle = $"stm {ui.Name}";
        var tabW = Math.Max(SvgHelper.EstimateTextWidth(frameTitle, 12) + 28, 160);
        sb.Append($"<rect class=\"ffr\" x=\"1\" y=\"1\" width=\"{SvgHelper.F(totalW - 2)}\" height=\"{SvgHelper.F(totalH - 2)}\"/>");
        sb.Append($"<polygon class=\"fft\" points=\"1,1 {SvgHelper.F(tabW)},1 {SvgHelper.F(tabW)},18 {SvgHelper.F(tabW - 12)},29 1,29\"/>");
        sb.Append($"<text class=\"ffn\" x=\"10\" y=\"19\">{SvgHelper.Esc(frameTitle)}</text>");

        // Initial pseudostate (for UI overview diagram)
        if (!isScoped && boxes.TryGetValue(ui.InitialScreen, out var initBox))
        {
            sb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(startX)}\" cy=\"{SvgHelper.F(initBox.Cy)}\" r=\"9\"/>");
            sb.Append(SvgHelper.PolylinePath([(startX + 9, initBox.Cy), (initBox.Cx - initBox.W / 2.0 - 2, initBox.Cy)], "fl", mUi));
        }

        var labels = new List<string>();
        var markers = new List<string>();

        string EdgeClass(string tid, bool inScope)
        {
            var baseCls = isScoped ? (inScope ? "fl2" : "fo") : "fl";
            if (inScope && coveredTransitions is not null && !coveredTransitions.Contains(tid))
            {
                baseCls += " fl-uncovered";
            }
            if (highlightTransitions is not null)
            {
                baseCls += highlightTransitions.Contains(tid) ? " is-highlighted" : " is-dimmed";
            }
            return baseCls;
        }

        // 1. Adjacent-column transitions
        foreach (var tr in adjacent)
        {
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var cls = EdgeClass(tr.Id, inScope);
            var marker = isScoped ? (inScope ? mIn : mOut) : mUi;

            var forward = t.Col > f.Col;
            var hasReverse = adjacent.Any(o => o.From == tr.To && o.To == tr.From);
            var yShift = hasReverse ? (forward ? -13 : 13) : 0;

            List<(double X, double Y)> pts;
            double lx, ly;

            if (Math.Abs(f.Cy - t.Cy) < 1.0)
            {
                var x1 = forward ? f.Cx + f.W / 2.0 : f.Cx - f.W / 2.0;
                var x2 = forward ? t.Cx - t.W / 2.0 - 2 : t.Cx + t.W / 2.0 + 2;
                var y = f.Cy + yShift;
                pts = [(x1, y), (x2, y)];
                lx = (x1 + x2) / 2.0;
                ly = forward ? y - 14 : y + 15;
            }
            else if (forward)
            {
                var x1 = f.Cx + f.W / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                var y1 = f.Cy + (t.Cy < f.Cy ? -10 : 10);
                var y2 = t.Cy + yShift;
                var bendX = x1 + 18;
                pts = [(x1, y1), (bendX, y1), (bendX, y2), (x2, y2)];
                lx = (bendX + x2) / 2.0;
                ly = y2 - 14;
            }
            else
            {
                var x1 = f.Cx - f.W / 2.0;
                var x2 = t.Cx + t.W / 2.0 + 2;
                var y1 = f.Cy + yShift;
                var y2 = t.Cy + (f.Cy < t.Cy ? -6 : 6);
                var bendX = x2 + 28;
                pts = [(x1, y1), (bendX, y1), (bendX, y2), (x2, y2)];
                lx = (x1 + bendX) / 2.0;
                ly = y1 + 15;
            }

            sb.Append(SvgHelper.PolylinePath(pts, cls, marker, tr.Id));

            if (isScoped && tr.Id == entryTransitionId)
            {
                var mx = pts[0].X + 18;
                var my = pts[0].Y;
                markers.Add($"<circle class=\"fa2c\" cx=\"{SvgHelper.F(mx)}\" cy=\"{SvgHelper.F(my)}\" r=\"6\"/>");
                labels.Add(SvgHelper.LabelPill(mx, my - 19, "始点", "ft"));
                lx = Math.Max(lx + 14, mx + SvgHelper.EstimateTextWidth(tr.Event, 11.5) / 2.0 + 28);
            }

            labels.Add(SvgHelper.LabelPill(lx, ly, tr.Event, inScope ? "ft" : "fs"));
        }

        // 2. Self-loop transitions (routed neatly above each screen box)
        for (var i = 0; i < selfLoops.Count; i++)
        {
            var tr = selfLoops[i];
            var b = boxes[tr.From];
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var cls = EdgeClass(tr.Id, inScope);
            var marker = isScoped ? (inScope ? mIn : mOut) : mUi;

            var loopH = 30.0;
            var x1 = b.Cx - 24;
            var x2 = b.Cx + 24;
            var topY = b.Cy - b.H / 2.0;
            var apexY = topY - loopH;
            var pts = new List<(double X, double Y)>
            {
                (x1, topY),
                (x1, apexY),
                (x2, apexY),
                (x2, topY - 2),
            };
            sb.Append(SvgHelper.PolylinePath(pts, cls, marker, tr.Id));
            labels.Add(SvgHelper.LabelPill(b.Cx, apexY - 12, tr.Event, inScope ? "ft" : "fs"));
        }

        // 3. Long-span transitions routed cleanly via dedicated top/bottom tracks
        RouteLongTransitions(sb, labels, boxes, longTop, isTop: true, baseY: frameTop + 16, trackSpacing, isScoped, scopeTransitions, coveredTransitions, highlightTransitions, mIn, mOut, mUi);
        RouteLongTransitions(sb, labels, boxes, longBottom, isTop: false, baseY: contentBottom + 20, trackSpacing, isScoped, scopeTransitions, coveredTransitions, highlightTransitions, mIn, mOut, mUi);

        // 3. Draw screen boxes
        foreach (var sc in ui.Screens)
        {
            var b = boxes[sc.Id];
            var active = !isScoped || scopedScreens.Contains(sc.Id);
            var rc = active ? "fb" : "fbo";
            var tc = active ? "fn" : "fno";
            sb.Append($"<rect class=\"{rc}\" x=\"{SvgHelper.F(b.Cx - b.W / 2.0)}\" y=\"{SvgHelper.F(b.Cy - b.H / 2.0)}\" width=\"{SvgHelper.F(b.W)}\" height=\"{SvgHelper.F(b.H)}\" rx=\"10\"/>");
            if (b.Lines.Count == 1)
            {
                sb.Append($"<text class=\"{tc}\" x=\"{SvgHelper.F(b.Cx)}\" y=\"{SvgHelper.F(b.Cy + 4.5)}\" text-anchor=\"middle\">{SvgHelper.Esc(b.Lines[0])}</text>");
            }
            else
            {
                var startY = b.Cy - (b.Lines.Count - 1) * 7.5 + 4;
                for (var i = 0; i < b.Lines.Count; i++)
                {
                    sb.Append($"<text class=\"{tc}\" x=\"{SvgHelper.F(b.Cx)}\" y=\"{SvgHelper.F(startY + i * 16)}\" text-anchor=\"middle\">{SvgHelper.Esc(b.Lines[i])}</text>");
                }
            }
        }

        foreach (var mk in markers) sb.Append(mk);
        foreach (var l in labels) sb.Append(l);

        // Legend for scoped user use case
        if (isScoped)
        {
            var ly = totalH - 60;
            var lx = totalW - 252;
            sb.Append($"<rect class=\"flg\" x=\"{SvgHelper.F(lx)}\" y=\"{SvgHelper.F(ly)}\" width=\"238\" height=\"50\" rx=\"4\"/>");
            sb.Append($"<path class=\"fl2\" d=\"M{SvgHelper.F(lx + 12)} {SvgHelper.F(ly + 17)} L{SvgHelper.F(lx + 48)} {SvgHelper.F(ly + 17)}\"/>");
            sb.Append($"<text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 21)}\">このユースケースの範囲</text>");
            sb.Append($"<circle class=\"fa2c\" cx=\"{SvgHelper.F(lx + 30)}\" cy=\"{SvgHelper.F(ly + 36)}\" r=\"5.5\"/>");
            sb.Append($"<text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 40)}\">始点となる画面遷移</text>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void RouteLongTransitions(
        StringBuilder sb,
        List<string> labels,
        Dictionary<string, ScreenBox> boxes,
        List<ScreenTransition> list,
        bool isTop,
        double baseY,
        double trackSpacing,
        bool isScoped,
        IReadOnlySet<string>? scopeTransitions,
        IReadOnlySet<string>? coveredTransitions,
        IReadOnlySet<string>? highlightTransitions,
        string mIn,
        string mOut,
        string mUi)
    {
        for (var i = 0; i < list.Count; i++)
        {
            var tr = list[i];
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var cls = isScoped ? (inScope ? "fl2 fl-sub" : "fo") : "fl fl-sub";
            if (inScope && coveredTransitions is not null && !coveredTransitions.Contains(tr.Id))
            {
                cls += " fl-uncovered";
            }
            if (highlightTransitions is not null)
            {
                cls += highlightTransitions.Contains(tr.Id) ? " is-highlighted" : " is-dimmed";
            }
            var marker = isScoped ? (inScope ? mIn : mOut) : mUi;

            var trackY = baseY + i * trackSpacing;
            var sameTarget = list.Count(x => x.To == tr.To);
            var idxTarget = list.Take(i).Count(x => x.To == tr.To);
            var targetOffset = sameTarget > 1 ? (idxTarget - (sameTarget - 1) / 2.0) * 28 : 0;

            var sameSource = list.Count(x => x.From == tr.From);
            var idxSource = list.Take(i).Count(x => x.From == tr.From);
            var sourceOffset = sameSource > 1 ? (idxSource - (sameSource - 1) / 2.0) * 28 : 0;

            var x1 = f.Cx + sourceOffset;
            var y1 = isTop ? f.Cy - f.H / 2.0 : f.Cy + f.H / 2.0;
            var x2 = t.Cx + targetOffset;
            var y2 = isTop ? t.Cy - t.H / 2.0 - 2 : t.Cy + t.H / 2.0 + 2;

            var pts = new List<(double X, double Y)>
            {
                (x1, y1),
                (x1, trackY),
                (x2, trackY),
                (x2, y2),
            };
            sb.Append(SvgHelper.PolylinePath(pts, cls, marker, tr.Id));
            labels.Add(SvgHelper.LabelPill((x1 + x2) / 2.0, trackY, tr.Event, inScope ? "ft" : "fs"));
        }
    }

    private static string SanitizeId(string id) =>
        new(id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
}
