using System.Text;
using BizSpec.Core.Models;

namespace BizSpec.Core.Generation;

public sealed class StateMachineSvgRenderer
{
    private enum WallSide { Left, Right }

    // サイドメニューからのローカル遷移は、複合状態の内壁に置くメニューの印（≡）と、ラベルのない短い矢印で描く
    private const double MenuBadgeSize = 16;
    private const double MenuStubPad = 52;
    private const double MenuStubStep = 22;
    private const string MenuLegend = "サイドメニューから直接開ける画面";

    private sealed class ScreenBox
    {
        public required Screen Screen { get; init; }
        public required List<string> Lines { get; init; }
        public required List<ScreenTransition> InternalTransitions { get; init; }
        public int Col { get; set; }
        public int Slot { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double HeaderH { get; set; }
    }

    private static List<string> TransitionLines(ScreenTransition tr) =>
        string.IsNullOrWhiteSpace(tr.Effect)
            ? [tr.Event]
            : [tr.Event, $"/ {tr.Effect}"];

    private static double TransitionLabelWidth(ScreenTransition tr, double fontSize = 11.0) =>
        TransitionLines(tr).Max(l => SvgHelper.EstimateTextWidth(l, fontSize));

    public string Render(
        UserInterface ui,
        IReadOnlySet<string>? scopeTransitions = null,
        string? entryTransitionId = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null)
    {
        var isScoped = scopeTransitions is not null;

        // 1. Classify transitions by UML 2.5 semantics:
        //    - Composite internal transitions (from="*", to="*"): stay in current screen
        //    - Local transitions (from="*", to=screen): direct jump from composite inner border
        //    - Screen internal transitions (from=X, to=X): stay in screen X (no screen change)
        //    - Inter-screen transitions (from=X, to=Y, X!=Y): move between screens
        var commonInternal = ui.Transitions
            .Where(t => t.From == "*" && t.To == "*")
            .ToList();
        var localTransitions = ui.Transitions
            .Where(t => t.From == "*" && t.To != "*")
            .ToList();
        var screenInternalsByScreen = ui.Transitions
            .Where(t => t.From != "*" && t.To != "*" && string.Equals(t.From, t.To, StringComparison.Ordinal))
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var interScreenTransitions = ui.Transitions
            .Where(t => t.From != "*" && t.To != "*" && !string.Equals(t.From, t.To, StringComparison.Ordinal))
            .ToList();

        // 2. Build screen boxes (including internal transition compartment height/width for screens with self transitions)
        var boxes = new Dictionary<string, ScreenBox>(StringComparer.Ordinal);
        foreach (var sc in ui.Screens)
        {
            var lines = SvgHelper.WrapText(sc.Name, 12);
            var titleW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
            var internals = screenInternalsByScreen.TryGetValue(sc.Id, out var list) ? list : [];

            double w;
            double h;
            double headerH;
            if (internals.Count == 0)
            {
                w = Math.Clamp(titleW + 28, 152, 340);
                h = Math.Max(48, lines.Count * 16 + 24);
                headerH = h;
            }
            else
            {
                var maxInternalW = internals.Max(tr =>
                    TransitionLabelWidth(tr, 10.5) + (isScoped && tr.Id == entryTransitionId ? 44 : 0));
                w = Math.Clamp(Math.Max(titleW + 28, maxInternalW + 26), 176, 360);
                headerH = Math.Max(30, lines.Count * 16 + 14);
                double bodyH = 10;
                foreach (var tr in internals)
                {
                    bodyH += string.IsNullOrWhiteSpace(tr.Effect) ? 20 : 33;
                }
                h = headerH + bodyH;
            }

            boxes[sc.Id] = new ScreenBox
            {
                Screen = sc,
                Lines = lines,
                InternalTransitions = internals,
                W = w,
                H = h,
                HeaderH = headerH,
            };
        }

        // 3. Assign screens to 2 columns (Left = Col 0, Right = Col 1)
        AssignTwoColumns(ui, boxes, interScreenTransitions);

        var leftScreens = ui.Screens.Where(s => boxes[s.Id].Col == 0).OrderBy(s => boxes[s.Id].Slot).ToList();
        var rightScreens = ui.Screens.Where(s => boxes[s.Id].Col == 1).OrderBy(s => boxes[s.Id].Slot).ToList();
        var hasRightCol = rightScreens.Count > 0;
        var maxSlot = ui.Screens.Count > 0 ? ui.Screens.Max(s => boxes[s.Id].Slot) : 0;

        var leftColW = leftScreens.Count > 0 ? leftScreens.Max(s => boxes[s.Id].W) : 160;
        var rightColW = rightScreens.Count > 0 ? rightScreens.Max(s => boxes[s.Id].W) : 0;

        // 4. Classify inter-screen transitions
        var crossCol = new List<ScreenTransition>();
        var sameColAdj = new List<ScreenTransition>();
        var sameColLong = new List<ScreenTransition>();
        foreach (var tr in interScreenTransitions)
        {
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            if (f.Col != t.Col)
            {
                crossCol.Add(tr);
            }
            else if (Math.Abs(f.Slot - t.Slot) == 1)
            {
                sameColAdj.Add(tr);
            }
            else
            {
                sameColLong.Add(tr);
            }
        }

        // 5. Assign local transitions strictly to Left or Right inner border based on target screen's column
        var localWallMap = new Dictionary<string, WallSide>(StringComparer.Ordinal);
        foreach (var tr in localTransitions)
        {
            if (!boxes.TryGetValue(tr.To, out var b)) continue;
            localWallMap[tr.Id] = b.Col == 0 ? WallSide.Left : WallSide.Right;
        }
        var leftLocals = localTransitions.Where(t => localWallMap.TryGetValue(t.Id, out var w) && w == WallSide.Left).ToList();
        var rightLocals = localTransitions.Where(t => localWallMap.TryGetValue(t.Id, out var w) && w == WallSide.Right).ToList();

        // 6. Compute horizontal geometry
        var hasComposite = commonInternal.Count > 0 || localTransitions.Count > 0;
        const double compMarginX = 6;
        // Reserve left padding if left-column adjacent parallel edges place labels to the left
        var leftAdjExtraPad = 0.0;
        foreach (var grp in sameColAdj
            .Where(t => boxes[t.From].Col == 0)
            .GroupBy(t => string.CompareOrdinal(t.From, t.To) <= 0 ? (t.From, t.To) : (t.To, t.From)))
        {
            if (grp.Count() >= 2)
            {
                var maxLw = grp.Max(t => TransitionLabelWidth(t, 11.0));
                var needed = maxLw + 24.0 - leftColW / 2.0;
                if (needed > leftAdjExtraPad) leftAdjExtraPad = needed;
            }
        }

        var leftLocalPad = hasComposite
            ? Math.Max(leftLocals.Count > 0 ? MenuStubPad : 32.0, leftAdjExtraPad + 20.0)
            : 0.0;
        var rightLocalPad = hasComposite
            ? (rightLocals.Count > 0 ? MenuStubPad : 32.0)
            : 0.0;

        double longTrackExtraRight = 0;
        if (sameColLong.Count > 0)
        {
            var maxLongLabelW = sameColLong.Max(t => TransitionLabelWidth(t, 11.0));
            longTrackExtraRight = 22.0 + sameColLong.Count * 16.0 + maxLongLabelW + 28.0;
        }

        double centerGap = 0;
        if (hasRightCol)
        {
            centerGap = 210;
            foreach (var tr in crossCol)
            {
                var needed = TransitionLabelWidth(tr, 11.0) + 76;
                if (tr.Id == entryTransitionId) needed += 36;
                if (needed > centerGap) centerGap = needed;
            }
            if (longTrackExtraRight > centerGap)
            {
                centerGap = longTrackExtraRight + 16.0;
            }
        }

        var compX = compMarginX;
        var baseLeftX = Math.Max(isScoped ? 46.0 : 100.0, leftAdjExtraPad + 24.0);
        var leftColX = hasComposite ? compX + leftLocalPad : baseLeftX;
        var rightColX = hasRightCol ? leftColX + leftColW + centerGap : leftColX;
        var minContentRight = hasRightCol
            ? rightColX + rightColW
            : leftColX + leftColW + longTrackExtraRight;

        var minTotalW = minContentRight + (hasComposite ? rightLocalPad + compMarginX : 54);
        var internalCols = commonInternal.Count >= 5 ? 2 : 1;
        if (commonInternal.Count > 0)
        {
            var maxInternalW = commonInternal.Max(t =>
                SvgHelper.EstimateTextWidth(t.FormatLabel(), 11.5) + (isScoped && t.Id == entryTransitionId ? 54 : 18));
            var neededInternalW = compMarginX * 2 + 40 + internalCols * (maxInternalW + 24);
            if (neededInternalW > minTotalW) minTotalW = neededInternalW;
        }

        var totalW = Math.Max(minTotalW, 920);
        var compW = totalW - compMarginX * 2;
        // If totalW grew due to internal transition text width, center the two columns neatly within the composite box
        var actualContentSpan = minContentRight - leftColX;
        var innerSpan = compW - leftLocalPad - rightLocalPad;
        if (hasComposite && innerSpan > actualContentSpan + 2)
        {
            var extra = innerSpan - actualContentSpan;
            if (hasRightCol)
            {
                centerGap += extra;
                rightColX = leftColX + leftColW + centerGap;
            }
            else
            {
                leftColX += extra / 2.0;
            }
        }

        // 7. Compute vertical geometry
        const double frameTop = 4;
        const double compHeaderH = 28;
        const double internalRowH = 24;
        const double internalPadY = 10;
        var compY = frameTop + 4;
        var internalRows = commonInternal.Count > 0
            ? (int)Math.Ceiling(commonInternal.Count / (double)internalCols)
            : 0;
        var internalCompH = commonInternal.Count > 0
            ? internalPadY * 2 + internalRows * internalRowH
            : 0;
        var compSubTop = hasComposite ? compY + compHeaderH + internalCompH : frameTop;

        var topPad = !isScoped ? 68.0 : 30.0;
        const double baseMinSlotGap = 96; // comfortable vertical room for 2-line vertical labels between stacked boxes
        var maxAdjMultiplicity = sameColAdj
            .GroupBy(t => string.CompareOrdinal(t.From, t.To) <= 0 ? (t.From, t.To) : (t.To, t.From))
            .Select(g => g.Count())
            .DefaultIfEmpty(0)
            .Max();
        var minSlotGap = maxAdjMultiplicity >= 3 ? baseMinSlotGap + (maxAdjMultiplicity - 2) * 34.0 : baseMinSlotGap;

        var slotHeights = new double[maxSlot + 1];
        for (var s = 0; s <= maxSlot; s++)
        {
            var inSlot = ui.Screens.Where(sc => boxes[sc.Id].Slot == s).ToList();
            var h = inSlot.Count > 0 ? inSlot.Max(sc => boxes[sc.Id].H) : 48;

            // Ensure slot height accommodates parallel same-slot cross-column transitions
            var sameSlotCross = crossCol.Where(tr => boxes[tr.From].Slot == s && boxes[tr.To].Slot == s).ToList();
            if (sameSlotCross.Count >= 3)
            {
                var stepY = sameSlotCross.Any(tr => !string.IsNullOrWhiteSpace(tr.Effect)) ? 42.0 : 30.0;
                h = Math.Max(h, (sameSlotCross.Count - 1) * stepY + 34.0);
            }

            // Ensure slot height accommodates multiple local transitions targeting the same screen in this slot
            foreach (var sc in inSlot)
            {
                var scLocals = localTransitions.Where(t => string.Equals(t.To, sc.Id, StringComparison.Ordinal)).ToList();
                if (scLocals.Count >= 2)
                {
                    h = Math.Max(h, (scLocals.Count - 1) * MenuStubStep + 30.0);
                }
            }

            slotHeights[s] = h;
        }

        var slotCy = new double[maxSlot + 1];
        var curY = compSubTop + topPad;
        for (var s = 0; s <= maxSlot; s++)
        {
            slotCy[s] = curY + slotHeights[s] / 2.0;
            curY += slotHeights[s] + (s < maxSlot ? minSlotGap : 0);
        }

        foreach (var sc in ui.Screens)
        {
            var b = boxes[sc.Id];
            b.Cx = b.Col == 0 ? leftColX + leftColW / 2.0 : rightColX + rightColW / 2.0;
            b.Cy = slotCy[b.Slot];
        }

        var maxBoxBottom = boxes.Values.Count > 0 ? boxes.Values.Max(b => b.Cy + b.H / 2.0) : curY;
        var compBottom = maxBoxBottom + 32;
        var legendH = isScoped ? (highlightTransitions is not null ? 72 : 54) : 0;
        var totalH = compBottom + (isScoped ? legendH + 22 : (hasComposite ? 22 : 20));

        // 8. Scoped screens (include targets of local transitions and screens owning internal transitions in scope)
        var scopedScreens = new HashSet<string>(StringComparer.Ordinal);
        if (isScoped)
        {
            foreach (var tr in interScreenTransitions.Where(t => scopeTransitions!.Contains(t.Id)))
            {
                scopedScreens.Add(tr.From);
                scopedScreens.Add(tr.To);
            }
            foreach (var tr in localTransitions.Where(t => scopeTransitions!.Contains(t.Id)))
            {
                scopedScreens.Add(tr.To);
            }
            foreach (var kv in screenInternalsByScreen)
            {
                if (kv.Value.Any(t => scopeTransitions!.Contains(t.Id)))
                {
                    scopedScreens.Add(kv.Key);
                }
            }
        }

        var sb = new StringBuilder();
        var idSuffix = SanitizeId(ui.Id) + "__" + SanitizeId(entryTransitionId ?? "all") + (string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SanitizeId(markerSuffix));
        var mIn = $"min-{idSuffix}";
        var mOut = $"mout-{idSuffix}";
        var mUi = $"mui-{idSuffix}";
        var mHi = $"mhi-{idSuffix}";
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(ui.Name + " のステートマシン図")}\">");
        sb.Append("<defs>");
        sb.Append($"<marker id=\"{mIn}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmi\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append($"<marker id=\"{mOut}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmm\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append($"<marker id=\"{mUi}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmo\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append($"<marker id=\"{mHi}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fmhi\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");
        sb.Append("</defs>");

