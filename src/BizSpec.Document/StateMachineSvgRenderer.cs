using System.Text;
using BizSpec.Core.Models;

namespace BizSpec.Document;

public sealed partial class StateMachineSvgRenderer
{
    public string Render(
        UserInterface ui,
        IReadOnlySet<string>? scopeTransitions = null,
        string? entryTransitionId = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null)
    {
        var prepared = Prepare(ui, scopeTransitions is not null, entryTransitionId);
        return RenderPrepared(prepared, scopeTransitions, coveredTransitions, highlightTransitions, markerSuffix, useSharedMarkers: false);
    }

    internal string RenderPrepared(
        PreparedLayout layout,
        IReadOnlySet<string>? scopeTransitions = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        string? screenRoutePrefix = null)
    {
        var ui = layout.Ui;
        var isScoped = layout.IsScoped;
        var entryTransitionId = layout.EntryTransitionId;
        var boxes = layout.Boxes;

        var legendH = isScoped ? (highlightTransitions is not null ? 72 : 54) : 0;
        var totalH = layout.CompBottom + (isScoped ? legendH + 22 : (layout.HasComposite ? 22 : 20));

        // Scoped screens
        var scopedScreens = new HashSet<string>(StringComparer.Ordinal);
        if (isScoped && scopeTransitions is not null)
        {
            foreach (var tr in layout.InterScreenTransitions)
            {
                if (scopeTransitions.Contains(tr.Id))
                {
                    scopedScreens.Add(tr.From);
                    scopedScreens.Add(tr.To);
                }
            }
            foreach (var tr in layout.LocalTransitions)
            {
                if (scopeTransitions.Contains(tr.Id)) scopedScreens.Add(tr.To);
            }
            foreach (var (screenId, list) in layout.ScreenInternalsByScreen)
            {
                foreach (var t in list)
                {
                    if (scopeTransitions.Contains(t.Id)) { scopedScreens.Add(screenId); break; }
                }
            }
        }

        string mIn, mOut, mUi, mHi, mUnc;
        if (useSharedMarkers)
        {
            mIn = SvgHelper.SharedOpenMarkerIn;
            mOut = SvgHelper.SharedOpenMarkerOut;
            mUi = SvgHelper.SharedOpenMarker;
            mHi = SvgHelper.SharedOpenMarkerHi;
            mUnc = SvgHelper.SharedOpenMarkerUnc;
        }
        else
        {
            var idSuffix = SvgHelper.SanitizeId(ui.Id) + "__" + SvgHelper.SanitizeId(entryTransitionId ?? "all")
                + (string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SvgHelper.SanitizeId(markerSuffix));
            mIn = $"min-{idSuffix}";
            mOut = $"mout-{idSuffix}";
            mUi = $"mui-{idSuffix}";
            mHi = $"mhi-{idSuffix}";
            mUnc = $"munc-{idSuffix}";
        }

        var sb = new StringBuilder(4096);
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(layout.TotalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(ui.Name + " のステートマシン図")}\">");
        if (!useSharedMarkers)
        {
            sb.Append("<defs>");
            SvgHelper.AppendOpenArrowMarker(sb, mIn, "fmi");
            SvgHelper.AppendOpenArrowMarker(sb, mOut, "fmm");
            SvgHelper.AppendOpenArrowMarker(sb, mUi, "fmo");
            SvgHelper.AppendOpenArrowMarker(sb, mHi, "fmhi");
            SvgHelper.AppendOpenArrowMarker(sb, mUnc, "fmunc");
            sb.Append("</defs>");
        }

