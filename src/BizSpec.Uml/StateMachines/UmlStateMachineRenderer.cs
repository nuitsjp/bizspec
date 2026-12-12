using System.Text;

namespace BizSpec.Uml;

/// <summary>
/// SVG renderer and deterministic layout provider for UML state machines.
/// The renderer deliberately keeps semantic model data separate from display options.
/// </summary>
public sealed class UmlStateMachineRenderer(string? localTransitionLegend = null, Func<string, string>? stateLinkLabel = null)
{
    private const double MenuBadgeSize = 16;
    private const double MenuStubPad = 52;

    private enum WallSide { Left, Right }

    internal sealed class StateBox
    {
        public required UmlState State { get; init; }
        public required List<string> Lines { get; init; }
        public required List<UmlTransition> InternalTransitions { get; init; }
        public int Col { get; set; }
        public int Slot { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double HeaderH { get; set; }
    }

    internal sealed record LocalRoute(
        UmlTransition Transition,
        IReadOnlyList<(double X, double Y)> Points,
        double BadgeX,
        double TrackY,
        double EntryX,
        string Tooltip,
        int Order);

    internal sealed record TransitionRoute(
        UmlTransition Transition,
        IReadOnlyList<(double X, double Y)> Points,
        IReadOnlyList<string> Lines,
        double LabelX,
        double LabelY,
        double EntryX,
        double EntryY,
        double EntryLabelX,
        double EntryLabelY,
        int Order);

    /// <summary>Prepared geometry that can be reused by document views.</summary>
    public sealed class PreparedLayout
    {
        internal UmlStateMachine Diagram { get; init; } = null!;
        internal bool IsScoped { get; init; }
        internal bool HasNestedLayout { get; init; }
        internal string? EntryTransitionId { get; init; }
        internal double TotalW { get; init; }
        internal double CompBottom { get; init; }
        internal double CompHeaderH { get; init; }
        internal double InternalCompH { get; init; }
        internal double InternalPadY { get; init; }
        internal double InternalRowH { get; init; }
        internal int InternalCols { get; init; }
        internal int InternalRows { get; init; }
        internal bool HasComposite { get; init; }
        internal IReadOnlyList<UmlTransition> CommonInternal { get; init; } = [];
        internal IReadOnlyList<UmlTransition> LocalTransitions { get; init; } = [];
        internal IReadOnlyList<UmlTransition> InterScreenTransitions { get; init; } = [];
        internal Dictionary<string, List<UmlTransition>> ScreenInternalsByScreen { get; init; } = new(StringComparer.Ordinal);
        internal Dictionary<string, StateBox> Boxes { get; init; } = new(StringComparer.Ordinal);
        internal IReadOnlyList<LocalRoute> LocalRoutes { get; set; } = [];
        internal IReadOnlyList<TransitionRoute> CrossRoutes { get; set; } = [];
        internal IReadOnlyList<TransitionRoute> SameAdjRoutes { get; set; } = [];
        internal IReadOnlyList<TransitionRoute> SameLongRoutes { get; set; } = [];
        internal UmlLayout PublicLayout { get; init; } = new();
    }

    public UmlLayout Layout(UmlStateMachine diagram)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        return BuildLayout(diagram, isScoped: false, entryTransitionId: null).PublicLayout;
    }