        // Composite State wrapper + UML 2.5 Internal Transition compartment
        if (hasComposite)
        {
            var compH = compBottom - compY;
            sb.Append($"<rect class=\"stm-comp\" x=\"{SvgHelper.F(compX)}\" y=\"{SvgHelper.F(compY)}\" width=\"{SvgHelper.F(compW)}\" height=\"{SvgHelper.F(compH)}\" rx=\"12\"/>");
            sb.Append($"<path class=\"stm-comp-hdr\" d=\"M{SvgHelper.F(compX + 12)},{SvgHelper.F(compY)} H{SvgHelper.F(compX + compW - 12)} Q{SvgHelper.F(compX + compW)},{SvgHelper.F(compY)} {SvgHelper.F(compX + compW)},{SvgHelper.F(compY + 12)} V{SvgHelper.F(compY + compHeaderH)} H{SvgHelper.F(compX)} V{SvgHelper.F(compY + 12)} Q{SvgHelper.F(compX)},{SvgHelper.F(compY)} {SvgHelper.F(compX + 12)},{SvgHelper.F(compY)} Z\"/>");
            sb.Append($"<text class=\"stm-comp-title\" x=\"{SvgHelper.F(compX + 14)}\" y=\"{SvgHelper.F(compY + 18.5)}\">{SvgHelper.Esc(ui.Name)}</text>");
            if (localTransitions.Count > 0)
            {
                var legendX = compX + compW - 14 - SvgHelper.EstimateTextWidth(MenuLegend, 11.0);
                sb.Append(MenuBadge(legendX - MenuBadgeSize - 6, compY + compHeaderH / 2.0, "stm-menu"));
                sb.Append($"<text class=\"stm-menu-lg\" x=\"{SvgHelper.F(legendX)}\" y=\"{SvgHelper.F(compY + 18.5)}\">{MenuLegend}</text>");
            }
            sb.Append($"<line class=\"stm-comp-div\" x1=\"{SvgHelper.F(compX)}\" y1=\"{SvgHelper.F(compY + compHeaderH)}\" x2=\"{SvgHelper.F(compX + compW)}\" y2=\"{SvgHelper.F(compY + compHeaderH)}\"/>");

            if (commonInternal.Count > 0)
            {
                sb.Append($"<line class=\"stm-comp-div\" x1=\"{SvgHelper.F(compX)}\" y1=\"{SvgHelper.F(compSubTop)}\" x2=\"{SvgHelper.F(compX + compW)}\" y2=\"{SvgHelper.F(compSubTop)}\"/>");

                var cellW = (compW - 36) / internalCols;
                for (var i = 0; i < commonInternal.Count; i++)
                {
                    var tr = commonInternal[i];
                    var colIdx = i / internalRows;
                    var rowIdx = i % internalRows;
                    var ix = compX + 16 + colIdx * (cellW + 8);
                    var iy = compY + compHeaderH + internalPadY + rowIdx * internalRowH;

                    var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
                    var isUncovered = inScope && coveredTransitions is not null && !coveredTransitions.Contains(tr.Id);
                    var isHi = highlightTransitions is not null && highlightTransitions.Contains(tr.Id);
                    var isDim = highlightTransitions is not null && !isHi;
                    var isEntry = isScoped && tr.Id == entryTransitionId;

                    if (isHi || isUncovered || (isScoped && inScope))
                    {
                        var bgCls = isHi
                            ? "stm-it-bg stm-it-hi"
                            : isUncovered
                                ? "stm-it-bg stm-it-uncovered"
                                : "stm-it-bg stm-it-in";
                        if (isDim) bgCls += " is-dimmed";
                        sb.Append($"<rect class=\"{bgCls}\" x=\"{SvgHelper.F(ix - 4)}\" y=\"{SvgHelper.F(iy)}\" width=\"{SvgHelper.F(cellW)}\" height=\"{SvgHelper.F(internalRowH - 3)}\" rx=\"4\"/>");
                    }

                    var tx = ix + 2;
                    if (isEntry)
                    {
                        var dotCls = isDim ? "fa2c is-dimmed" : "fa2c";
                        var entryCls = isDim ? "stm-ci-entry is-dimmed" : "stm-ci-entry";
                        sb.Append($"<circle class=\"{dotCls}\" cx=\"{SvgHelper.F(tx + 5)}\" cy=\"{SvgHelper.F(iy + 10.5)}\" r=\"4.5\"/>");
                        sb.Append($"<text class=\"{entryCls}\" x=\"{SvgHelper.F(tx + 14)}\" y=\"{SvgHelper.F(iy + 14.5)}\">始点</text>");
                        tx += 42;
                    }

                    var eventCls = isHi
                        ? "stm-it-ev stm-it-txt-hi"
                        : isScoped
                            ? (inScope ? "stm-it-ev stm-it-txt-in" : "stm-it-ev stm-it-txt-out")
                            : "stm-it-ev";
                    var effCls = isHi
                        ? "stm-it-ef stm-it-txt-hi"
                        : isScoped
                            ? (inScope ? "stm-it-ef stm-it-txt-in" : "stm-it-ef stm-it-txt-out")
                            : "stm-it-ef";
                    if (isDim)
                    {
                        eventCls += " is-dimmed";
                        effCls += " is-dimmed";
                    }

                    sb.Append($"<text x=\"{SvgHelper.F(tx)}\" y=\"{SvgHelper.F(iy + 14.5)}\">");
                    sb.Append($"<tspan class=\"{eventCls}\">{SvgHelper.Esc(tr.Event)}</tspan>");
                    if (!string.IsNullOrWhiteSpace(tr.Effect))
                    {
                        sb.Append($"<tspan class=\"{effCls}\"> / {SvgHelper.Esc(tr.Effect)}</tspan>");
                    }
                    sb.Append("</text>");
                }
            }
        }