        void ResolveInternalClasses(
            string tid,
            string evPrefix,
            string efPrefix,
            out bool inScope,
            out bool isUncovered,
            out bool isHi,
            out bool isDim,
            out bool isEntry,
            out string? bgCls,
            out string evCls,
            out string efCls)
        {
            inScope = !isScoped || (scopeTransitions is not null && scopeTransitions.Contains(tid));
            isUncovered = inScope && coveredTransitions is not null && !coveredTransitions.Contains(tid);
            isHi = highlightTransitions is not null && highlightTransitions.Contains(tid);
            isDim = highlightTransitions is not null && !isHi;
            isEntry = isScoped && tid == entryTransitionId;

            if (isHi || isUncovered || (isScoped && inScope))
            {
                bgCls = isHi ? "stm-it-hi" : isUncovered ? "stm-it-uncovered" : "stm-it-in";
                if (isDim) bgCls += " is-dimmed";
            }
            else
            {
                bgCls = null;
            }

            var txtMod = isHi ? " stm-it-txt-hi"
                : isScoped ? (inScope ? " stm-it-txt-in" : " stm-it-txt-out")
                : "";
            var dimMod = isDim ? " is-dimmed" : "";
            evCls = evPrefix + txtMod + dimMod;
            efCls = efPrefix + txtMod + dimMod;
        }

