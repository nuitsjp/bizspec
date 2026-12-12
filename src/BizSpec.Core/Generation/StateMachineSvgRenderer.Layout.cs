using BizSpec.Core.Models;

namespace BizSpec.Core.Generation;

public sealed partial class StateMachineSvgRenderer
{
    private enum WallSide { Left, Right }

    // サイドメニューからのローカル遷移は、複合状態の内壁に置くメニューの印（≡）と、ラベルのない短い矢印で描く
    private const double MenuBadgeSize = 16;
    private const double MenuStubPad = 52;
    private const double MenuStubStep = 22;
    private const string MenuLegend = "サイドメニューから直接開ける画面";

    internal sealed class ScreenBox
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

    internal sealed record RoutedLocalEdge(
        ScreenTransition Transition,
        List<(double X, double Y)> Points,
        double BadgeX,
        double TrackY,
        double EntryX,
        string Tooltip,
        int Order);

    internal sealed record RoutedTransitionEdge(
        ScreenTransition Transition,
        List<(double X, double Y)> Points,
        IReadOnlyList<string> Lines,
        double LabelX,
        double LabelY,
        double EntryX,
        double EntryY,
        double EntryLabelX,
        double EntryLabelY,
        int Order);

    internal sealed class PreparedLayout
    {
        public required UserInterface Ui { get; init; }
        public required bool IsScoped { get; init; }
        public string? EntryTransitionId { get; init; }
        public double TotalW { get; init; }
        public double CompX { get; init; }
        public double CompY { get; init; }
        public double CompW { get; init; }
        public double CompBottom { get; init; }
        public double CompHeaderH { get; init; }
        public double CompSubTop { get; init; }
        public double InternalPadY { get; init; }
        public double InternalRowH { get; init; }
        public int InternalCols { get; init; }
        public int InternalRows { get; init; }
        public bool HasComposite { get; init; }
        public IReadOnlyList<ScreenTransition> CommonInternal { get; init; } = [];
        public IReadOnlyList<ScreenTransition> LocalTransitions { get; init; } = [];
        public IReadOnlyList<ScreenTransition> InterScreenTransitions { get; init; } = [];
        public Dictionary<string, List<ScreenTransition>> ScreenInternalsByScreen { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, ScreenBox> Boxes { get; init; } = new(StringComparer.Ordinal);
        public IReadOnlyList<RoutedLocalEdge> LocalRoutes { get; init; } = [];
        public IReadOnlyList<RoutedTransitionEdge> CrossRoutes { get; init; } = [];
        public IReadOnlyList<RoutedTransitionEdge> SameAdjRoutes { get; init; } = [];
        public IReadOnlyList<RoutedTransitionEdge> SameLongRoutes { get; init; } = [];
    }