        // Initial pseudostate (for UI overview diagram: above initial screen)
        if (!isScoped && boxes.TryGetValue(ui.InitialScreen, out var initBox))
        {
            var initY = initBox.Cy - initBox.H / 2.0 - 40;
            sb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(initBox.Cx)}\" cy=\"{SvgHelper.F(initY)}\" r=\"8\"/>");
            sb.Append(SvgHelper.PolylinePath([(initBox.Cx, initY + 8), (initBox.Cx, initBox.Cy - initBox.H / 2.0 - 2)], "fl", mUi));
        }

        var labels = new List<string>();
        var markers = new List<string>();

        // 同じ列の長い遷移のラベルをほかのラベルと重ならない位置に置くため、置いたラベルの範囲を記録する
        var labelRects = new List<(double X1, double Y1, double X2, double Y2)>();
        void AddTransitionLabel(double x, double y, List<string> lines, string mainCls, string effCls)
        {
            labels.Add(SvgHelper.LabelPillLines(x, y, lines, mainCls, effCls));
            labelRects.Add(LabelRect(x, y, lines));
        }

        string EdgeClass(string tid, bool inScope, bool isLocal = false)
        {
            var baseCls = isScoped ? (inScope ? "fl2" : "fo") : (isLocal ? "fl fl-local" : "fl");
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

        string EdgeMarker(string tid, bool inScope)
        {
            if (highlightTransitions is not null && highlightTransitions.Contains(tid)) return mHi;
            return isScoped ? (inScope ? mIn : mOut) : mUi;
        }

        string LabelMainClass(string tid, bool inScope)
        {
            if (highlightTransitions is not null)
            {
                return highlightTransitions.Contains(tid) ? "ft ft-hi" : "fs is-dimmed";
            }
            return inScope ? "ft" : "fs";
        }

        string LabelEffClass(string tid, bool inScope)
        {
            if (highlightTransitions is not null)
            {
                return highlightTransitions.Contains(tid) ? "ft-eff ft-hi" : "fs is-dimmed";
            }
            return inScope ? "ft-eff" : "fs";
        }

        // 0. UML 2.5 Local Transitions strictly from Left / Right inner borders (supports multiple local transitions per target)
        //    サイドメニューの操作名は矢印の先の画面名の言い換えになるため、図にはラベルを描かず、ツールチップと図の下の表で示す。
        var localGroupsByTarget = localTransitions
            .GroupBy(t => t.To, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var orderedLocals = highlightTransitions is null
            ? localTransitions
            : localTransitions.OrderBy(tr => highlightTransitions.Contains(tr.Id) ? 1 : 0).ToList();
        foreach (var tr in orderedLocals)
        {
            if (!boxes.TryGetValue(tr.To, out var b) || !localWallMap.TryGetValue(tr.Id, out var wall)) continue;
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var cls = EdgeClass(tr.Id, inScope, isLocal: true);
            var marker = EdgeMarker(tr.Id, inScope);

            var group = localGroupsByTarget[tr.To];
            var idxInGroup = group.IndexOf(tr);
            var groupCount = group.Count;
            var trackY = groupCount == 1
                ? b.Cy
                : b.Cy + (idxInGroup - (groupCount - 1) / 2.0) * MenuStubStep;
            var maxPortOffset = Math.Max(4.0, b.H / 2.0 - 10.0);
            var portY = groupCount == 1
                ? b.Cy
                : b.Cy + Math.Clamp((idxInGroup - (groupCount - 1) / 2.0) * (2.0 * maxPortOffset / Math.Max(1, groupCount - 1)), -maxPortOffset, maxPortOffset);

            double badgeX, x1, x2, crankX, entryX;
            if (wall == WallSide.Left)
            {
                badgeX = compX + 4;
                x1 = badgeX + MenuBadgeSize;
                x2 = b.Cx - b.W / 2.0 - 2;
                crankX = x2 - 14;
                entryX = x1 + 10;
            }
            else
            {
                badgeX = compX + compW - 4 - MenuBadgeSize;
                x1 = badgeX;
                x2 = b.Cx + b.W / 2.0 + 2;
                crankX = x2 + 14;
                entryX = x1 - 10;
            }
            List<(double X, double Y)> pts = Math.Abs(trackY - portY) < 1.0
                ? [(x1, trackY), (x2, trackY)]
                : [(x1, trackY), (crankX, trackY), (crankX, portY), (x2, portY)];

            var badgeCls = "stm-menu";
            if (isScoped && !inScope) badgeCls += " is-out";
            if (highlightTransitions is not null && !highlightTransitions.Contains(tr.Id)) badgeCls += " is-dimmed";
            sb.Append($"<g><title>{SvgHelper.Esc(string.Join(" ", TransitionLines(tr)))}</title>");
            sb.Append(SvgHelper.PolylinePath(pts, cls, marker, tr.Id));
            sb.Append(MenuBadge(badgeX, trackY, badgeCls));
            sb.Append("</g>");

            if (isScoped && tr.Id == entryTransitionId)
            {
                var dimEntry = highlightTransitions is not null && !highlightTransitions.Contains(tr.Id);
                markers.Add($"<circle class=\"{(dimEntry ? "fa2c is-dimmed" : "fa2c")}\" cx=\"{SvgHelper.F(entryX)}\" cy=\"{SvgHelper.F(trackY)}\" r=\"5.5\"/>");
                labels.Add(SvgHelper.LabelPill(entryX, trackY - 17, "始点", dimEntry ? "ft is-dimmed" : "ft"));
            }
        }

        // 1. Cross-column transitions (between Left Col 0 and Right Col 1 across center gap)
        var crossUndirectedGroups = crossCol
            .GroupBy(t => string.CompareOrdinal(t.From, t.To) <= 0 ? (t.From, t.To) : (t.To, t.From))
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(t => boxes[t.To].Col > boxes[t.From].Col ? 0 : 1).ToList());
        var crossDirectedGroups = crossCol
            .GroupBy(t => (t.From, t.To))
            .ToDictionary(g => g.Key, g => g.ToList());

        var orderedCross = highlightTransitions is null
            ? crossCol
            : crossCol.OrderBy(tr => highlightTransitions.Contains(tr.Id) ? 1 : 0).ToList();
        foreach (var tr in orderedCross)
        {
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var cls = EdgeClass(tr.Id, inScope);
            var marker = EdgeMarker(tr.Id, inScope);
            var mainCls = LabelMainClass(tr.Id, inScope);
            var effCls = LabelEffClass(tr.Id, inScope);
            var lines = TransitionLines(tr);
            var labelOffsetY = lines.Count > 1 ? 21.0 : 14.0;

            var forward = t.Col > f.Col;
            var hasReverse = crossCol.Any(o => o.From == tr.To && o.To == tr.From);
            var undirectedKey = string.CompareOrdinal(tr.From, tr.To) <= 0 ? (tr.From, tr.To) : (tr.To, tr.From);
            var pairList = crossUndirectedGroups[undirectedKey];
            var pairIdx = pairList.IndexOf(tr);
            var pairCount = pairList.Count;
            var dirList = crossDirectedGroups[(tr.From, tr.To)];
            var dirIdx = dirList.IndexOf(tr);
            var dirCount = dirList.Count;

            List<(double X, double Y)> pts;
            double lx, ly;
            if (f.Slot == t.Slot)
            {
                var x1 = forward ? f.Cx + f.W / 2.0 : f.Cx - f.W / 2.0;
                var x2 = forward ? t.Cx - t.W / 2.0 - 2 : t.Cx + t.W / 2.0 + 2;
                lx = (x1 + x2) / 2.0;

                if (pairCount == 1)
                {
                    var y = f.Cy;
                    pts = [(x1, y), (x2, y)];
                    ly = y - labelOffsetY;
                }
                else if (pairCount == 2)
                {
                    var isUpper = pairIdx == 0;
                    var y = f.Cy + (isUpper ? -15.0 : 15.0);
                    pts = [(x1, y), (x2, y)];
                    ly = isUpper ? y - labelOffsetY : y + labelOffsetY;
                }
                else
                {
                    var stepY = pairList.Any(p => !string.IsNullOrWhiteSpace(p.Effect)) ? 42.0 : 30.0;
                    var trackY = f.Cy + (pairIdx - (pairCount - 1) / 2.0) * stepY;
                    var minBoxH = Math.Min(f.H, t.H);
                    var maxPort = Math.Max(6.0, minBoxH / 2.0 - 8.0);
                    var portOffset = (pairIdx - (pairCount - 1) / 2.0) * (2.0 * maxPort / Math.Max(1, pairCount - 1));
                    var portY = f.Cy + Math.Clamp(portOffset, -maxPort, maxPort);
                    if (Math.Abs(trackY - portY) < 1.0)
                    {
                        pts = [(x1, trackY), (x2, trackY)];
                    }
                    else
                    {
                        var sign = forward ? 1.0 : -1.0;
                        var c1x = x1 + sign * 18.0;
                        var c2x = x2 - sign * 18.0;
                        pts = [(x1, portY), (c1x, portY), (c1x, trackY), (c2x, trackY), (c2x, portY), (x2, portY)];
                    }
                    ly = trackY;
                }
            }
            else if (forward)
            {
                var x1 = f.Cx + f.W / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                var baseYShift = hasReverse ? -15.0 : 0.0;
                var multiStep = lines.Count > 1 ? 38.0 : 28.0;
                var multiShift = dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * multiStep : 0.0;
                var y1 = f.Cy + (t.Cy < f.Cy ? -12 : 12) + (dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * 8.0 : 0.0);
                var y2 = t.Cy + baseYShift + multiShift;
                var portY2 = Math.Clamp(y2, t.Cy - t.H / 2.0 + 8.0, t.Cy + t.H / 2.0 - 8.0);
                var bendX = x1 + 26 + dirIdx * 12;
                pts = Math.Abs(y2 - portY2) < 1.0
                    ? [(x1, y1), (bendX, y1), (bendX, y2), (x2, y2)]
                    : [(x1, y1), (bendX, y1), (bendX, y2), (x2 - 14, y2), (x2 - 14, portY2), (x2, portY2)];
                lx = (bendX + x2) / 2.0;
                ly = dirCount > 1 ? y2 : y2 - labelOffsetY;
            }
            else
            {
                var x1 = f.Cx - f.W / 2.0;
                var x2 = t.Cx + t.W / 2.0 + 2;
                var baseYShift = hasReverse ? 15.0 : 0.0;
                var multiStep = lines.Count > 1 ? 38.0 : 28.0;
                var multiShift = dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * multiStep : 0.0;
                var y1 = f.Cy + baseYShift + multiShift;
                var portY1 = Math.Clamp(y1, f.Cy - f.H / 2.0 + 8.0, f.Cy + f.H / 2.0 - 8.0);
                var y2 = t.Cy + (f.Cy < t.Cy ? -10 : 10) + (dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * 8.0 : 0.0);
                var bendX = x2 + 34 + dirIdx * 12;
                pts = Math.Abs(y1 - portY1) < 1.0
                    ? [(x1, y1), (bendX, y1), (bendX, y2), (x2, y2)]
                    : [(x1, portY1), (x1 - 14, portY1), (x1 - 14, y1), (bendX, y1), (bendX, y2), (x2, y2)];
                lx = (x1 + bendX) / 2.0;
                ly = dirCount > 1 ? y1 : y1 + labelOffsetY;
            }

            sb.Append(SvgHelper.PolylinePath(pts, cls, marker, tr.Id));

            if (isScoped && tr.Id == entryTransitionId)
            {
                var dimEntry = highlightTransitions is not null && !highlightTransitions.Contains(tr.Id);
                var mx = pts[0].X + (forward ? 18 : -18);
                var my = pts[0].Y;
                markers.Add($"<circle class=\"{(dimEntry ? "fa2c is-dimmed" : "fa2c")}\" cx=\"{SvgHelper.F(mx)}\" cy=\"{SvgHelper.F(my)}\" r=\"5.5\"/>");
                labels.Add(SvgHelper.LabelPill(mx, my - 19, "始点", dimEntry ? "ft is-dimmed" : "ft"));
            }

            AddTransitionLabel(lx, ly, lines, mainCls, effCls);
        }

        // 2. Same-column adjacent-slot vertical transitions (supports multiple parallel transitions)
        var sameAdjGroups = sameColAdj
            .GroupBy(t => string.CompareOrdinal(t.From, t.To) <= 0 ? (t.From, t.To) : (t.To, t.From))
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(t => boxes[t.To].Slot > boxes[t.From].Slot ? 0 : 1).ToList());
        var orderedSameAdj = highlightTransitions is null
            ? sameColAdj
            : sameColAdj.OrderBy(tr => highlightTransitions.Contains(tr.Id) ? 1 : 0).ToList();
        foreach (var tr in orderedSameAdj)
        {
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var cls = EdgeClass(tr.Id, inScope);
            var marker = EdgeMarker(tr.Id, inScope);
            var mainCls = LabelMainClass(tr.Id, inScope);
            var effCls = LabelEffClass(tr.Id, inScope);
            var lines = TransitionLines(tr);

            var down = t.Slot > f.Slot;
            var adjKey = string.CompareOrdinal(tr.From, tr.To) <= 0 ? (tr.From, tr.To) : (tr.To, tr.From);
            var group = sameAdjGroups[adjKey];
            var idxInGroup = group.IndexOf(tr);
            var groupCount = group.Count;

            double xShift;
            if (groupCount == 1)
            {
                xShift = 0.0;
            }
            else if (groupCount == 2)
            {
                xShift = idxInGroup == 0 ? -22.0 : 22.0;
            }
            else
            {
                var maxOffset = Math.Max(22.0, Math.Min(f.W, t.W) / 2.0 - 16.0);
                var stepX = Math.Min(26.0, 2.0 * maxOffset / (groupCount - 1));
                xShift = (idxInGroup - (groupCount - 1) / 2.0) * stepX;
            }

            var x = f.Cx + xShift;
            var y1 = down ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
            var y2 = down ? t.Cy - t.H / 2.0 - 2 : t.Cy + t.H / 2.0 + 2;

            sb.Append(SvgHelper.PolylinePath([(x, y1), (x, y2)], cls, marker, tr.Id));

            if (isScoped && tr.Id == entryTransitionId)
            {
                var dimEntry = highlightTransitions is not null && !highlightTransitions.Contains(tr.Id);
                var my = y1 + (down ? 14 : -14);
                markers.Add($"<circle class=\"{(dimEntry ? "fa2c is-dimmed" : "fa2c")}\" cx=\"{SvgHelper.F(x)}\" cy=\"{SvgHelper.F(my)}\" r=\"5.5\"/>");
                labels.Add(SvgHelper.LabelPill(x + 26, my, "始点", dimEntry ? "ft is-dimmed" : "ft"));
            }

            var midY = (y1 + y2) / 2.0;
            double lx;
            double ly = midY;
            if (groupCount == 1)
            {
                lx = x;
            }
            else if (groupCount == 2)
            {
                var lw = TransitionLabelWidth(tr, 11.0);
                lx = idxInGroup == 0 ? x - lw / 2.0 - 12 : x + lw / 2.0 + 12;
            }
            else
            {
                var lw = TransitionLabelWidth(tr, 11.0);
                var placeLeft = idxInGroup < groupCount / 2;
                lx = placeLeft ? x - lw / 2.0 - 10 : x + lw / 2.0 + 10;
                var sideIndices = Enumerable.Range(0, groupCount).Where(i => (i < groupCount / 2) == placeLeft).ToList();
                var sidePos = sideIndices.IndexOf(idxInGroup);
                var sideStepY = lines.Count > 1 ? 34.0 : 24.0;
                ly = midY + (sidePos - (sideIndices.Count - 1) / 2.0) * sideStepY;
            }
            AddTransitionLabel(lx, ly, lines, mainCls, effCls);
        }

        // 3. Same-column long-span transitions routed cleanly via inner side of center channel
        var occupiedSlotsByCol = new Dictionary<int, HashSet<int>>
        {
            [0] = leftScreens.Select(s => boxes[s.Id].Slot).ToHashSet(),
            [1] = rightScreens.Select(s => boxes[s.Id].Slot).ToHashSet(),
        };
        var sameLongGroups = sameColLong
            .GroupBy(t => (t.From, t.To))
            .ToDictionary(g => g.Key, g => g.ToList());

        // 経路とラベルの位置は、強調表示による描画順の入れ替えに左右されないよう、定義順に決める
        var longRoutes = new (List<(double X, double Y)> Pts, double LaneX, double Y1, double Lx, double Ly)[sameColLong.Count];
        for (var i = 0; i < sameColLong.Count; i++)
        {
            var tr = sameColLong[i];
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var lines = TransitionLines(tr);

            var dirGroup = sameLongGroups[(tr.From, tr.To)];
            var dirIdx = dirGroup.IndexOf(tr);
            var dirCount = dirGroup.Count;

            var sideSign = f.Col == 0 ? 1.0 : -1.0; // Left col routes into center gap (+1), Right col routes into center gap (-1)
            var edgeXFrom = f.Cx + sideSign * (f.W / 2.0);
            var edgeXTo = t.Cx + sideSign * (t.W / 2.0 + 2.0);
            var laneBaseX = f.Col == 0
                ? leftColX + leftColW + 22.0 + i * 16.0
                : rightColX - 22.0 - i * 16.0;

            var portDelta = dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * 10.0 : 0.0;
            var y1 = Math.Clamp(f.Cy + (t.Cy < f.Cy ? -10 : 10) + portDelta, f.Cy - f.H / 2.0 + 8.0, f.Cy + f.H / 2.0 - 8.0);
            var y2 = Math.Clamp(t.Cy + (f.Cy < t.Cy ? -10 : 10) + portDelta, t.Cy - t.H / 2.0 + 8.0, t.Cy + t.H / 2.0 - 8.0);

            // If there is a cross-col transition on the same side of f/t, offset vertically to avoid overlapping endpoints
            if (dirCount == 1 && crossCol.Any(c => c.From == f.Screen.Id || c.To == f.Screen.Id))
            {
                y1 = f.Cy + (t.Cy < f.Cy ? -18 : 18);
            }
            if (dirCount == 1 && crossCol.Any(c => c.From == t.Screen.Id || c.To == t.Screen.Id))
            {
                y2 = t.Cy + (f.Cy < t.Cy ? -18 : 18);
            }

            var pts = new List<(double X, double Y)>
            {
                (edgeXFrom, y1),
                (laneBaseX, y1),
                (laneBaseX, y2),
                (edgeXTo, y2),
            };

            // Pick a clean vertical position for the label: prefer an intermediate slot where the opposite column is empty.
            // ほかのラベルと重なる場合は、反対の列が空いている別の段、画面と画面の間の高さの順に移す。
            var minS = Math.Min(f.Slot, t.Slot);
            var maxS = Math.Max(f.Slot, t.Slot);
            var oppCol = f.Col == 0 ? 1 : 0;
            var freeOppSlots = Enumerable.Range(minS + 1, Math.Max(0, maxS - minS - 1))
                .Where(s => !occupiedSlotsByCol[oppCol].Contains(s))
                .ToList();

            var labelW = TransitionLabelWidth(tr, 11.0);
            var labelStepY = lines.Count > 1 ? 36.0 : 26.0;
            var labelDeltaY = dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * labelStepY : 0.0;
            double LabelX(double gap) => f.Col == 0 ? laneBaseX + labelW / 2.0 + gap : laneBaseX - labelW / 2.0 - gap;
            var candidates = freeOppSlots.Select(s => (X: LabelX(12), Y: slotCy[s] + labelDeltaY)).ToList();
            if (candidates.Count == 0)
            {
                candidates.Add((LabelX(10), (y1 + y2) / 2.0 + labelDeltaY));
            }
            candidates.AddRange(Enumerable.Range(minS, maxS - minS)
                .Select(s => (X: LabelX(10), Y: (slotCy[s] + slotCy[s + 1]) / 2.0 + labelDeltaY)));
            var (lx, ly) = candidates.FirstOrDefault(
                c => !labelRects.Any(r => Overlaps(r, LabelRect(c.X, c.Y, lines))),
                candidates[0]);
            labelRects.Add(LabelRect(lx, ly, lines));

            longRoutes[i] = (pts, laneBaseX, y1, lx, ly);
        }

        var orderedLong = sameColLong
            .Select((tr, idx) => (Transition: tr, TrackIndex: idx))
            .OrderBy(x => highlightTransitions is not null && highlightTransitions.Contains(x.Transition.Id) ? 1 : 0)
            .ThenBy(x => x.TrackIndex)
            .ToList();

        foreach (var (tr, i) in orderedLong)
        {
            var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
            var route = longRoutes[i];
            sb.Append(SvgHelper.PolylinePath(route.Pts, EdgeClass(tr.Id, inScope), EdgeMarker(tr.Id, inScope), tr.Id));

            if (isScoped && tr.Id == entryTransitionId)
            {
                var dimEntry = highlightTransitions is not null && !highlightTransitions.Contains(tr.Id);
                markers.Add($"<circle class=\"{(dimEntry ? "fa2c is-dimmed" : "fa2c")}\" cx=\"{SvgHelper.F(route.LaneX)}\" cy=\"{SvgHelper.F(route.Y1)}\" r=\"5.5\"/>");
                labels.Add(SvgHelper.LabelPill(route.LaneX, route.Y1 - 17, "始点", dimEntry ? "ft is-dimmed" : "ft"));
            }

            labels.Add(SvgHelper.LabelPillLines(route.Lx, route.Ly, TransitionLines(tr), LabelMainClass(tr.Id, inScope), LabelEffClass(tr.Id, inScope)));
        }

        // 4. Draw screen boxes (substates) — including internal transition compartment when screen has self transitions
        foreach (var sc in ui.Screens)
        {
            var b = boxes[sc.Id];
            var active = !isScoped || scopedScreens.Contains(sc.Id);
            var rc = active ? "fb" : "fbo";
            var tc = active ? "fn" : "fno";
            var bx = b.Cx - b.W / 2.0;
            var by = b.Cy - b.H / 2.0;

            sb.Append($"<rect class=\"{rc}\" x=\"{SvgHelper.F(bx)}\" y=\"{SvgHelper.F(by)}\" width=\"{SvgHelper.F(b.W)}\" height=\"{SvgHelper.F(b.H)}\" rx=\"10\"/>");

            var titleCenterY = by + b.HeaderH / 2.0;
            if (b.Lines.Count == 1)
            {
                sb.Append($"<text class=\"{tc}\" x=\"{SvgHelper.F(b.Cx)}\" y=\"{SvgHelper.F(titleCenterY + 4.5)}\" text-anchor=\"middle\">{SvgHelper.Esc(b.Lines[0])}</text>");
            }
            else
            {
                var startY = titleCenterY - (b.Lines.Count - 1) * 7.5 + 4;
                for (var i = 0; i < b.Lines.Count; i++)
                {
                    sb.Append($"<text class=\"{tc}\" x=\"{SvgHelper.F(b.Cx)}\" y=\"{SvgHelper.F(startY + i * 16)}\" text-anchor=\"middle\">{SvgHelper.Esc(b.Lines[i])}</text>");
                }
            }

            if (b.InternalTransitions.Count > 0)
            {
                var divY = by + b.HeaderH;
                sb.Append($"<line class=\"stm-sub-div\" x1=\"{SvgHelper.F(bx)}\" y1=\"{SvgHelper.F(divY)}\" x2=\"{SvgHelper.F(bx + b.W)}\" y2=\"{SvgHelper.F(divY)}\"/>");

                var iy = divY + 5;
                foreach (var tr in b.InternalTransitions)
                {
                    var hasEff = !string.IsNullOrWhiteSpace(tr.Effect);
                    var itemH = hasEff ? 31.0 : 18.0;
                    var inScope = !isScoped || scopeTransitions!.Contains(tr.Id);
                    var isUncovered = inScope && coveredTransitions is not null && !coveredTransitions.Contains(tr.Id);
                    var isHi = highlightTransitions is not null && highlightTransitions.Contains(tr.Id);
                    var isDim = highlightTransitions is not null && !isHi;
                    var isEntry = isScoped && tr.Id == entryTransitionId;

                    if (isHi || isUncovered || (isScoped && inScope))
                    {
                        var bgCls = isHi
                            ? "stm-it-bg stm-it-hi"
                            : isUncovered
                                ? "stm-it-bg stm-it-uncovered"
                                : "stm-it-bg stm-it-in";
                        if (isDim) bgCls += " is-dimmed";
                        sb.Append($"<rect class=\"{bgCls}\" x=\"{SvgHelper.F(bx + 6)}\" y=\"{SvgHelper.F(iy)}\" width=\"{SvgHelper.F(b.W - 12)}\" height=\"{SvgHelper.F(itemH)}\" rx=\"4\"/>");
                    }

                    var tx = bx + 11;
                    if (isEntry)
                    {
                        var dotCls = isDim ? "fa2c is-dimmed" : "fa2c";
                        var entryCls = isDim ? "stm-ci-entry is-dimmed" : "stm-ci-entry";
                        sb.Append($"<circle class=\"{dotCls}\" cx=\"{SvgHelper.F(tx + 4)}\" cy=\"{SvgHelper.F(iy + 9)}\" r=\"4\"/>");
                        sb.Append($"<text class=\"{entryCls}\" x=\"{SvgHelper.F(tx + 12)}\" y=\"{SvgHelper.F(iy + 12.5)}\">始点</text>");
                        tx += 38;
                    }

                    var evCls = isHi
                        ? "stm-sub-ev stm-it-txt-hi"
                        : isScoped
                            ? (inScope ? "stm-sub-ev stm-it-txt-in" : "stm-sub-ev stm-it-txt-out")
                            : "stm-sub-ev";
                    var efCls = isHi
                        ? "stm-sub-ef stm-it-txt-hi"
                        : isScoped
                            ? (inScope ? "stm-sub-ef stm-it-txt-in" : "stm-sub-ef stm-it-txt-out")
                            : "stm-sub-ef";
                    if (isDim)
                    {
                        evCls += " is-dimmed";
                        efCls += " is-dimmed";
                    }

                    sb.Append($"<text class=\"{evCls}\" x=\"{SvgHelper.F(tx)}\" y=\"{SvgHelper.F(iy + 12.5)}\">{SvgHelper.Esc(tr.Event)}</text>");
                    if (hasEff)
                    {
                        sb.Append($"<text class=\"{efCls}\" x=\"{SvgHelper.F(bx + 11)}\" y=\"{SvgHelper.F(iy + 26)}\">/ {SvgHelper.Esc(tr.Effect)}</text>");
                    }

                    iy += itemH + 2;
                }
            }
        }

        foreach (var mk in markers) sb.Append(mk);
        foreach (var l in labels) sb.Append(l);

        // Legend for scoped user use case / scenario
        if (isScoped)
        {
            var ly = totalH - legendH - 8;
            var lx = totalW - 256;
            sb.Append($"<rect class=\"flg\" x=\"{SvgHelper.F(lx)}\" y=\"{SvgHelper.F(ly)}\" width=\"242\" height=\"{SvgHelper.F(legendH)}\" rx=\"4\"/>");
            sb.Append($"<path class=\"fl2\" d=\"M{SvgHelper.F(lx + 12)} {SvgHelper.F(ly + 17)} L{SvgHelper.F(lx + 48)} {SvgHelper.F(ly + 17)}\"/>");
            sb.Append($"<text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 21)}\">このユースケースの範囲</text>");
            sb.Append($"<circle class=\"fa2c\" cx=\"{SvgHelper.F(lx + 30)}\" cy=\"{SvgHelper.F(ly + 36)}\" r=\"5.5\"/>");
            sb.Append($"<text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 40)}\">始点となる画面遷移</text>");
            if (highlightTransitions is not null)
            {
                sb.Append($"<path class=\"fl is-highlighted\" d=\"M{SvgHelper.F(lx + 12)} {SvgHelper.F(ly + 55)} L{SvgHelper.F(lx + 48)} {SvgHelper.F(ly + 55)}\"/>");
                sb.Append($"<text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 59)}\">このシナリオの通過経路</text>");
            }
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void AssignTwoColumns(
        UserInterface ui,
        Dictionary<string, ScreenBox> boxes,
        List<ScreenTransition> interScreen)
    {
        if (ui.Screens.Count <= 1)
        {
            foreach (var sc in ui.Screens)
            {
                boxes[sc.Id].Col = 0;
                boxes[sc.Id].Slot = 0;
            }
            return;
        }

        var outMap = interScreen.GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(t => t.To).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var inMap = interScreen.GroupBy(t => t.To, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(t => t.From).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        // Identify right-column candidates:
        // - Isolated screens (no inter-screen transitions)
        // - Leaf detail screens (single incoming parent, and any outgoing edge only returns to that parent)
        var rightSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sc in ui.Screens)
        {
            if (string.Equals(sc.Id, ui.InitialScreen, StringComparison.Ordinal)) continue;
            var ins = inMap.TryGetValue(sc.Id, out var iList) ? iList : [];
            var outs = outMap.TryGetValue(sc.Id, out var oList) ? oList : [];

            if (ins.Count == 0 && outs.Count == 0)
            {
                rightSet.Add(sc.Id);
            }
            else if (ins.Count == 1 && outs.All(target => string.Equals(target, ins[0], StringComparison.Ordinal)))
            {
                rightSet.Add(sc.Id);
            }
        }

        // Fallback for pure linear/cyclic chains with no leaf/isolated screens: split by BFS parity
        if (rightSet.Count == 0)
        {
            var depth = new Dictionary<string, int>(StringComparer.Ordinal);
            var q = new Queue<string>();
            if (boxes.ContainsKey(ui.InitialScreen))
            {
                depth[ui.InitialScreen] = 0;
                q.Enqueue(ui.InitialScreen);
            }
            while (q.Count > 0)
            {
                var u = q.Dequeue();
                if (!outMap.TryGetValue(u, out var outs)) continue;
                foreach (var v in outs)
                {
                    if (depth.TryAdd(v, depth[u] + 1)) q.Enqueue(v);
                }
            }
            var idx = 0;
            foreach (var sc in ui.Screens)
            {
                var d = depth.TryGetValue(sc.Id, out var dv) ? dv : idx;
                if (d % 2 == 1) rightSet.Add(sc.Id);
                idx++;
            }
        }

        // Left column ordering: keep declaration/flow order starting from initial_screen
        var leftIds = ui.Screens.Where(s => !rightSet.Contains(s.Id)).Select(s => s.Id).ToList();
        if (leftIds.Contains(ui.InitialScreen))
        {
            leftIds.Remove(ui.InitialScreen);
            leftIds.Insert(0, ui.InitialScreen);
        }

        for (var i = 0; i < leftIds.Count; i++)
        {
            boxes[leftIds[i]].Col = 0;
            boxes[leftIds[i]].Slot = i;
        }

        // Right column ordering: align each screen to its connected left-column partner's slot when available
        var usedRightSlots = new HashSet<int>();
        var rightConnected = new List<(string Id, int TargetSlot)>();
        var rightIsolated = new List<string>();

        foreach (var sc in ui.Screens.Where(s => rightSet.Contains(s.Id)))
        {
            var partners = new List<int>();
            if (inMap.TryGetValue(sc.Id, out var ins))
            {
                partners.AddRange(ins.Where(p => !rightSet.Contains(p)).Select(p => boxes[p].Slot));
            }
            if (outMap.TryGetValue(sc.Id, out var outs))
            {
                partners.AddRange(outs.Where(p => !rightSet.Contains(p)).Select(p => boxes[p].Slot));
            }
            if (partners.Count > 0)
            {
                rightConnected.Add((sc.Id, (int)Math.Round(partners.Average())));
            }
            else
            {
                rightIsolated.Add(sc.Id);
            }
        }

        foreach (var (id, target) in rightConnected.OrderBy(x => x.TargetSlot))
        {
            var slot = target;
            while (usedRightSlots.Contains(slot)) slot++;
            usedRightSlots.Add(slot);
            boxes[id].Col = 1;
            boxes[id].Slot = slot;
        }

        foreach (var id in rightIsolated)
        {
            var slot = 0;
            while (usedRightSlots.Contains(slot)) slot++;
            usedRightSlots.Add(slot);
            boxes[id].Col = 1;
            boxes[id].Slot = slot;
        }
    }

    private static (double X1, double Y1, double X2, double Y2) LabelRect(double x, double y, IReadOnlyList<string> lines)
    {
        var (w, h) = SvgHelper.LabelPillSize(lines);
        return (x - w / 2.0, y - h / 2.0, x + w / 2.0, y + h / 2.0);
    }

    private static bool Overlaps((double X1, double Y1, double X2, double Y2) a, (double X1, double Y1, double X2, double Y2) b) =>
        a.X1 < b.X2 && b.X1 < a.X2 && a.Y1 < b.Y2 && b.Y1 < a.Y2;

    // メニューの印（≡）。x は左端、cy は中心の y
    private static string MenuBadge(double x, double cy, string cssClass)
    {
        var x1 = SvgHelper.F(x + 4);
        var x2 = SvgHelper.F(x + 12);
        return $"<g class=\"{cssClass}\"><rect x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(cy - MenuBadgeSize / 2.0)}\" width=\"{SvgHelper.F(MenuBadgeSize)}\" height=\"{SvgHelper.F(MenuBadgeSize)}\" rx=\"3\"/>"
            + $"<path d=\"M{x1} {SvgHelper.F(cy - 4)} H{x2} M{x1} {SvgHelper.F(cy)} H{x2} M{x1} {SvgHelper.F(cy + 4)} H{x2}\"/></g>";
    }

    private static string SanitizeId(string id) =>
        new(id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
}