    public PreparedLayout Prepare(UmlStateMachine diagram, bool isScoped = false, string? entryTransitionId = null)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        return BuildLayout(diagram, isScoped, entryTransitionId);
    }

    public string Render(
        UmlStateMachine diagram,
        IReadOnlySet<string>? scopeTransitions = null,
        string? entryTransitionId = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        string? routePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        var layout = BuildLayout(diagram, scopeTransitions is not null, entryTransitionId);
        return RenderPrepared(layout, scopeTransitions, coveredTransitions, highlightTransitions,
            markerSuffix, useSharedMarkers, routePrefix);
    }

    /// <summary>Renders using the supplied UMLDI geometry.</summary>
    public string Render(
        UmlStateMachine diagram,
        UmlLayout importedLayout,
        IReadOnlySet<string>? scopeTransitions = null,
        string? entryTransitionId = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        string? routePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        ArgumentNullException.ThrowIfNull(importedLayout);
        if (UmlRegionLayout.IsHierarchical(diagram))
            return UmlRegionRenderer.Render(diagram, importedLayout, markerSuffix, scopeTransitions, coveredTransitions, highlightTransitions);
        var layout = BuildLayout(diagram, scopeTransitions is not null, entryTransitionId);
        ApplyLayout(layout, importedLayout);
        return RenderPrepared(layout, scopeTransitions, coveredTransitions, highlightTransitions,
            markerSuffix, useSharedMarkers, routePrefix);
    }

    public string Render(
        PreparedLayout layout,
        IReadOnlySet<string>? scopeTransitions = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        string? routePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return RenderPrepared(layout, scopeTransitions, coveredTransitions, highlightTransitions,
            markerSuffix, useSharedMarkers, routePrefix);
    }

    private string RenderPrepared(
        PreparedLayout layout,
        IReadOnlySet<string>? scopeTransitions,
        IReadOnlySet<string>? coveredTransitions,
        IReadOnlySet<string>? highlightTransitions,
        string? markerSuffix,
        bool useSharedMarkers,
        string? routePrefix)
    {
        var diagram = layout.Diagram;
        if (layout.HasNestedLayout)
            return UmlRegionRenderer.Render(diagram, layout.PublicLayout, markerSuffix, scopeTransitions, coveredTransitions, highlightTransitions);
        var scoped = layout.IsScoped;
        var legendH = scoped ? (highlightTransitions is not null ? 72 : 54) : 0;
        var owner = layout.HasComposite ? diagram.Regions[0].States[0] : null;
        var frame = owner is null ? default : layout.PublicLayout.Shapes[owner.Id];
        var totalH = (owner is null ? layout.CompBottom : frame.Bottom) + (scoped ? legendH + 22 : (layout.HasComposite ? 22 : 20));
        var viewX = 0.0;
        var viewY = 0.0;
        var viewRight = layout.TotalW;
        var viewBottom = totalH;
        void Include(double x, double y)
        {
            viewX = Math.Min(viewX, x - 8);
            viewY = Math.Min(viewY, y - 8);
            viewRight = Math.Max(viewRight, x + 8);
            viewBottom = Math.Max(viewBottom, y + 8);
        }
        foreach (var shape in layout.PublicLayout.Shapes.Values)
        {
            Include(shape.X, shape.Y);
            Include(shape.Right, shape.Bottom);
        }
        foreach (var label in layout.PublicLayout.Labels.Values)
        {
            Include(label.X, label.Y);
            Include(label.Right, label.Bottom);
        }
        foreach (var edge in layout.PublicLayout.Edges.Values)
            foreach (var point in edge) Include(point.X, point.Y);
        foreach (var route in layout.CrossRoutes.Concat(layout.SameAdjRoutes).Concat(layout.SameLongRoutes))
        {
            foreach (var point in route.Points) Include(point.X, point.Y);
            var label = SvgHelper.LabelRect(route.LabelX, route.LabelY, route.Lines);
            Include(label.X1, label.Y1);
            Include(label.X2, label.Y2);
        }
        var viewWidth = Math.Max(1, viewRight - viewX);
        var viewHeight = Math.Max(1, viewBottom - viewY);
        var scopedStates = new HashSet<string>(StringComparer.Ordinal);
        if (scoped && scopeTransitions is not null)
        {
            foreach (var transition in layout.InterScreenTransitions)
            {
                if (scopeTransitions.Contains(transition.Id))
                {
                    scopedStates.Add(transition.SourceId);
                    scopedStates.Add(transition.TargetId);
                }
            }
            foreach (var transition in layout.LocalTransitions)
            {
                if (scopeTransitions.Contains(transition.Id)) scopedStates.Add(transition.TargetId);
            }
            foreach (var (stateId, list) in layout.ScreenInternalsByScreen)
            {
                if (list.Any(t => scopeTransitions.Contains(t.Id))) scopedStates.Add(stateId);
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
            var suffix = SvgHelper.SanitizeId(diagram.Id) + "__" + SvgHelper.SanitizeId(layout.EntryTransitionId ?? "all")
                + (string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SvgHelper.SanitizeId(markerSuffix));
            mIn = $"min-{suffix}";
            mOut = $"mout-{suffix}";
            mUi = $"mui-{suffix}";
            mHi = $"mhi-{suffix}";
            mUnc = $"munc-{suffix}";
        }

        var sb = new StringBuilder(4096);
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"{SvgHelper.F(viewX)} {SvgHelper.F(viewY)} {SvgHelper.F(viewWidth)} {SvgHelper.F(viewHeight)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(diagram.Name + " のステートマシン図")}\">");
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

        if (owner is not null)
        {
            var subTop = frame.Y + layout.CompHeaderH + layout.InternalCompH;
            sb.Append($"<rect class=\"stm-comp\" x=\"{SvgHelper.F(frame.X)}\" y=\"{SvgHelper.F(frame.Y)}\" width=\"{SvgHelper.F(frame.Width)}\" height=\"{SvgHelper.F(frame.Height)}\" rx=\"12\"/>");
            sb.Append($"<path class=\"stm-comp-hdr\" d=\"M{SvgHelper.F(frame.X + 12)},{SvgHelper.F(frame.Y)} H{SvgHelper.F(frame.Right - 12)} Q{SvgHelper.F(frame.Right)},{SvgHelper.F(frame.Y)} {SvgHelper.F(frame.Right)},{SvgHelper.F(frame.Y + 12)} V{SvgHelper.F(frame.Y + layout.CompHeaderH)} H{SvgHelper.F(frame.X)} V{SvgHelper.F(frame.Y + 12)} Q{SvgHelper.F(frame.X)},{SvgHelper.F(frame.Y)} {SvgHelper.F(frame.X + 12)},{SvgHelper.F(frame.Y)} Z\"/>");
            sb.Append($"<text class=\"stm-comp-title\" x=\"{SvgHelper.F(frame.X + 14)}\" y=\"{SvgHelper.F(frame.Y + 18.5)}\">{SvgHelper.Esc(owner.Name)}</text>");
            if (layout.LocalTransitions.Count > 0 && localTransitionLegend is not null)
            {
                var legendX = frame.Right - 14 - SvgHelper.EstimateTextWidth(localTransitionLegend, 11.0);
                sb.Append(MenuBadge(legendX - MenuBadgeSize - 6, frame.Y + layout.CompHeaderH / 2.0, "stm-menu"));
                sb.Append($"<text class=\"stm-menu-lg\" x=\"{SvgHelper.F(legendX)}\" y=\"{SvgHelper.F(frame.Y + 18.5)}\">{SvgHelper.Esc(localTransitionLegend)}</text>");
            }
            sb.Append($"<line class=\"stm-comp-div\" x1=\"{SvgHelper.F(frame.X)}\" y1=\"{SvgHelper.F(frame.Y + layout.CompHeaderH)}\" x2=\"{SvgHelper.F(frame.Right)}\" y2=\"{SvgHelper.F(frame.Y + layout.CompHeaderH)}\"/>");

            if (layout.CommonInternal.Count > 0)
            {
                sb.Append($"<line class=\"stm-comp-div\" x1=\"{SvgHelper.F(frame.X)}\" y1=\"{SvgHelper.F(subTop)}\" x2=\"{SvgHelper.F(frame.Right)}\" y2=\"{SvgHelper.F(subTop)}\"/>");
                var cellW = (frame.Width - 36) / layout.InternalCols;
                for (var i = 0; i < layout.CommonInternal.Count; i++)
                {
                    var transition = layout.CommonInternal[i];
                    var col = i / layout.InternalRows;
                    var row = i % layout.InternalRows;
                    var x = frame.X + 16 + col * (cellW + 8);
                    var y = frame.Y + layout.CompHeaderH + layout.InternalPadY + row * layout.InternalRowH;
                    var classes = InternalClasses(transition.Id, scoped, scopeTransitions, coveredTransitions, highlightTransitions, layout.EntryTransitionId, "stm-it-ev", "stm-it-ef");
                    var coverage = Coverage(transition.Id, scoped, scopeTransitions, coveredTransitions);
                    if (classes.Background is not null)
                        sb.Append($"<rect class=\"{classes.Background}\" x=\"{SvgHelper.F(x - 4)}\" y=\"{SvgHelper.F(y)}\" width=\"{SvgHelper.F(cellW)}\" height=\"{SvgHelper.F(layout.InternalRowH - 3)}\" rx=\"4\"/>");
                    sb.Append($"<text data-tid=\"{SvgHelper.Esc(transition.Id)}\"{CoverageAttr(coverage)} x=\"{SvgHelper.F(x + 2)}\" y=\"{SvgHelper.F(y + 14.5)}\"><tspan class=\"{classes.Event}\">{SvgHelper.Esc(TransitionMainText(transition))}</tspan>");
                    if (!string.IsNullOrWhiteSpace(transition.EffectText))
                        sb.Append($"<tspan class=\"{classes.Effect}\"> / {SvgHelper.Esc(transition.EffectText)}</tspan>");
                    sb.Append("</text>");
                }
            }
        }

        if (!scoped)
        {
            foreach (var region in UmlRegionLayout.Regions(diagram.Regions))
                foreach (var initial in region.Pseudostates)
                {
                    var b = layout.PublicLayout.Shapes[initial.Id];
                    sb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(b.Cx)}\" cy=\"{SvgHelper.F(b.Cy)}\" r=\"{SvgHelper.F(Math.Min(b.Width, b.Height) / 2)}\"/>");
                    foreach (var t in region.Transitions.Where(t => t.SourceId == initial.Id))
                    {
                        var path = layout.PublicLayout.Edges[t.Id].Select(p => (p.X, p.Y)).ToList();
                        sb.Append(SvgHelper.PolylinePath(path, "fl", mUi, t.Id));
                    }
                }
        }

        var labels = new List<string>();
        var markers = new List<string>();
        void AddEntryMarker(double x, double y, double labelX, double labelY, bool dim)
        {
            markers.Add($"<circle class=\"{(dim ? "fa2c is-dimmed" : "fa2c")}\" cx=\"{SvgHelper.F(x)}\" cy=\"{SvgHelper.F(y)}\" r=\"5.5\"/>");
            labels.Add(SvgHelper.LabelPill(labelX, labelY, "始点", dim ? "ft is-dimmed" : "ft"));
        }

        (string Class, string Marker, bool Uncovered) EdgeStyle(string id, bool inScope, bool local = false)
        {
            var cls = scoped ? (inScope ? "fl2" : "fo") : (local ? "fl fl-local" : "fl");
            var uncovered = inScope && coveredTransitions is not null && !coveredTransitions.Contains(id);
            if (uncovered) cls += " fl-uncovered";
            var marker = uncovered ? mUnc : (scoped ? (inScope ? mIn : mOut) : mUi);
            if (highlightTransitions is not null)
            {
                if (highlightTransitions.Contains(id)) { cls += " is-highlighted"; marker = mHi; }
                else cls += " is-dimmed";
            }
            return (cls, marker, uncovered);
        }

        string MainClass(string id, bool inScope) => highlightTransitions is not null
            ? (highlightTransitions.Contains(id) ? "ft ft-hi" : "fs is-dimmed")
            : (inScope ? "ft" : "fs");
        string EffectClass(string id, bool inScope) => highlightTransitions is not null
            ? (highlightTransitions.Contains(id) ? "ft-eff ft-hi" : "fs is-dimmed")
            : (inScope ? "ft-eff" : "fs");

        IEnumerable<LocalRoute> locals = highlightTransitions is null
            ? layout.LocalRoutes
            : layout.LocalRoutes.OrderBy(r => highlightTransitions.Contains(r.Transition.Id) ? 1 : 0).ThenBy(r => r.Order);
        foreach (var route in locals)
        {
            var inScope = !scoped || scopeTransitions is not null && scopeTransitions.Contains(route.Transition.Id);
            var style = EdgeStyle(route.Transition.Id, inScope, local: true);
            var coverage = Coverage(route.Transition.Id, scoped, scopeTransitions, coveredTransitions);
            var badgeClass = "stm-menu";
            if (scoped && !inScope) badgeClass += " is-out";
            if (highlightTransitions is not null && !highlightTransitions.Contains(route.Transition.Id)) badgeClass += " is-dimmed";
            sb.Append($"<g><title>{SvgHelper.Esc(route.Tooltip)}</title>{SvgHelper.PolylinePath(route.Points, style.Class, style.Marker, route.Transition.Id, coverage)}{(localTransitionLegend is null ? "" : MenuBadge(route.BadgeX, route.TrackY, badgeClass))}</g>");
            if (localTransitionLegend is null && layout.PublicLayout.Labels.TryGetValue(route.Transition.Id, out var label))
                labels.Add(SvgHelper.LabelPillLines(label.Cx, label.Cy, Lines(route.Transition),
                    MainClass(route.Transition.Id, inScope), EffectClass(route.Transition.Id, inScope), coverage));
            if (scoped && route.Transition.Id == layout.EntryTransitionId)
                AddEntryMarker(route.EntryX, route.TrackY, route.EntryX, route.TrackY - 17, highlightTransitions is not null && !highlightTransitions.Contains(route.Transition.Id));
        }

        void RenderRoutes(IReadOnlyList<TransitionRoute> routes)
        {
            IEnumerable<TransitionRoute> ordered = highlightTransitions is null
                ? routes
                : routes.OrderBy(r => highlightTransitions.Contains(r.Transition.Id) ? 1 : 0).ThenBy(r => r.Order);
            foreach (var route in ordered)
            {
                var inScope = !scoped || scopeTransitions is not null && scopeTransitions.Contains(route.Transition.Id);
                var style = EdgeStyle(route.Transition.Id, inScope);
                var coverage = Coverage(route.Transition.Id, scoped, scopeTransitions, coveredTransitions);
                sb.Append(SvgHelper.PolylinePath(route.Points, style.Class, style.Marker, route.Transition.Id, coverage));
                if (scoped && route.Transition.Id == layout.EntryTransitionId)
                    AddEntryMarker(route.EntryX, route.EntryY, route.EntryLabelX, route.EntryLabelY, highlightTransitions is not null && !highlightTransitions.Contains(route.Transition.Id));
                labels.Add(SvgHelper.LabelPillLines(route.LabelX, route.LabelY, route.Lines,
                    MainClass(route.Transition.Id, inScope), EffectClass(route.Transition.Id, inScope), coverage));
            }
        }

        RenderRoutes(layout.CrossRoutes);
        RenderRoutes(layout.SameAdjRoutes);
        RenderRoutes(layout.SameLongRoutes);

        foreach (var state in UmlRegionLayout.Regions(diagram.Regions).SelectMany(r => r.States).Where(state => !state.IsComposite))
        {
            if (!layout.Boxes.TryGetValue(state.Id, out var box)) continue;
            var active = !scoped || scopedStates.Contains(state.Id);
            var bx = box.Cx - box.W / 2.0;
            var by = box.Cy - box.H / 2.0;
            var rectClass = active ? "fb" : "fbo";
            var textClass = active ? "fn" : "fno";
            var linked = !string.IsNullOrEmpty(routePrefix);
            if (linked)
                sb.Append($"<g class=\"stm-screen-link\" data-nav=\"{SvgHelper.Esc(routePrefix + state.Id)}\" role=\"link\" tabindex=\"0\" aria-label=\"{SvgHelper.Esc(stateLinkLabel?.Invoke(state.Name) ?? state.Name)}\"><title>{SvgHelper.Esc(stateLinkLabel?.Invoke(state.Name) ?? state.Name)}</title>");
            sb.Append($"<rect class=\"{rectClass}\" x=\"{SvgHelper.F(bx)}\" y=\"{SvgHelper.F(by)}\" width=\"{SvgHelper.F(box.W)}\" height=\"{SvgHelper.F(box.H)}\" rx=\"10\"/>");
            var titleCenterY = by + box.HeaderH / 2.0;
            var titleStartY = box.Lines.Count == 1 ? titleCenterY + 4.5 : titleCenterY - (box.Lines.Count - 1) * 7.5 + 4;
            SvgHelper.AppendCenteredTextLines(sb, box.Cx, titleStartY, 16, box.Lines, textClass);
            if (box.InternalTransitions.Count > 0)
            {
                var divY = by + box.HeaderH;
                sb.Append($"<line class=\"stm-sub-div\" x1=\"{SvgHelper.F(bx)}\" y1=\"{SvgHelper.F(divY)}\" x2=\"{SvgHelper.F(bx + box.W)}\" y2=\"{SvgHelper.F(divY)}\"/>");
                var y = divY + 5;
                foreach (var transition in box.InternalTransitions)
                {
                    var hasEffect = !string.IsNullOrWhiteSpace(transition.EffectText);
                    var itemH = hasEffect ? 31.0 : 18.0;
                    var classes = InternalClasses(transition.Id, scoped, scopeTransitions, coveredTransitions, highlightTransitions, layout.EntryTransitionId, "stm-sub-ev", "stm-sub-ef");
                    var coverage = Coverage(transition.Id, scoped, scopeTransitions, coveredTransitions);
                    if (classes.Background is not null)
                        sb.Append($"<rect class=\"{classes.Background}\" x=\"{SvgHelper.F(bx + 6)}\" y=\"{SvgHelper.F(y)}\" width=\"{SvgHelper.F(box.W - 12)}\" height=\"{SvgHelper.F(itemH)}\" rx=\"4\"/>");
                    sb.Append($"<text class=\"{classes.Event}\" data-tid=\"{SvgHelper.Esc(transition.Id)}\"{CoverageAttr(coverage)} x=\"{SvgHelper.F(bx + 11)}\" y=\"{SvgHelper.F(y + 12.5)}\">{SvgHelper.Esc(TransitionMainText(transition))}</text>");
                    if (hasEffect)
                        sb.Append($"<text class=\"{classes.Effect}\"{CoverageAttr(coverage)} x=\"{SvgHelper.F(bx + 11)}\" y=\"{SvgHelper.F(y + 26)}\">/ {SvgHelper.Esc(transition.EffectText)}</text>");
                    y += itemH + 2;
                }
            }
            if (linked) sb.Append("</g>");
        }

        foreach (var marker in markers) sb.Append(marker);
        foreach (var label in labels) sb.Append(label);
        if (scoped)
        {
            var ly = totalH - legendH - 8;
            var lx = layout.TotalW - 256;
            sb.Append($"<rect class=\"flg\" x=\"{SvgHelper.F(lx)}\" y=\"{SvgHelper.F(ly)}\" width=\"242\" height=\"{SvgHelper.F(legendH)}\" rx=\"4\"/>");
            sb.Append($"<path class=\"fl2\" d=\"M{SvgHelper.F(lx + 12)} {SvgHelper.F(ly + 17)} L{SvgHelper.F(lx + 48)} {SvgHelper.F(ly + 17)}\"/><text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 21)}\">このユースケースの範囲</text>");
            sb.Append($"<circle class=\"fa2c\" cx=\"{SvgHelper.F(lx + 30)}\" cy=\"{SvgHelper.F(ly + 36)}\" r=\"5.5\"/><text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 40)}\">始点となる遷移</text>");
            if (highlightTransitions is not null)
                sb.Append($"<path class=\"fl is-highlighted\" d=\"M{SvgHelper.F(lx + 12)} {SvgHelper.F(ly + 55)} L{SvgHelper.F(lx + 48)} {SvgHelper.F(ly + 55)}\"/><text class=\"flt\" x=\"{SvgHelper.F(lx + 56)}\" y=\"{SvgHelper.F(ly + 59)}\">このシナリオの通過経路</text>");
        }
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static (string? Background, string Event, string Effect) InternalClasses(
        string id, bool scoped, IReadOnlySet<string>? scope, IReadOnlySet<string>? covered,
        IReadOnlySet<string>? highlight, string? entry, string eventPrefix, string effectPrefix)
    {
        var inScope = !scoped || scope is not null && scope.Contains(id);
        var uncovered = inScope && covered is not null && !covered.Contains(id);
        var hi = highlight is not null && highlight.Contains(id);
        var dim = highlight is not null && !hi;
        string? bg = hi ? "stm-it-hi" : uncovered ? "stm-it-uncovered" : scoped && inScope ? "stm-it-in" : null;
        if (bg is not null && dim) bg += " is-dimmed";
        var textMod = hi ? " stm-it-txt-hi" : scoped ? (inScope ? " stm-it-txt-in" : " stm-it-txt-out") : "";
        var dimMod = dim ? " is-dimmed" : "";
        return (bg, eventPrefix + textMod + dimMod, effectPrefix + textMod + dimMod);
    }

    private static string? Coverage(string id, bool scoped, IReadOnlySet<string>? scope, IReadOnlySet<string>? covered)
    {
        if (covered is null || scoped && (scope is null || !scope.Contains(id))) return null;
        return covered.Contains(id) ? "covered" : "uncovered";
    }

    private static string CoverageAttr(string? coverage) =>
        coverage is null ? "" : $" data-coverage=\"{SvgHelper.Esc(coverage)}\"";

    private static string TransitionMainText(UmlTransition transition)
    {
        var trigger = transition.EventText;
        var guard = string.IsNullOrWhiteSpace(transition.GuardText) ? "" : $" [{transition.GuardText}]";
        return trigger + guard;
    }

    private static string[] Lines(UmlTransition t)
    {
        var main = TransitionMainText(t);
        return string.IsNullOrWhiteSpace(t.EffectText) ? [main] : [main, $"/ {t.EffectText}"];
    }

    private static string MenuBadge(double x, double cy, string cssClass)
    {
        var x1 = SvgHelper.F(x + 4);
        var x2 = SvgHelper.F(x + 12);
        return $"<g class=\"{cssClass}\"><rect x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(cy - MenuBadgeSize / 2.0)}\" width=\"{SvgHelper.F(MenuBadgeSize)}\" height=\"{SvgHelper.F(MenuBadgeSize)}\" rx=\"3\"/><path d=\"M{x1} {SvgHelper.F(cy - 4)} H{x2} M{x1} {SvgHelper.F(cy)} H{x2} M{x1} {SvgHelper.F(cy + 4)} H{x2}\"/></g>";
    }

    private static void ApplyLayout(PreparedLayout prepared, UmlLayout imported)
    {
        foreach (var (id, bounds) in imported.Shapes)
        {
            prepared.PublicLayout.Shapes[id] = bounds;
            if (!prepared.Boxes.TryGetValue(id, out var box)) continue;
            box.Cx = bounds.Cx;
            box.Cy = bounds.Cy;
            box.W = bounds.Width;
            box.H = bounds.Height;
        }

        static IReadOnlyList<(double X, double Y)> Points(UmlLayout layout, string id,
            IReadOnlyList<(double X, double Y)> original) =>
            layout.Edges.TryGetValue(id, out var points)
                ? points.Select(p => (p.X, p.Y)).ToArray()
                : original;

        foreach (var (id, points) in imported.Edges)
            prepared.PublicLayout.Edges[id] = points;
        foreach (var (id, bounds) in imported.Labels)
            prepared.PublicLayout.Labels[id] = bounds;

        prepared.LocalRoutes = prepared.LocalRoutes
            .Select(route => route with { Points = Points(imported, route.Transition.Id, route.Points) }).ToArray();
        prepared.CrossRoutes = prepared.CrossRoutes
            .Select(route => route with
            {
                Points = Points(imported, route.Transition.Id, route.Points),
                LabelX = imported.Labels.TryGetValue(route.Transition.Id, out var bounds) ? bounds.Cx : route.LabelX,
                LabelY = imported.Labels.TryGetValue(route.Transition.Id, out bounds) ? bounds.Cy : route.LabelY,
            }).ToArray();
        prepared.SameAdjRoutes = prepared.SameAdjRoutes
            .Select(route => route with
            {
                Points = Points(imported, route.Transition.Id, route.Points),
                LabelX = imported.Labels.TryGetValue(route.Transition.Id, out var bounds) ? bounds.Cx : route.LabelX,
                LabelY = imported.Labels.TryGetValue(route.Transition.Id, out bounds) ? bounds.Cy : route.LabelY,
            }).ToArray();
        prepared.SameLongRoutes = prepared.SameLongRoutes
            .Select(route => route with
            {
                Points = Points(imported, route.Transition.Id, route.Points),
                LabelX = imported.Labels.TryGetValue(route.Transition.Id, out var bounds) ? bounds.Cx : route.LabelX,
                LabelY = imported.Labels.TryGetValue(route.Transition.Id, out bounds) ? bounds.Cy : route.LabelY,
            }).ToArray();
    }

    private PreparedLayout BuildLayout(UmlStateMachine diagram, bool isScoped, string? entryTransitionId)
    {
        UmlValidator.RequireValid(diagram);
        if (UmlRegionLayout.IsHierarchical(diagram))
            return new() { Diagram = diagram, HasNestedLayout = true, PublicLayout = UmlRegionLayout.Create(diagram) };
        var regions = UmlRegionLayout.Regions(diagram.Regions).ToArray();
        var allStates = regions.SelectMany(r => r.States).ToList();
        var states = allStates.Where(state => !state.IsComposite).ToList();
        var ownerIds = allStates.Where(state => state.IsComposite).Select(state => state.Id)
            .ToHashSet(StringComparer.Ordinal);
        var initialIds = regions.SelectMany(r => r.Pseudostates).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var transitions = regions.SelectMany(r => r.Transitions)
            .Concat(allStates.SelectMany(s => s.InternalTransitions)).ToList();
        var commonInternal = new List<UmlTransition>();
        var local = new List<UmlTransition>();
        var screenInternals = new Dictionary<string, List<UmlTransition>>(StringComparer.Ordinal);
        var inter = new List<UmlTransition>();
        foreach (var transition in transitions)
        {
            if (transition.Kind == UmlTransitionKind.Internal &&
                ownerIds.Contains(transition.SourceId) && ownerIds.Contains(transition.TargetId)) commonInternal.Add(transition);
            else if (transition.Kind == UmlTransitionKind.Local && ownerIds.Contains(transition.SourceId)) local.Add(transition);
            else if (initialIds.Contains(transition.SourceId)) continue;
            else if (transition.IsSelf)
            {
                if (!screenInternals.TryGetValue(transition.SourceId, out var list)) screenInternals[transition.SourceId] = list = [];
                list.Add(transition);
            }
            else inter.Add(transition);
        }

        var boxes = new Dictionary<string, StateBox>(StringComparer.Ordinal);
        double LabelWidth(UmlTransition t, double font = 11) =>
            Lines(t).Max(line => SvgHelper.EstimateTextWidth(line, font));

        foreach (var state in states)
        {
            var lines = SvgHelper.WrapText(state.Name, 12);
            var titleWidth = lines.Max(line => SvgHelper.EstimateTextWidth(line, 12.5));
            var internals = screenInternals.TryGetValue(state.Id, out var il) ? il : [];
            double width, height, header;
            if (internals.Count == 0)
            {
                width = Math.Clamp(titleWidth + 28, 152, 340);
                height = Math.Max(48, lines.Count * 16 + 24);
                header = height;
            }
            else
            {
                var maxInternal = internals.Max(t => LabelWidth(t, 10.5) + (isScoped && t.Id == entryTransitionId ? 44 : 0));
                width = Math.Clamp(Math.Max(titleWidth + 28, maxInternal + 26), 176, 360);
                header = Math.Max(30, lines.Count * 16 + 14);
                var body = 10.0 + internals.Sum(t => string.IsNullOrWhiteSpace(t.EffectText) ? 20 : 33);
                height = header + body;
            }
            boxes[state.Id] = new StateBox { State = state, Lines = lines, InternalTransitions = internals, W = width, H = height, HeaderH = header };
        }

        var initialStateId = regions.SelectMany(r => r.Transitions)
            .FirstOrDefault(t => initialIds.Contains(t.SourceId) && boxes.ContainsKey(t.TargetId))?.TargetId;
        var stateTransitions = inter
            .Where(t => boxes.ContainsKey(t.SourceId) && boxes.ContainsKey(t.TargetId))
            .ToArray();
        AssignColumns(states, boxes, stateTransitions, initialStateId);
        var left = states.Where(s => boxes[s.Id].Col == 0).OrderBy(s => boxes[s.Id].Slot).ToList();
        var right = states.Where(s => boxes[s.Id].Col == 1).OrderBy(s => boxes[s.Id].Slot).ToList();
        var hasRight = right.Count > 0;
        var maxSlot = states.Count == 0 ? 0 : states.Max(s => boxes[s.Id].Slot);
        var leftW = left.Count == 0 ? 160 : left.Max(s => boxes[s.Id].W);
        var rightW = right.Count == 0 ? 0 : right.Max(s => boxes[s.Id].W);
        var cross = new List<UmlTransition>();
        var adjacent = new List<UmlTransition>();
        var longRoutes = new List<UmlTransition>();
        foreach (var t in inter)
        {
            if (!boxes.TryGetValue(t.SourceId, out var from) || !boxes.TryGetValue(t.TargetId, out var to)) continue;
            if (from.Col != to.Col) cross.Add(t);
            else if (Math.Abs(from.Slot - to.Slot) == 1) adjacent.Add(t);
            else longRoutes.Add(t);
        }

        // Give each crossing its own horizontal track at the right-hand state. Keep both
        // endpoints on the box borders even when several transitions share the pair.
        var sideEdges = cross.Concat(longRoutes).ToArray();
        var ports = sideEdges.SelectMany(t => new[] { (State: t.SourceId, Edge: t), (State: t.TargetId, Edge: t) })
            .GroupBy(item => item.State)
            .ToDictionary(g => g.Key, g => g.Select(item => item.Edge)
                .OrderBy(t => boxes[t.SourceId == g.Key ? t.TargetId : t.SourceId].Slot)
                .ThenBy(t => boxes[t.SourceId].Col).ThenBy(t => t.Id, StringComparer.Ordinal).ToList());
        static double Offset(int index, int count, double step) => (index - (count - 1) / 2.0) * step;
        double PortY(StateBox box, UmlTransition t)
        {
            var group = ports[box.State.Id];
            return box.Cy + Offset(group.IndexOf(t), group.Count, Math.Min(22, (box.H - 16) / Math.Max(1, group.Count - 1)));
        }
        double TrackStep(List<UmlTransition> group) => group.Max(t => SvgHelper.LabelPillSize(Lines(t)).Height) + 12;
        int TrackSlot(UmlTransition t)
        {
            var from = boxes[t.SourceId];
            var to = boxes[t.TargetId];
            return from.Col == 0 && to.Col == 1 ? to.Slot : from.Slot;
        }
        var tracks = sideEdges.GroupBy(TrackSlot).ToDictionary(g => g.Key, g => g
            .OrderBy(t => boxes[t.SourceId].Col).ThenBy(t => boxes[t.TargetId].Slot)
            .ThenBy(t => t.Id, StringComparer.Ordinal).ToList());
        var localWall = new Dictionary<string, WallSide>(StringComparer.Ordinal);
        var leftLocalPad = 32.0;
        var rightLocalPad = 32.0;
        var localStep = localTransitionLegend is null && local.Count > 0 ? TrackStep(local) : 22;
        var localGroups = new Dictionary<string, List<UmlTransition>>(StringComparer.Ordinal);
        foreach (var t in local)
        {
            if (!boxes.TryGetValue(t.TargetId, out var box)) continue;
            var wall = box.Col == 0 ? WallSide.Left : WallSide.Right;
            localWall[t.Id] = wall;
            var pad = localTransitionLegend is null ? SvgHelper.LabelPillSize(Lines(t)).Width + 56 : MenuStubPad;
            if (wall == WallSide.Left) leftLocalPad = Math.Max(leftLocalPad, pad);
            else rightLocalPad = Math.Max(rightLocalPad, pad);
            if (!localGroups.TryGetValue(t.TargetId, out var list)) localGroups[t.TargetId] = list = [];
            list.Add(t);
        }

        var hasComposite = ownerIds.Count > 0;
        const double margin = 6;
        var leftExtra = 0.0;
        var pairGroups = new Dictionary<(string, string), List<UmlTransition>>();
        foreach (var t in adjacent)
        {
            var key = SvgHelper.MakeUndirectedPair(t.SourceId, t.TargetId);
            if (!pairGroups.TryGetValue(key, out var list)) pairGroups[key] = list = [];
            list.Add(t);
        }
        foreach (var group in pairGroups.Values.Where(g => g.Count >= 2 && boxes[g[0].SourceId].Col == 0))
            leftExtra = Math.Max(leftExtra, group.Max(t => LabelWidth(t)) + 24 - leftW / 2.0);
        var leftPad = hasComposite ? Math.Max(leftLocalPad, leftExtra + 20) : 0;
        var rightPad = hasComposite ? rightLocalPad : 0;
        var longLabelWidth = longRoutes.Count == 0 ? 0 : longRoutes.Max(t => LabelWidth(t)) + 80;
        var longExtra = longRoutes.Count == 0 ? 0 : longLabelWidth + longRoutes.Count * 20 + 24;
        var centerGap = hasRight ? Math.Max(210, cross.Count == 0 ? 0 : cross.Max(t => LabelWidth(t) + 112)) : 0;
        centerGap = Math.Max(centerGap, longExtra + (hasRight ? 16 : 0));
        var compX = margin;
        var baseLeft = Math.Max(isScoped ? 46 : 100, leftExtra + 24);
        var leftX = hasComposite ? compX + leftPad : baseLeft;
        var rightX = hasRight ? leftX + leftW + centerGap : leftX;
        var minRight = hasRight ? rightX + rightW : leftX + leftW + longExtra;
        var minWidth = minRight + (hasComposite ? rightPad + margin : 54);
        var internalCols = commonInternal.Count >= 5 ? 2 : 1;
        if (commonInternal.Count > 0)
        {
            var maxInternal = commonInternal.Max(t => SvgHelper.EstimateTextWidth(t.FormatLabel(), 11.5) + (isScoped && t.Id == entryTransitionId ? 54 : 18));
            minWidth = Math.Max(minWidth, margin * 2 + 40 + internalCols * (maxInternal + 24));
        }
        var totalW = Math.Max(minWidth, hasComposite ? 920 : 360);
        var compW = totalW - margin * 2;
        var actualSpan = minRight - leftX;
        var innerSpan = compW - leftPad - rightPad;
        if (hasComposite && innerSpan > actualSpan + 2)
        {
            var extra = innerSpan - actualSpan;
            if (hasRight) { centerGap += extra; rightX = leftX + leftW + centerGap; }
            else leftX += extra / 2;
        }

        const double frameTop = 4;
        const double headerH = 28;
        const double internalRowH = 24;
        const double internalPad = 10;
        var hasOuterInitial = hasComposite && diagram.Regions[0].Pseudostates.Count > 0;
        var compY = frameTop + 4 + (hasOuterInitial && !isScoped ? 48 : 0);
        var internalRows = commonInternal.Count == 0 ? 0 : (int)Math.Ceiling(commonInternal.Count / (double)internalCols);
        var internalCompH = commonInternal.Count == 0 ? 0 : internalPad * 2 + internalRows * internalRowH;
        var compSubTop = hasComposite ? compY + headerH + internalCompH : frameTop;
        var topPad = !isScoped && initialIds.Count > 0 ? 68 : 30;
        var minSlotGap = 96.0;
        var slotStates = new List<UmlState>[maxSlot + 1];
        for (var i = 0; i <= maxSlot; i++) slotStates[i] = [];
        foreach (var state in states) slotStates[boxes[state.Id].Slot].Add(state);
        var slotHeights = new double[maxSlot + 1];
        for (var i = 0; i <= maxSlot; i++)
        {
            var inSlot = slotStates[i];
            var h = inSlot.Count == 0 ? 48 : inSlot.Max(s => boxes[s.Id].H);
            foreach (var state in inSlot)
                if (localGroups.TryGetValue(state.Id, out var localList) && localList.Count >= 2)
                    h = Math.Max(h, (localList.Count - 1) * localStep + 30);
            if (tracks.TryGetValue(i, out var group)) h = Math.Max(h, group.Count * TrackStep(group));
            slotHeights[i] = h;
        }
        var slotCy = new double[maxSlot + 1];
        var yCursor = compSubTop + topPad;
        for (var i = 0; i <= maxSlot; i++)
        {
            slotCy[i] = yCursor + slotHeights[i] / 2;
            yCursor += slotHeights[i] + (i < maxSlot ? minSlotGap : 0);
        }
        foreach (var state in states)
        {
            var box = boxes[state.Id];
            box.Cx = box.Col == 0 ? leftX + leftW / 2 : rightX + rightW / 2;
            box.Cy = slotCy[box.Slot];
        }
        var compBottom = boxes.Count == 0 ? yCursor : boxes.Values.Max(b => b.Cy + b.H / 2) + 32;
        var publicLayout = new UmlLayout();
        foreach (var box in boxes.Values)
            publicLayout.Shapes[box.State.Id] = new UmlBounds(box.Cx - box.W / 2, box.Cy - box.H / 2, box.W, box.H);
        foreach (var owner in allStates.Where(state => state.IsComposite))
            publicLayout.Shapes[owner.Id] = new UmlBounds(compX, compY, compW, compBottom - compY);

        if (!isScoped)
        {
            foreach (var region in regions)
            foreach (var initial in region.Pseudostates)
            {
                var t = region.Transitions.FirstOrDefault(t => t.SourceId == initial.Id);
                var x = compX + 24;
                var y = compY + headerH + 14;
                if (t is not null)
                {
                    var target = publicLayout.Shapes[t.TargetId];
                    x = target.Cx;
                    y = target.Y - 40;
                    publicLayout.Edges[t.Id] = [new(x, y + 8), new(x, target.Y - 2)];
                }
                publicLayout.Shapes[initial.Id] = new(x - 8, y - 8, 16, 16);
            }
        }

        var labelRects = new List<(double X1, double Y1, double X2, double Y2)>();
        var boxRects = boxes.Values
            .Select(box => (X1: box.Cx - box.W / 2, Y1: box.Cy - box.H / 2,
                X2: box.Cx + box.W / 2, Y2: box.Cy + box.H / 2))
            .ToArray();
        (double X, double Y) PlaceLabel(double preferredX, double preferredY, IReadOnlyList<string> lines)
        {
            IEnumerable<(double X, double Y)> Candidates()
            {
                yield return (preferredX, preferredY);
                for (var step = 1; ; step++)
                {
                    var offset = step * 24.0;
                    yield return (preferredX, preferredY - offset);
                    yield return (preferredX, preferredY + offset);
                    yield return (preferredX - offset, preferredY);
                    yield return (preferredX + offset, preferredY);
                }
            }
            var position = Candidates().First(candidate =>
            {
                var rect = SvgHelper.LabelRect(candidate.X, candidate.Y, lines);
                return !boxRects.Any(box => SvgHelper.RectOverlaps(box, rect)) &&
                    !labelRects.Any(existing => SvgHelper.RectOverlaps(existing, rect));
            });
            labelRects.Add(SvgHelper.LabelRect(position.X, position.Y, lines));
            return position;
        }
        var localRoutes = new List<LocalRoute>();
        for (var i = 0; i < local.Count; i++)
        {
            var t = local[i];
            if (!boxes.TryGetValue(t.TargetId, out var box) || !localWall.TryGetValue(t.Id, out var wall)) continue;
            var group = localGroups[t.TargetId];
            var idx = group.IndexOf(t);
            var count = group.Count;
            var trackY = count == 1 ? box.Cy : box.Cy + (idx - (count - 1) / 2.0) * localStep;
            var maxPort = Math.Max(4, box.H / 2 - 10);
            var portY = count == 1 ? box.Cy : box.Cy + Math.Clamp((idx - (count - 1) / 2.0) * (2 * maxPort / Math.Max(1, count - 1)), -maxPort, maxPort);
            double badgeX, x1, x2, crank, entryX;
            if (wall == WallSide.Left)
            {
                badgeX = compX + 4; x1 = badgeX + MenuBadgeSize; x2 = box.Cx - box.W / 2 - 2; crank = x2 - 14; entryX = x1 + 10;
            }
            else
            {
                badgeX = compX + compW - 4 - MenuBadgeSize; x1 = badgeX; x2 = box.Cx + box.W / 2 + 2; crank = x2 + 14; entryX = x1 - 10;
            }
            if (localTransitionLegend is null) x1 = wall == WallSide.Left ? compX : compX + compW;
            var points = Math.Abs(trackY - portY) < 1 ? new List<(double X, double Y)> { (x1, trackY), (x2, trackY) }
                : new List<(double X, double Y)> { (x1, trackY), (crank, trackY), (crank, portY), (x2, portY) };
            localRoutes.Add(new LocalRoute(t, points, badgeX, trackY, entryX, t.FormatLabel(), i));
            publicLayout.Edges[t.Id] = points.Select(p => new UmlPoint(p.X, p.Y)).ToArray();
            if (localTransitionLegend is null && t.FormatLabel().Length > 0)
            {
                var lines = Lines(t);
                var label = PlaceLabel((x1 + crank) / 2, trackY, lines);
                publicLayout.Labels[t.Id] = ToBounds(SvgHelper.LabelRect(label.X, label.Y, lines));
            }
        }

        var crossRoutes = new List<TransitionRoute>();
        for (var i = 0; i < cross.Count; i++)
        {
            var t = cross[i];
            var from = boxes[t.SourceId];
            var to = boxes[t.TargetId];
            var forward = to.Col > from.Col;
            var l = forward ? from : to;
            var r = forward ? to : from;
            var group = tracks[r.Slot];
            var index = group.IndexOf(t);
            var y = r.Cy + Offset(index, group.Count, TrackStep(group));
            var lx = l.Cx + l.W / 2 + (forward ? 0 : 2);
            var rx = r.Cx - r.W / 2 - (forward ? 2 : 0);
            var ly = PortY(l, t);
            var ry = PortY(r, t);
            var shift = Math.Min(16, Math.Abs(index - (group.Count - 1) / 2.0) * 8);
            var leftBend = lx + 24 + shift;
            var rightBend = rx - 24 - shift;
            List<(double X, double Y)> points = [(lx, ly)];
            if (Math.Abs(y - ly) >= 1) points.AddRange([(leftBend, ly), (leftBend, y)]);
            if (Math.Abs(y - ry) >= 1) points.AddRange([(rightBend, y), (rightBend, ry)]);
            points.Add((rx, ry));
            if (!forward) points.Reverse();
            var lines = Lines(t);
            var label = PlaceLabel((lx + rx) / 2, y, lines);
            var entryX = points[0].X + (forward ? 16 : -16);
            var route = new TransitionRoute(t, points, lines, label.X, label.Y, entryX, points[0].Y,
                entryX, points[0].Y - 19, i);
            crossRoutes.Add(route);
            publicLayout.Edges[t.Id] = points.Select(p => new UmlPoint(p.X, p.Y)).ToArray();
            publicLayout.Labels[t.Id] = ToBounds(SvgHelper.LabelRect(label.X, label.Y, lines));
        }

        var sameAdjRoutes = new List<TransitionRoute>();
        for (var i = 0; i < adjacent.Count; i++)
        {
            var t = adjacent[i]; var f = boxes[t.SourceId]; var to = boxes[t.TargetId];
            var group = pairGroups[SvgHelper.MakeUndirectedPair(t.SourceId, t.TargetId)];
            var idx = group.IndexOf(t); var count = group.Count;
            var x = f.Cx + Offset(idx, count, Math.Min(44, (Math.Min(f.W, to.W) - 32) / Math.Max(1, count - 1)));
            var down = to.Slot > f.Slot;
            var y1 = down ? f.Cy + f.H / 2 : f.Cy - f.H / 2;
            var y2 = down ? to.Cy - to.H / 2 - 2 : to.Cy + to.H / 2 + 2;
            var lines = Lines(t);
            var dx = count == 1 ? 0 : Math.Sign(x - f.Cx) * (SvgHelper.LabelPillSize(lines).Width / 2 + 7);
            var label = PlaceLabel(x + dx, (y1 + y2) / 2, lines);
            var route = new TransitionRoute(t, [(x, y1), (x, y2)], lines, label.X, label.Y, x, y1 + (down ? 14 : -14), x + 26, y1 + (down ? 14 : -14), i);
            sameAdjRoutes.Add(route);
            publicLayout.Edges[t.Id] = route.Points.Select(p => new UmlPoint(p.X, p.Y)).ToArray();
            publicLayout.Labels[t.Id] = ToBounds(SvgHelper.LabelRect(label.X, label.Y, lines));
        }

        var sameLongRoutes = new List<TransitionRoute>();
        for (var i = 0; i < longRoutes.Count; i++)
        {
            var t = longRoutes[i]; var f = boxes[t.SourceId]; var to = boxes[t.TargetId];
            var side = f.Col == 0 ? 1 : -1;
            var edgeFrom = f.Cx + side * f.W / 2;
            var edgeTo = to.Cx + side * (to.W / 2 + 2);
            var laneStart = f.Col == 0 ? leftX + leftW : rightX;
            var lane = laneStart + side * (longLabelWidth + i * 20);
            var y1 = PortY(f, t);
            var y2 = PortY(to, t);
            var group = tracks[f.Slot];
            var index = group.IndexOf(t);
            var y = f.Cy + Offset(index, group.Count, TrackStep(group));
            var bend = edgeFrom + side * (24 + (index % 3) * 8);
            List<(double X, double Y)> points = [(edgeFrom, y1)];
            if (Math.Abs(y - y1) >= 1) points.AddRange([(bend, y1), (bend, y)]);
            points.AddRange([(lane, y), (lane, y2), (edgeTo, y2)]);
            var lines = Lines(t);
            var label = PlaceLabel(laneStart + side * (longLabelWidth / 2 + 12), y, lines);
            var entryX = edgeFrom + side * 16;
            var route = new TransitionRoute(t, points, lines, label.X, label.Y, entryX, y1, entryX, y1 - 18, i);
            sameLongRoutes.Add(route);
            publicLayout.Edges[t.Id] = points.Select(p => new UmlPoint(p.X, p.Y)).ToArray();
            publicLayout.Labels[t.Id] = ToBounds(SvgHelper.LabelRect(label.X, label.Y, lines));
        }

        if (isScoped && entryTransitionId != null)
        {
            foreach (var routes in new[] { crossRoutes, sameAdjRoutes, sameLongRoutes })
            {
                var index = routes.FindIndex(route => route.Transition.Id == entryTransitionId);
                if (index < 0) continue;
                var route = routes[index];
                var position = PlaceLabel(route.EntryLabelX, route.EntryLabelY, ["始点"]);
                routes[index] = route with { EntryLabelX = position.X, EntryLabelY = position.Y };
            }
        }
        return new PreparedLayout
        {
            Diagram = diagram, IsScoped = isScoped, EntryTransitionId = entryTransitionId,
            TotalW = totalW, CompBottom = compBottom,
            CompHeaderH = headerH, InternalCompH = internalCompH, InternalPadY = internalPad, InternalRowH = internalRowH,
            InternalCols = internalCols, InternalRows = internalRows, HasComposite = hasComposite,
            CommonInternal = commonInternal, LocalTransitions = local, InterScreenTransitions = inter,
            ScreenInternalsByScreen = screenInternals, Boxes = boxes, LocalRoutes = localRoutes,
            CrossRoutes = crossRoutes, SameAdjRoutes = sameAdjRoutes, SameLongRoutes = sameLongRoutes,
            PublicLayout = publicLayout,
        };
    }

    private static UmlBounds ToBounds((double X1, double Y1, double X2, double Y2) rect) =>
        new(rect.X1, rect.Y1, rect.X2 - rect.X1, rect.Y2 - rect.Y1);

    private static void AssignColumns(IReadOnlyList<UmlState> states, Dictionary<string, StateBox> boxes,
        IReadOnlyList<UmlTransition> transitions, string? initial)
    {
        if (states.Count <= 1)
        {
            foreach (var state in states) { boxes[state.Id].Col = 0; boxes[state.Id].Slot = 0; }
            return;
        }
        var outMap = transitions.GroupBy(t => t.SourceId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(t => t.TargetId).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var inMap = transitions.GroupBy(t => t.TargetId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(t => t.SourceId).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var rightSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var state in states)
        {
            if (state.Id == initial) continue;
            var ins = inMap.TryGetValue(state.Id, out var i) ? i : [];
            var outs = outMap.TryGetValue(state.Id, out var o) ? o : [];
            if (ins.Count == 0 && outs.Count == 0 || ins.Count == 1 && outs.All(t => t == ins[0])) rightSet.Add(state.Id);
        }
        if (rightSet.Count == 0)
        {
            var depth = new Dictionary<string, int>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            var root = initial ?? states[0].Id; depth[root] = 0; queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var u = queue.Dequeue();
                if (!outMap.TryGetValue(u, out var outs)) continue;
                foreach (var v in outs) if (depth.TryAdd(v, depth[u] + 1)) queue.Enqueue(v);
            }
            var index = 0;
            foreach (var state in states) { var d = depth.TryGetValue(state.Id, out var value) ? value : index; if (d % 2 == 1) rightSet.Add(state.Id); index++; }
        }
        var left = states.Where(s => !rightSet.Contains(s.Id)).Select(s => s.Id).ToList();
        if (initial is not null && left.Remove(initial)) left.Insert(0, initial);
        for (var i = 0; i < left.Count; i++) { boxes[left[i]].Col = 0; boxes[left[i]].Slot = i; }
        var used = new HashSet<int>();
        foreach (var state in states.Where(s => rightSet.Contains(s.Id)))
        {
            var partners = new List<int>();
            if (inMap.TryGetValue(state.Id, out var ins)) partners.AddRange(ins.Where(id => !rightSet.Contains(id)).Select(id => boxes[id].Slot));
            if (outMap.TryGetValue(state.Id, out var outs)) partners.AddRange(outs.Where(id => !rightSet.Contains(id)).Select(id => boxes[id].Slot));
            var slot = partners.Count == 0 ? 0 : (int)Math.Round(partners.Average());
            while (!used.Add(slot)) slot++;
            boxes[state.Id].Col = 1; boxes[state.Id].Slot = slot;
        }
    }
}