    internal PreparedLayout Prepare(UserInterface ui, bool isScoped, string? entryTransitionId = null)
    {
        // 1. Classify transitions by UML 2.5 semantics
        var commonInternal = new List<ScreenTransition>();
        var localTransitions = new List<ScreenTransition>();
        var screenInternalsByScreen = new Dictionary<string, List<ScreenTransition>>(StringComparer.Ordinal);
        var interScreenTransitions = new List<ScreenTransition>();
        var linesCache = new Dictionary<string, string[]>(ui.Transitions.Count, StringComparer.Ordinal);
        var widthCache = new Dictionary<string, double>(ui.Transitions.Count, StringComparer.Ordinal);

        string[] GetLines(ScreenTransition tr)
        {
            if (!linesCache.TryGetValue(tr.Id, out var lines))
            {
                lines = string.IsNullOrWhiteSpace(tr.Effect)
                    ? [tr.Event]
                    : [tr.Event, $"/ {tr.Effect}"];
                linesCache[tr.Id] = lines;
            }
            return lines;
        }

        double GetLabelWidth(ScreenTransition tr, double fontSize = 11.0)
        {
            if (fontSize == 11.0 && widthCache.TryGetValue(tr.Id, out var cached)) return cached;
            var lines = GetLines(tr);
            var max = 0.0;
            for (var i = 0; i < lines.Length; i++)
            {
                var w = SvgHelper.EstimateTextWidth(lines[i], fontSize);
                if (w > max) max = w;
            }
            if (fontSize == 11.0) widthCache[tr.Id] = max;
            return max;
        }

        foreach (var t in ui.Transitions)
        {
            if (t.From == "*")
            {
                if (t.To == "*") commonInternal.Add(t);
                else localTransitions.Add(t);
            }
            else if (t.To != "*")
            {
                if (string.Equals(t.From, t.To, StringComparison.Ordinal))
                {
                    if (!screenInternalsByScreen.TryGetValue(t.From, out var list))
                        screenInternalsByScreen[t.From] = list = [];
                    list.Add(t);
                }
                else
                {
                    interScreenTransitions.Add(t);
                }
            }
        }

        // 2. Build screen boxes
        var boxes = new Dictionary<string, ScreenBox>(ui.Screens.Count, StringComparer.Ordinal);
        foreach (var sc in ui.Screens)
        {
            var lines = SvgHelper.WrapText(sc.Name, 12);
            var titleW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
            var internals = screenInternalsByScreen.TryGetValue(sc.Id, out var list) ? list : [];

            double w, h, headerH;
            if (internals.Count == 0)
            {
                w = Math.Clamp(titleW + 28, 152, 340);
                h = Math.Max(48, lines.Count * 16 + 24);
                headerH = h;
            }
            else
            {
                var maxInternalW = internals.Max(tr =>
                    GetLabelWidth(tr, 10.5) + (isScoped && tr.Id == entryTransitionId ? 44 : 0));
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
            if (f.Col != t.Col) crossCol.Add(tr);
            else if (Math.Abs(f.Slot - t.Slot) == 1) sameColAdj.Add(tr);
            else sameColLong.Add(tr);
        }

        // 5. Assign local transitions strictly to Left or Right inner border
        var localWallMap = new Dictionary<string, WallSide>(localTransitions.Count, StringComparer.Ordinal);
        var leftLocalsCount = 0;
        var rightLocalsCount = 0;
        var localGroupsByTarget = new Dictionary<string, List<ScreenTransition>>(StringComparer.Ordinal);
        foreach (var tr in localTransitions)
        {
            if (!boxes.TryGetValue(tr.To, out var b)) continue;
            var wall = b.Col == 0 ? WallSide.Left : WallSide.Right;
            localWallMap[tr.Id] = wall;
            if (wall == WallSide.Left) leftLocalsCount++; else rightLocalsCount++;
            if (!localGroupsByTarget.TryGetValue(tr.To, out var list)) localGroupsByTarget[tr.To] = list = [];
            list.Add(tr);
        }

        // 6. Compute horizontal geometry
        var hasComposite = commonInternal.Count > 0 || localTransitions.Count > 0;
        const double compMarginX = 6;
        var sameAdjGroups = new Dictionary<(string, string), List<ScreenTransition>>();
        foreach (var tr in sameColAdj)
        {
            var key = SvgHelper.MakeUndirectedPair(tr.From, tr.To);
            if (!sameAdjGroups.TryGetValue(key, out var list)) sameAdjGroups[key] = list = [];
            list.Add(tr);
        }

        var leftAdjExtraPad = 0.0;
        var maxAdjMultiplicity = 0;
        foreach (var grp in sameAdjGroups.Values)
        {
            if (grp.Count > maxAdjMultiplicity) maxAdjMultiplicity = grp.Count;
            if (grp.Count >= 2 && boxes[grp[0].From].Col == 0)
            {
                var maxLw = grp.Max(t => GetLabelWidth(t, 11.0));
                var needed = maxLw + 24.0 - leftColW / 2.0;
                if (needed > leftAdjExtraPad) leftAdjExtraPad = needed;
            }
        }

        var leftLocalPad = hasComposite
            ? Math.Max(leftLocalsCount > 0 ? MenuStubPad : 32.0, leftAdjExtraPad + 20.0)
            : 0.0;
        var rightLocalPad = hasComposite
            ? (rightLocalsCount > 0 ? MenuStubPad : 32.0)
            : 0.0;

        double longTrackExtraRight = 0;
        if (sameColLong.Count > 0)
        {
            var maxLongLabelW = sameColLong.Max(t => GetLabelWidth(t, 11.0));
            longTrackExtraRight = 22.0 + sameColLong.Count * 16.0 + maxLongLabelW + 28.0;
        }

        double centerGap = 0;
        if (hasRightCol)
        {
            centerGap = 210;
            foreach (var tr in crossCol)
            {
                var needed = GetLabelWidth(tr, 11.0) + 76;
                if (tr.Id == entryTransitionId) needed += 36;
                if (needed > centerGap) centerGap = needed;
            }
            if (longTrackExtraRight > centerGap) centerGap = longTrackExtraRight + 16.0;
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
        const double baseMinSlotGap = 96;
        var minSlotGap = maxAdjMultiplicity >= 3 ? baseMinSlotGap + (maxAdjMultiplicity - 2) * 34.0 : baseMinSlotGap;

        var screensBySlot = new List<Screen>[maxSlot + 1];
        for (var s = 0; s <= maxSlot; s++) screensBySlot[s] = [];
        foreach (var sc in ui.Screens) screensBySlot[boxes[sc.Id].Slot].Add(sc);

        var sameSlotCrossBySlot = new Dictionary<int, List<ScreenTransition>>();
        foreach (var tr in crossCol)
        {
            var fs = boxes[tr.From].Slot;
            if (fs == boxes[tr.To].Slot)
            {
                if (!sameSlotCrossBySlot.TryGetValue(fs, out var list)) sameSlotCrossBySlot[fs] = list = [];
                list.Add(tr);
            }
        }

        var slotHeights = new double[maxSlot + 1];
        for (var s = 0; s <= maxSlot; s++)
        {
            var inSlot = screensBySlot[s];
            var h = inSlot.Count > 0 ? inSlot.Max(sc => boxes[sc.Id].H) : 48;
            if (sameSlotCrossBySlot.TryGetValue(s, out var sameSlotCross) && sameSlotCross.Count >= 2)
            {
                var maxLabelH = sameSlotCross.Max(tr => SvgHelper.LabelPillSize(GetLines(tr)).Height);
                var stepY = Math.Max(38.0, maxLabelH + 8.0);
                h = Math.Max(h, (sameSlotCross.Count - 1) * stepY + maxLabelH + 8.0);
            }
            foreach (var sc in inSlot)
            {
                if (localGroupsByTarget.TryGetValue(sc.Id, out var scLocals) && scLocals.Count >= 2)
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

        // Pre-route all edge categories so highlight variations reuse geometry without recomputing routes
        var labelRects = new List<(double X1, double Y1, double X2, double Y2)>();

        // 0. Local routes
        var localRoutes = new List<RoutedLocalEdge>(localTransitions.Count);
        for (var idx = 0; idx < localTransitions.Count; idx++)
        {
            var tr = localTransitions[idx];
            if (!boxes.TryGetValue(tr.To, out var b) || !localWallMap.TryGetValue(tr.Id, out var wall)) continue;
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
            localRoutes.Add(new RoutedLocalEdge(tr, pts, badgeX, trackY, entryX, string.Join(" ", GetLines(tr)), idx));
        }

        // 1. Cross-column routes
        var crossUndirectedGroups = new Dictionary<(string, string), List<ScreenTransition>>();
        var crossDirectedGroups = new Dictionary<(string, string), List<ScreenTransition>>();
        var crossIncidentScreens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tr in crossCol)
        {
            var uk = SvgHelper.MakeUndirectedPair(tr.From, tr.To);
            if (!crossUndirectedGroups.TryGetValue(uk, out var ulist)) crossUndirectedGroups[uk] = ulist = [];
            ulist.Add(tr);
            var dk = (tr.From, tr.To);
            if (!crossDirectedGroups.TryGetValue(dk, out var dlist)) crossDirectedGroups[dk] = dlist = [];
            dlist.Add(tr);
            crossIncidentScreens.Add(tr.From);
            crossIncidentScreens.Add(tr.To);
        }
        foreach (var list in crossUndirectedGroups.Values)
        {
            list.Sort((a, b) => (boxes[a.To].Col > boxes[a.From].Col ? 0 : 1).CompareTo(boxes[b.To].Col > boxes[b.From].Col ? 0 : 1));
        }

        var crossRoutes = new List<RoutedTransitionEdge>(crossCol.Count);
        for (var idx = 0; idx < crossCol.Count; idx++)
        {
            var tr = crossCol[idx];
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var lines = GetLines(tr);
            var labelOffsetY = lines.Length > 1 ? 21.0 : 14.0;

            var forward = t.Col > f.Col;
            var hasReverse = crossDirectedGroups.ContainsKey((tr.To, tr.From));
            var pairList = crossUndirectedGroups[SvgHelper.MakeUndirectedPair(tr.From, tr.To)];
            var pairIdx = pairList.IndexOf(tr);
            var pairCount = pairList.Count;
            var dirList = crossDirectedGroups[(tr.From, tr.To)];
            var dirIdx = dirList.IndexOf(tr);
            var dirCount = dirList.Count;
            var sameSlotCross = f.Slot == t.Slot && sameSlotCrossBySlot.TryGetValue(f.Slot, out var slotTransitions)
                ? slotTransitions
                : null;
            var sameSlotIndex = sameSlotCross?.IndexOf(tr) ?? -1;

            List<(double X, double Y)> pts;
            double lx, ly;
            if (f.Slot == t.Slot)
            {
                var x1 = forward ? f.Cx + f.W / 2.0 : f.Cx - f.W / 2.0;
                var x2 = forward ? t.Cx - t.W / 2.0 - 2 : t.Cx + t.W / 2.0 + 2;
                lx = (x1 + x2) / 2.0;

                if (sameSlotCross is not null && sameSlotCross.Count >= 2)
                {
                    var maxLabelH = sameSlotCross.Max(slotTransition => SvgHelper.LabelPillSize(GetLines(slotTransition)).Height);
                    var stepY = Math.Max(38.0, maxLabelH + 8.0);
                    var trackOffset = (sameSlotIndex - (sameSlotCross.Count - 1) / 2.0) * stepY;
                    var minBoxH = Math.Min(f.H, t.H);
                    var maxPort = Math.Max(6.0, minBoxH / 2.0 - 8.0);
                    var portY = f.Cy + Math.Clamp(trackOffset, -maxPort, maxPort);
                    var trackY = f.Cy + trackOffset;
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
                else if (pairCount == 1)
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
                var multiStep = lines.Length > 1 ? 38.0 : 28.0;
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
                var multiStep = lines.Length > 1 ? 38.0 : 28.0;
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

            var mx = pts[0].X + (forward ? 18 : -18);
            var my = pts[0].Y;
            labelRects.Add(SvgHelper.LabelRect(lx, ly, lines));
            crossRoutes.Add(new RoutedTransitionEdge(tr, pts, lines, lx, ly, mx, my, mx, my - 19, idx));
        }

        // 2. Same-column adjacent-slot routes
        foreach (var list in sameAdjGroups.Values)
        {
            list.Sort((a, b) => (boxes[a.To].Slot > boxes[a.From].Slot ? 0 : 1).CompareTo(boxes[b.To].Slot > boxes[b.From].Slot ? 0 : 1));
        }
        var sameAdjRoutes = new List<RoutedTransitionEdge>(sameColAdj.Count);
        for (var idx = 0; idx < sameColAdj.Count; idx++)
        {
            var tr = sameColAdj[idx];
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var lines = GetLines(tr);
            var down = t.Slot > f.Slot;
            var group = sameAdjGroups[SvgHelper.MakeUndirectedPair(tr.From, tr.To)];
            var idxInGroup = group.IndexOf(tr);
            var groupCount = group.Count;

            double xShift;
            if (groupCount == 1) xShift = 0.0;
            else if (groupCount == 2) xShift = idxInGroup == 0 ? -22.0 : 22.0;
            else
            {
                var maxOffset = Math.Max(22.0, Math.Min(f.W, t.W) / 2.0 - 16.0);
                var stepX = Math.Min(26.0, 2.0 * maxOffset / (groupCount - 1));
                xShift = (idxInGroup - (groupCount - 1) / 2.0) * stepX;
            }

            var x = f.Cx + xShift;
            var y1 = down ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
            var y2 = down ? t.Cy - t.H / 2.0 - 2 : t.Cy + t.H / 2.0 + 2;
            var midY = (y1 + y2) / 2.0;
            double lx;
            double ly = midY;
            if (groupCount == 1) lx = x;
            else if (groupCount == 2)
            {
                var lw = GetLabelWidth(tr, 11.0);
                lx = idxInGroup == 0 ? x - lw / 2.0 - 12 : x + lw / 2.0 + 12;
            }
            else
            {
                var lw = GetLabelWidth(tr, 11.0);
                var placeLeft = idxInGroup < groupCount / 2;
                lx = placeLeft ? x - lw / 2.0 - 10 : x + lw / 2.0 + 10;
                var sideIndices = Enumerable.Range(0, groupCount).Where(i => (i < groupCount / 2) == placeLeft).ToList();
                var sidePos = sideIndices.IndexOf(idxInGroup);
                var sideStepY = lines.Length > 1 ? 34.0 : 24.0;
                ly = midY + (sidePos - (sideIndices.Count - 1) / 2.0) * sideStepY;
            }

            var my = y1 + (down ? 14 : -14);
            labelRects.Add(SvgHelper.LabelRect(lx, ly, lines));
            sameAdjRoutes.Add(new RoutedTransitionEdge(tr, [(x, y1), (x, y2)], lines, lx, ly, x, my, x + 26, my, idx));
        }

        // 3. Same-column long-span routes
        var occupiedSlotsByCol = new HashSet<int>[]
        {
            leftScreens.Select(s => boxes[s.Id].Slot).ToHashSet(),
            rightScreens.Select(s => boxes[s.Id].Slot).ToHashSet(),
        };
        var sameLongGroups = new Dictionary<(string, string), List<ScreenTransition>>();
        foreach (var t in sameColLong)
        {
            var key = (t.From, t.To);
            if (!sameLongGroups.TryGetValue(key, out var list)) sameLongGroups[key] = list = [];
            list.Add(t);
        }

        var sameLongRoutes = new List<RoutedTransitionEdge>(sameColLong.Count);
        for (var i = 0; i < sameColLong.Count; i++)
        {
            var tr = sameColLong[i];
            var f = boxes[tr.From];
            var t = boxes[tr.To];
            var lines = GetLines(tr);

            var dirGroup = sameLongGroups[(tr.From, tr.To)];
            var dirIdx = dirGroup.IndexOf(tr);
            var dirCount = dirGroup.Count;

            var sideSign = f.Col == 0 ? 1.0 : -1.0;
            var edgeXFrom = f.Cx + sideSign * (f.W / 2.0);
            var edgeXTo = t.Cx + sideSign * (t.W / 2.0 + 2.0);
            var laneBaseX = f.Col == 0
                ? leftColX + leftColW + 22.0 + i * 16.0
                : rightColX - 22.0 - i * 16.0;

            var portDelta = dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * 10.0 : 0.0;
            var y1 = Math.Clamp(f.Cy + (t.Cy < f.Cy ? -10 : 10) + portDelta, f.Cy - f.H / 2.0 + 8.0, f.Cy + f.H / 2.0 - 8.0);
            var y2 = Math.Clamp(t.Cy + (f.Cy < t.Cy ? -10 : 10) + portDelta, t.Cy - t.H / 2.0 + 8.0, t.Cy + t.H / 2.0 - 8.0);

            if (dirCount == 1 && crossIncidentScreens.Contains(f.Screen.Id))
                y1 = f.Cy + (t.Cy < f.Cy ? -18 : 18);
            if (dirCount == 1 && crossIncidentScreens.Contains(t.Screen.Id))
                y2 = t.Cy + (f.Cy < t.Cy ? -18 : 18);

            var pts = new List<(double X, double Y)> { (edgeXFrom, y1), (laneBaseX, y1), (laneBaseX, y2), (edgeXTo, y2) };

            var minS = Math.Min(f.Slot, t.Slot);
            var maxS = Math.Max(f.Slot, t.Slot);
            var oppCol = f.Col == 0 ? 1 : 0;
            var labelW = GetLabelWidth(tr, 11.0);
            var labelStepY = lines.Length > 1 ? 36.0 : 26.0;
            var labelDeltaY = dirCount > 1 ? (dirIdx - (dirCount - 1) / 2.0) * labelStepY : 0.0;
            double LabelX(double gap) => f.Col == 0 ? laneBaseX + labelW / 2.0 + gap : laneBaseX - labelW / 2.0 - gap;

            var candidates = new List<(double X, double Y)>();
            for (var s = minS + 1; s < maxS; s++)
            {
                if (!occupiedSlotsByCol[oppCol].Contains(s))
                    candidates.Add((LabelX(12), slotCy[s] + labelDeltaY));
            }
            if (candidates.Count == 0)
            {
                candidates.Add((LabelX(10), (y1 + y2) / 2.0 + labelDeltaY));
            }
            for (var s = minS; s < maxS; s++)
            {
                candidates.Add((LabelX(10), (slotCy[s] + slotCy[s + 1]) / 2.0 + labelDeltaY));
            }

            var chosen = candidates[0];
            foreach (var c in candidates)
            {
                var candRect = SvgHelper.LabelRect(c.X, c.Y, lines);
                var overlaps = false;
                foreach (var r in labelRects)
                {
                    if (SvgHelper.RectOverlaps(r, candRect)) { overlaps = true; break; }
                }
                if (!overlaps) { chosen = c; break; }
            }
            labelRects.Add(SvgHelper.LabelRect(chosen.X, chosen.Y, lines));
            sameLongRoutes.Add(new RoutedTransitionEdge(tr, pts, lines, chosen.X, chosen.Y, laneBaseX, y1, laneBaseX, y1 - 17, i));
        }

        return new PreparedLayout
        {
            Ui = ui,
            IsScoped = isScoped,
            EntryTransitionId = entryTransitionId,
            TotalW = totalW,
            CompX = compX,
            CompY = compY,
            CompW = compW,
            CompBottom = compBottom,
            CompHeaderH = compHeaderH,
            CompSubTop = compSubTop,
            InternalPadY = internalPadY,
            InternalRowH = internalRowH,
            InternalCols = internalCols,
            InternalRows = internalRows,
            HasComposite = hasComposite,
            CommonInternal = commonInternal,
            LocalTransitions = localTransitions,
            InterScreenTransitions = interScreenTransitions,
            ScreenInternalsByScreen = screenInternalsByScreen,
            Boxes = boxes,
            LocalRoutes = localRoutes,
            CrossRoutes = crossRoutes,
            SameAdjRoutes = sameAdjRoutes,
            SameLongRoutes = sameLongRoutes,
        };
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

        var usedRightSlots = new HashSet<int>();
        var rightConnected = new List<(string Id, int TargetSlot)>();
        var rightIsolated = new List<string>();

        foreach (var sc in ui.Screens.Where(s => rightSet.Contains(s.Id)))
        {
            var partners = new List<int>();
            if (inMap.TryGetValue(sc.Id, out var ins))
                partners.AddRange(ins.Where(p => !rightSet.Contains(p)).Select(p => boxes[p].Slot));
            if (outMap.TryGetValue(sc.Id, out var outs))
                partners.AddRange(outs.Where(p => !rightSet.Contains(p)).Select(p => boxes[p].Slot));
            if (partners.Count > 0)
                rightConnected.Add((sc.Id, (int)Math.Round(partners.Average())));
            else
                rightIsolated.Add(sc.Id);
        }

        foreach (var (id, target) in rightConnected.OrderBy(x => x.TargetSlot))
        {
            var slot = target;
            while (!usedRightSlots.Add(slot)) slot++;
            boxes[id].Col = 1;
            boxes[id].Slot = slot;
        }

        foreach (var id in rightIsolated)
        {
            var slot = 0;
            while (!usedRightSlots.Add(slot)) slot++;
            boxes[id].Col = 1;
            boxes[id].Slot = slot;
        }
    }
}