        // Composite State wrapper + UML 2.5 Internal Transition compartment
        if (layout.HasComposite)
        {
            var compH = layout.CompBottom - layout.CompY;
            sb.Append($"<rect class=\"stm-comp\" x=\"{SvgHelper.F(layout.CompX)}\" y=\"{SvgHelper.F(layout.CompY)}\" width=\"{SvgHelper.F(layout.CompW)}\" height=\"{SvgHelper.F(compH)}\" rx=\"12\"/>");
            sb.Append($"<path class=\"stm-comp-hdr\" d=\"M{SvgHelper.F(layout.CompX + 12)},{SvgHelper.F(layout.CompY)} H{SvgHelper.F(layout.CompX + layout.CompW - 12)} Q{SvgHelper.F(layout.CompX + layout.CompW)},{SvgHelper.F(layout.CompY)} {SvgHelper.F(layout.CompX + layout.CompW)},{SvgHelper.F(layout.CompY + 12)} V{SvgHelper.F(layout.CompY + layout.CompHeaderH)} H{SvgHelper.F(layout.CompX)} V{SvgHelper.F(layout.CompY + 12)} Q{SvgHelper.F(layout.CompX)},{SvgHelper.F(layout.CompY)} {SvgHelper.F(layout.CompX + 12)},{SvgHelper.F(layout.CompY)} Z\"/>");
            sb.Append($"<text class=\"stm-comp-title\" x=\"{SvgHelper.F(layout.CompX + 14)}\" y=\"{SvgHelper.F(layout.CompY + 18.5)}\">{SvgHelper.Esc(ui.Name)}</text>");
            if (layout.LocalTransitions.Count > 0)
            {
                var legendX = layout.CompX + layout.CompW - 14 - SvgHelper.EstimateTextWidth(MenuLegend, 11.0);
                sb.Append(MenuBadge(legendX - MenuBadgeSize - 6, layout.CompY + layout.CompHeaderH / 2.0, "stm-menu"));
                sb.Append($"<text class=\"stm-menu-lg\" x=\"{SvgHelper.F(legendX)}\" y=\"{SvgHelper.F(layout.CompY + 18.5)}\">{MenuLegend}</text>");
            }
            sb.Append($"<line class=\"stm-comp-div\" x1=\"{SvgHelper.F(layout.CompX)}\" y1=\"{SvgHelper.F(layout.CompY + layout.CompHeaderH)}\" x2=\"{SvgHelper.F(layout.CompX + layout.CompW)}\" y2=\"{SvgHelper.F(layout.CompY + layout.CompHeaderH)}\"/>");

            if (layout.CommonInternal.Count > 0)
            {
                sb.Append($"<line class=\"stm-comp-div\" x1=\"{SvgHelper.F(layout.CompX)}\" y1=\"{SvgHelper.F(layout.CompSubTop)}\" x2=\"{SvgHelper.F(layout.CompX + layout.CompW)}\" y2=\"{SvgHelper.F(layout.CompSubTop)}\"/>");

                var cellW = (layout.CompW - 36) / layout.InternalCols;
                for (var i = 0; i < layout.CommonInternal.Count; i++)
                {
                    var tr = layout.CommonInternal[i];
                    var colIdx = i / layout.InternalRows;
                    var rowIdx = i % layout.InternalRows;
                    var ix = layout.CompX + 16 + colIdx * (cellW + 8);
                    var iy = layout.CompY + layout.CompHeaderH + layout.InternalPadY + rowIdx * layout.InternalRowH;

                    ResolveInternalClasses(tr.Id, "stm-it-ev", "stm-it-ef", out var inScope, out var isUncovered, out _, out var isDim, out var isEntry, out var bgCls, out var eventCls, out var effCls);
                    var coverage = coveredTransitions is not null && inScope ? (isUncovered ? "uncovered" : "covered") : null;
                    var coverageAttr = coverage is null ? "" : $" data-coverage=\"{SvgHelper.Esc(coverage)}\"";
                    if (bgCls is not null)
                    {
                        sb.Append($"<rect class=\"{bgCls}\" x=\"{SvgHelper.F(ix - 4)}\" y=\"{SvgHelper.F(iy)}\" width=\"{SvgHelper.F(cellW)}\" height=\"{SvgHelper.F(layout.InternalRowH - 3)}\" rx=\"4\"/>");
                    }

                    var tx = ix + 2;
                    if (isEntry)
                    {
                        AppendInlineEntryBadge(sb, tx + 5, iy + 10.5, 4.5, tx + 14, iy + 14.5, isDim);
                        tx += 42;
                    }

                    sb.Append($"<text data-tid=\"{SvgHelper.Esc(tr.Id)}\"{coverageAttr} x=\"{SvgHelper.F(tx)}\" y=\"{SvgHelper.F(iy + 14.5)}\">");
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

        void AddEdgeEntryMarker(double mx, double my, double lx, double ly, bool dimEntry)
        {
            markers.Add($"<circle class=\"{(dimEntry ? "fa2c is-dimmed" : "fa2c")}\" cx=\"{SvgHelper.F(mx)}\" cy=\"{SvgHelper.F(my)}\" r=\"5.5\"/>");
            labels.Add(SvgHelper.LabelPill(lx, ly, "始点", dimEntry ? "ft is-dimmed" : "ft"));
        }

        (string EdgeCls, string Marker, bool IsUncovered) ResolveEdgeStyle(string tid, bool inScope, bool isLocal = false)
        {
            var baseCls = isScoped ? (inScope ? "fl2" : "fo") : (isLocal ? "fl fl-local" : "fl");
            var uncovered = inScope && coveredTransitions is not null && !coveredTransitions.Contains(tid);
            if (uncovered) baseCls += " fl-uncovered";

            var mk = uncovered ? mUnc : (isScoped ? (inScope ? mIn : mOut) : mUi);
            if (highlightTransitions is not null)
            {
                if (highlightTransitions.Contains(tid))
                {
                    baseCls += " is-highlighted";
                    mk = mHi;
                }
                else
                {
                    baseCls += " is-dimmed";
                }
            }
            return (baseCls, mk, uncovered);
        }

        string LabelMainClass(string tid, bool inScope) =>
            highlightTransitions is not null
                ? (highlightTransitions.Contains(tid) ? "ft ft-hi" : "fs is-dimmed")
                : (inScope ? "ft" : "fs");

        string LabelEffClass(string tid, bool inScope) =>
            highlightTransitions is not null
                ? (highlightTransitions.Contains(tid) ? "ft-eff ft-hi" : "fs is-dimmed")
                : (inScope ? "ft-eff" : "fs");

        // 0. Local transitions
        IEnumerable<RoutedLocalEdge> orderedLocals = highlightTransitions is null
            ? layout.LocalRoutes
            : layout.LocalRoutes.OrderBy(r => highlightTransitions.Contains(r.Transition.Id) ? 1 : 0).ThenBy(r => r.Order);
        foreach (var r in orderedLocals)
        {
            var tid = r.Transition.Id;
            var inScope = !isScoped || (scopeTransitions is not null && scopeTransitions.Contains(tid));
            var (cls, marker, isUncovered) = ResolveEdgeStyle(tid, inScope, isLocal: true);
            var coverage = coveredTransitions is not null && inScope ? (isUncovered ? "uncovered" : "covered") : null;
            var badgeCls = "stm-menu";
            if (isScoped && !inScope) badgeCls += " is-out";
            if (highlightTransitions is not null && !highlightTransitions.Contains(tid)) badgeCls += " is-dimmed";

            sb.Append($"<g><title>{SvgHelper.Esc(r.Tooltip)}</title>");
            sb.Append(SvgHelper.PolylinePath(r.Points, cls, marker, tid, coverage));
            sb.Append(MenuBadge(r.BadgeX, r.TrackY, badgeCls));
            sb.Append("</g>");

            if (isScoped && tid == entryTransitionId)
            {
                var dimEntry = highlightTransitions is not null && !highlightTransitions.Contains(tid);
                AddEdgeEntryMarker(r.EntryX, r.TrackY, r.EntryX, r.TrackY - 17, dimEntry);
            }
        }

        // 1-3. Cross, Same-col adjacent, Same-col long transitions
        void RenderTransitionRoutes(IReadOnlyList<RoutedTransitionEdge> routes)
        {
            IEnumerable<RoutedTransitionEdge> ordered = highlightTransitions is null
                ? routes
                : routes.OrderBy(r => highlightTransitions.Contains(r.Transition.Id) ? 1 : 0).ThenBy(r => r.Order);
            foreach (var r in ordered)
            {
                var tid = r.Transition.Id;
                var inScope = !isScoped || (scopeTransitions is not null && scopeTransitions.Contains(tid));
                var (cls, marker, isUncovered) = ResolveEdgeStyle(tid, inScope);
                var coverage = coveredTransitions is not null && inScope ? (isUncovered ? "uncovered" : "covered") : null;
                sb.Append(SvgHelper.PolylinePath(r.Points, cls, marker, tid, coverage));

                if (isScoped && tid == entryTransitionId)
                {
                    var dimEntry = highlightTransitions is not null && !highlightTransitions.Contains(tid);
                    AddEdgeEntryMarker(r.EntryX, r.EntryY, r.EntryLabelX, r.EntryLabelY, dimEntry);
                }

                labels.Add(SvgHelper.LabelPillLines(r.LabelX, r.LabelY, r.Lines, LabelMainClass(tid, inScope), LabelEffClass(tid, inScope), coverage));
            }
        }

        RenderTransitionRoutes(layout.CrossRoutes);
        RenderTransitionRoutes(layout.SameAdjRoutes);
        RenderTransitionRoutes(layout.SameLongRoutes);

        // 4. Draw screen boxes (substates)
        foreach (var sc in ui.Screens)
        {
            var b = boxes[sc.Id];
            var active = !isScoped || scopedScreens.Contains(sc.Id);
            var rc = active ? "fb" : "fbo";
            var tc = active ? "fn" : "fno";
            var bx = b.Cx - b.W / 2.0;
            var by = b.Cy - b.H / 2.0;

            var hasLink = !string.IsNullOrEmpty(screenRoutePrefix);
            if (hasLink)
            {
                sb.Append($"<g class=\"stm-screen-link\" data-nav=\"{SvgHelper.Esc(screenRoutePrefix + sc.Id)}\" role=\"link\" tabindex=\"0\" aria-label=\"{SvgHelper.Esc(sc.Name)} の画面仕様を開く\"><title>{SvgHelper.Esc(sc.Name)} の画面仕様を開く</title>");
            }

            sb.Append($"<rect class=\"{rc}\" x=\"{SvgHelper.F(bx)}\" y=\"{SvgHelper.F(by)}\" width=\"{SvgHelper.F(b.W)}\" height=\"{SvgHelper.F(b.H)}\" rx=\"10\"/>");

            var titleCenterY = by + b.HeaderH / 2.0;
            var titleStartY = b.Lines.Count == 1
                ? titleCenterY + 4.5
                : titleCenterY - (b.Lines.Count - 1) * 7.5 + 4;
            SvgHelper.AppendCenteredTextLines(sb, b.Cx, titleStartY, 16, b.Lines, tc);

            if (b.InternalTransitions.Count > 0)
            {
                var divY = by + b.HeaderH;
                sb.Append($"<line class=\"stm-sub-div\" x1=\"{SvgHelper.F(bx)}\" y1=\"{SvgHelper.F(divY)}\" x2=\"{SvgHelper.F(bx + b.W)}\" y2=\"{SvgHelper.F(divY)}\"/>");

                var iy = divY + 5;
                foreach (var tr in b.InternalTransitions)
                {
                    var hasEff = !string.IsNullOrWhiteSpace(tr.Effect);
                    var itemH = hasEff ? 31.0 : 18.0;
                    ResolveInternalClasses(tr.Id, "stm-sub-ev", "stm-sub-ef", out var inScope, out var isUncovered, out _, out var isDim, out var isEntry, out var bgCls, out var evCls, out var efCls);
                    var coverage = coveredTransitions is not null && inScope ? (isUncovered ? "uncovered" : "covered") : null;
                    var coverageAttr = coverage is null ? "" : $" data-coverage=\"{SvgHelper.Esc(coverage)}\"";
                    if (bgCls is not null)
                    {
                        sb.Append($"<rect class=\"{bgCls}\" x=\"{SvgHelper.F(bx + 6)}\" y=\"{SvgHelper.F(iy)}\" width=\"{SvgHelper.F(b.W - 12)}\" height=\"{SvgHelper.F(itemH)}\" rx=\"4\"/>");
                    }

                    var tx = bx + 11;
                    if (isEntry)
                    {
                        AppendInlineEntryBadge(sb, tx + 4, iy + 9, 4, tx + 12, iy + 12.5, isDim);
                        tx += 38;
                    }

                    sb.Append($"<text class=\"{evCls}\" data-tid=\"{SvgHelper.Esc(tr.Id)}\"{coverageAttr} x=\"{SvgHelper.F(tx)}\" y=\"{SvgHelper.F(iy + 12.5)}\">{SvgHelper.Esc(tr.Event)}</text>");
                    if (hasEff)
                    {
                        sb.Append($"<text class=\"{efCls}\"{coverageAttr} x=\"{SvgHelper.F(bx + 11)}\" y=\"{SvgHelper.F(iy + 26)}\">/ {SvgHelper.Esc(tr.Effect)}</text>");
                    }
                    iy += itemH + 2;
                }
            }

            if (hasLink)
            {
                sb.Append("</g>");
            }
        }

        foreach (var mk in markers) sb.Append(mk);
        foreach (var l in labels) sb.Append(l);

        // Legend for scoped user use case / scenario
        if (isScoped)
        {
            var ly = totalH - legendH - 8;
            var lx = layout.TotalW - 256;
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

    private static void AppendInlineEntryBadge(StringBuilder sb, double cx, double cy, double r, double textX, double textY, bool isDim)
    {
        var dotCls = isDim ? "fa2c is-dimmed" : "fa2c";
        var entryCls = isDim ? "stm-ci-entry is-dimmed" : "stm-ci-entry";
        sb.Append($"<circle class=\"{dotCls}\" cx=\"{SvgHelper.F(cx)}\" cy=\"{SvgHelper.F(cy)}\" r=\"{SvgHelper.F(r)}\"/>");
        sb.Append($"<text class=\"{entryCls}\" x=\"{SvgHelper.F(textX)}\" y=\"{SvgHelper.F(textY)}\">始点</text>");
    }

    // メニューの印（≡）。x は左端、cy は中心の y
    private static string MenuBadge(double x, double cy, string cssClass)
    {
        var x1 = SvgHelper.F(x + 4);
        var x2 = SvgHelper.F(x + 12);
        return $"<g class=\"{cssClass}\"><rect x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(cy - MenuBadgeSize / 2.0)}\" width=\"{SvgHelper.F(MenuBadgeSize)}\" height=\"{SvgHelper.F(MenuBadgeSize)}\" rx=\"3\"/>"
            + $"<path d=\"M{x1} {SvgHelper.F(cy - 4)} H{x2} M{x1} {SvgHelper.F(cy)} H{x2} M{x1} {SvgHelper.F(cy + 4)} H{x2}\"/></g>";
    }
}
