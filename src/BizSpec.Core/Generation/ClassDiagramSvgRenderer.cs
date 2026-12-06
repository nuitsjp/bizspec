using System.Text;
using BizSpec.Core.Models;

namespace BizSpec.Core.Generation;

/// <summary>
/// ビジネスオブジェクトと属性・状態軸・継承・関連を UML クラス図（SVG）として決定論的に描画する。
/// layouts/class-diagram.yaml に該当ビューの手動レイアウトがある場合はそれを優先適用し、
/// 未指定の場合は自動で決定論的にレイアウトする。
/// </summary>
public sealed class ClassDiagramSvgRenderer
{
    private sealed class BoxNode
    {
        public required BusinessObject Obj { get; init; }
        public required string GroupName { get; init; }
        public required bool IsExternal { get; init; }
        public required int OrderIndex { get; init; }
        public List<string> HeaderLines { get; init; } = [];
        public string? StereotypeText { get; init; }
        public List<string> AttrLines { get; init; } = [];
        public List<string> StateLines { get; init; } = [];
        public int Rank { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double HeaderH { get; set; }
        public double AttrH { get; set; }
        public double Cx => X + W / 2.0;
        public double Cy => Y + H / 2.0;
        public double Right => X + W;
        public double Bottom => Y + H;
    }

    private sealed class BandLayout
    {
        public required string Name { get; init; }
        public required bool IsExternalBand { get; init; }
        public List<BoxNode> Nodes { get; } = [];
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    private sealed record RelEdge(BoxNode From, BoxNode To, ObjectRelation Rel, bool IsCrossBand);

    public const string AllViewKey = "all";
    public const string DefaultGroupName = "ビジネスオブジェクト";

    public static string GroupViewKey(string groupName) => $"group:{groupName}";

    public static string ResolveViewKey(string? groupFilter) =>
        string.IsNullOrWhiteSpace(groupFilter) ? AllViewKey : GroupViewKey(groupFilter);

    public static string GroupOf(BusinessObject o) =>
        string.IsNullOrWhiteSpace(o.Group) ? DefaultGroupName : o.Group.Trim();

    // 注目するビジネスオブジェクト自身と、継承元・継承先・関係先・関係元
    public static bool IsFocusNeighbor(BusinessObject focus, BusinessObject o) =>
        o == focus
        || o.Id == focus.Extends
        || o.Extends == focus.Id
        || focus.Relations.Any(r => r.To == o.Id)
        || o.Relations.Any(r => r.To == focus.Id);

    public static IReadOnlyList<string> GetOrderedGroups(BizSpecModel model)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var obj in model.Objects)
        {
            var g = GroupOf(obj);
            if (seen.Add(g)) list.Add(g);
        }
        return list;
    }

    public string Render(
        BizSpecModel model,
        string? groupFilter = null,
        string? markerSuffix = null,
        bool includeLayoutHandles = false,
        string? focusObjectId = null) =>
        RenderCore(model, groupFilter, markerSuffix, includeLayoutHandles, focusObjectId, useSharedMarkers: false);

    internal string RenderCore(
        BizSpecModel model,
        string? groupFilter = null,
        string? markerSuffix = null,
        bool includeLayoutHandles = false,
        string? focusObjectId = null,
        bool useSharedMarkers = false,
        IReadOnlyDictionary<string, BusinessObject>? objectsById = null)
    {
        var allById = objectsById ?? model.Objects.ToFirstById(o => o.Id);
        // 注目するビジネスオブジェクトを指定したときは、それと直接の継承・関係でつながるものだけを自動レイアウトで描く
        var focus = focusObjectId is null ? null : allById[focusObjectId];

        var viewKey = ResolveViewKey(groupFilter);
        ClassDiagramViewLayout? viewLayout = null;
        if (focus is null) model.ClassDiagramLayout?.Views.TryGetValue(viewKey, out viewLayout);
        var hasManualLayout = viewLayout is not null && viewLayout.Nodes.Count > 0;

        // 表示対象ノードを構築
        var included = new Dictionary<string, BoxNode>(StringComparer.Ordinal);
        var primaryObjects = focus is not null
            ? model.Objects.Where(o => IsFocusNeighbor(focus, o)).OrderBy(o => o == focus ? 0 : 1).ToList()
            : string.IsNullOrWhiteSpace(groupFilter)
                ? model.Objects.ToList()
                : model.Objects.Where(o => string.Equals(GroupOf(o), groupFilter, StringComparison.Ordinal)).ToList();

        for (var i = 0; i < primaryObjects.Count; i++)
        {
            var obj = primaryObjects[i];
            included[obj.Id] = BuildNode(obj, GroupOf(obj), isExternal: false, orderIndex: i);
        }

        // グループ絞り込み時は、直接参照・継承する別グループ要素を外部参照箱として添える
        if (!string.IsNullOrWhiteSpace(groupFilter))
        {
            var extOrder = 1000;
            foreach (var obj in primaryObjects)
            {
                void TryAddExternal(string? targetId)
                {
                    if (string.IsNullOrWhiteSpace(targetId) || included.ContainsKey(targetId)) return;
                    if (!allById.TryGetValue(targetId, out var target)) return;
                    included[target.Id] = BuildNode(target, GroupOf(target), isExternal: true, orderIndex: extOrder++);
                }

                TryAddExternal(obj.Extends);
                foreach (var rel in obj.Relations) TryAddExternal(rel.To);
            }
        }

        // バンド（パッケージ）分け
        var bands = new List<BandLayout>();
        if (string.IsNullOrWhiteSpace(groupFilter))
        {
            foreach (var g in GetOrderedGroups(model))
            {
                var band = new BandLayout { Name = g, IsExternalBand = false };
                band.Nodes.AddRange(included.Values.Where(n => !n.IsExternal && n.GroupName == g).OrderBy(n => n.OrderIndex));
                if (band.Nodes.Count > 0) bands.Add(band);
            }
        }
        else
        {
            var mainBand = new BandLayout { Name = groupFilter!, IsExternalBand = false };
            mainBand.Nodes.AddRange(included.Values.Where(n => !n.IsExternal).OrderBy(n => n.OrderIndex));
            if (mainBand.Nodes.Count > 0) bands.Add(mainBand);

            var extNodes = included.Values.Where(n => n.IsExternal).OrderBy(n => n.OrderIndex).ToList();
            if (extNodes.Count > 0)
            {
                var extBand = new BandLayout { Name = "他グループからの参照先", IsExternalBand = true };
                extBand.Nodes.AddRange(extNodes);
                bands.Add(extBand);
            }
        }

        const double framePad = 14;
        const double headerH = 26;
        const double legendH = 34.0;

        double totalW;
        double totalH;
        double bandLeftRef;
        double bandRightRef;
        double manualMinX = 10.0;
        double manualMinY = framePad + headerH + 2.0;

        if (hasManualLayout)
        {
            // 手動レイアウトを適用（未指定ノードは下部に自動補完）
            double maxManualBottom = framePad + headerH + 60;
            var placedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, node) in included)
            {
                if (viewLayout!.Nodes.TryGetValue(id, out var nl))
                {
                    node.X = nl.X;
                    node.Y = nl.Y;
                    if (nl.W.HasValue && nl.W.Value > 40) node.W = nl.W.Value;
                    if (nl.H.HasValue && nl.H.Value > node.H) node.H = nl.H.Value;
                    placedIds.Add(id);
                    if (node.Bottom > maxManualBottom) maxManualBottom = node.Bottom;
                }
            }

            // 未指定ノードがあれば下部に並べる
            var unplaced = included.Values.Where(n => !placedIds.Contains(n.Obj.Id)).OrderBy(n => n.OrderIndex).ToList();
            var ux = framePad + 40.0;
            var uy = maxManualBottom + 60.0;
            foreach (var n in unplaced)
            {
                n.X = ux;
                n.Y = uy;
                ux += n.W + 30;
            }

            // バンド矩形（明示指定があればそれを、なければ内包ノードから自動フィット）
            var mainBandNames = bands.Where(b => !b.IsExternalBand).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var band in bands)
            {
                var allowBandLookup = !band.IsExternalBand || !mainBandNames.Contains(band.Name);
                if (allowBandLookup && viewLayout!.Bands.TryGetValue(band.Name, out var br))
                {
                    band.X = br.X;
                    band.Y = br.Y;
                    band.W = br.W;
                    band.H = br.H;
                }
                else if (band.Nodes.Count > 0)
                {
                    var minX = band.Nodes.Min(n => n.X) - 22;
                    var minY = band.Nodes.Min(n => n.Y) - 38;
                    var maxX = band.Nodes.Max(n => n.Right) + 22;
                    var maxY = band.Nodes.Max(n => n.Bottom) + 22;
                    band.X = Math.Max(framePad + 12, minX);
                    band.Y = Math.Max(framePad + headerH + 12, minY);
                    band.W = Math.Max(220, maxX - band.X);
                    band.H = Math.Max(100, maxY - band.Y);
                }
            }

            var contentMinX = included.Values.Count > 0 ? included.Values.Min(n => n.X) : 10.0;
            var contentMinY = included.Values.Count > 0 ? included.Values.Min(n => n.Y) : framePad + headerH + 2.0;
            var contentMaxX = included.Values.Count > 0 ? included.Values.Max(n => n.Right) : 640;
            var contentMaxY = included.Values.Count > 0 ? included.Values.Max(n => n.Bottom) : 240;
            if (bands.Count > 0)
            {
                contentMinX = Math.Min(contentMinX, bands.Min(b => b.X));
                contentMinY = Math.Min(contentMinY, bands.Min(b => b.Y));
                contentMaxX = Math.Max(contentMaxX, bands.Max(b => b.X + b.W));
                contentMaxY = Math.Max(contentMaxY, bands.Max(b => b.Y + b.H));
            }
            foreach (var el in viewLayout!.Edges)
            {
                foreach (var pt in el.Points)
                {
                    if (pt.Count >= 2)
                    {
                        contentMinX = Math.Min(contentMinX, pt[0] - 20);
                        contentMinY = Math.Min(contentMinY, pt[1] - 20);
                        contentMaxX = Math.Max(contentMaxX, pt[0] + 40);
                        contentMaxY = Math.Max(contentMaxY, pt[1] + 24);
                    }
                }
                if (el.LabelPos is { Count: 2 })
                {
                    contentMinX = Math.Min(contentMinX, el.LabelPos[0] - 50);
                    contentMinY = Math.Min(contentMinY, el.LabelPos[1] - 20);
                    contentMaxX = Math.Max(contentMaxX, el.LabelPos[0] + 70);
                    contentMaxY = Math.Max(contentMaxY, el.LabelPos[1] + 24);
                }
            }
            foreach (var inh in viewLayout!.Inheritances.Values)
            {
                if (inh.Bus.HasValue)
                {
                    contentMinY = Math.Min(contentMinY, inh.Bus.Value - 16);
                    contentMaxY = Math.Max(contentMaxY, inh.Bus.Value + 16);
                }
                if (inh.BusX.HasValue)
                {
                    contentMinX = Math.Min(contentMinX, inh.BusX.Value - 16);
                    contentMaxX = Math.Max(contentMaxX, inh.BusX.Value + 16);
                }
                if (inh.LabelPos is { Count: 2 })
                {
                    contentMinX = Math.Min(contentMinX, inh.LabelPos[0] - 50);
                    contentMinY = Math.Min(contentMinY, inh.LabelPos[1] - 20);
                    contentMaxX = Math.Max(contentMaxX, inh.LabelPos[0] + 70);
                    contentMaxY = Math.Max(contentMaxY, inh.LabelPos[1] + 24);
                }
            }

            bandLeftRef = bands.Count > 0 ? bands.Min(b => b.X) : framePad + 24;
            bandRightRef = bands.Count > 0 ? bands.Max(b => b.X + b.W) : contentMaxX;
            totalW = Math.Max(720, contentMaxX + framePad + 28);
            totalH = Math.Max(260, contentMaxY + 24 + legendH + framePad);
            manualMinX = contentMinX;
            manualMinY = contentMinY;
        }
        else
        {
            // 自動レイアウト
            const double bandPadX = 28;
            const double bandTopPad = 42;
            const double bandBottomPad = 28;
            const double colGapX = 34;
            const double rowGapY = 68;
            const double bandGapY = 58;
            const double sideChannelPad = 132;

            // 隣り合うボックスを関係線でつなぐときは、関係ラベルが収まるだけ間を空ける（ペアごとにキャッシュ）
            var gapCache = new Dictionary<(string, string), double>();
            double GapBetween(BoxNode a, BoxNode b)
            {
                var key = SvgHelper.MakeUndirectedPair(a.Obj.Id, b.Obj.Id);
                if (gapCache.TryGetValue(key, out var cached)) return cached;
                double maxLabelW = 0;
                foreach (var rel in a.Obj.Relations)
                {
                    if (rel.To != b.Obj.Id) continue;
                    var t = BuildRelationLabel(rel);
                    if (t.Length > 0)
                    {
                        var w = SvgHelper.EstimateTextWidth(t, 11.5);
                        if (w > maxLabelW) maxLabelW = w;
                    }
                }
                foreach (var rel in b.Obj.Relations)
                {
                    if (rel.To != a.Obj.Id) continue;
                    var t = BuildRelationLabel(rel);
                    if (t.Length > 0)
                    {
                        var w = SvgHelper.EstimateTextWidth(t, 11.5);
                        if (w > maxLabelW) maxLabelW = w;
                    }
                }
                var gap = maxLabelW <= 0 ? colGapX : Math.Max(colGapX, maxLabelW + 36);
                gapCache[key] = gap;
                return gap;
            }

            double RowWidth(List<BoxNode> row)
            {
                double total = 0;
                for (var i = 0; i < row.Count; i++)
                {
                    total += row[i].W;
                    if (i + 1 < row.Count) total += GapBetween(row[i], row[i + 1]);
                }
                return total;
            }

            var maxBandW = 680.0;
            var bandRows = new Dictionary<BandLayout, List<(List<BoxNode> Row, double Width, double MaxH)>>();

            foreach (var band in bands)
            {
                var rows = ComputeBandRows(band);
                var rowMetrics = new List<(List<BoxNode> Row, double Width, double MaxH)>(rows.Count);

                double widestRow = 0;
                double totalRowsH = 0;
                for (var r = 0; r < rows.Count; r++)
                {
                    var row = rows[r];
                    var rw = RowWidth(row);
                    if (rw > widestRow) widestRow = rw;
                    var rh = row.Max(n => n.H);
                    rowMetrics.Add((row, rw, rh));
                    totalRowsH += rh;
                    if (r > 0) totalRowsH += rowGapY;
                }
                bandRows[band] = rowMetrics;

                band.W = Math.Max(420, widestRow + bandPadX * 2);
                band.H = bandTopPad + totalRowsH + bandBottomPad;
                if (band.W > maxBandW) maxBandW = band.W;
            }

            var bandX = framePad + sideChannelPad;
            var curBandY = framePad + headerH + 22;
            foreach (var band in bands)
            {
                band.X = bandX;
                band.Y = curBandY;
                band.W = maxBandW;

                var rowMetrics = bandRows[band];
                var curY = band.Y + bandTopPad;
                foreach (var (row, rowW, rowMaxH) in rowMetrics)
                {
                    var startX = band.X + (band.W - rowW) / 2.0;
                    var cx = startX;
                    for (var i = 0; i < row.Count; i++)
                    {
                        var n = row[i];
                        n.X = cx;
                        n.Y = curY + (rowMaxH - n.H) / 2.0;
                        if (i + 1 < row.Count) cx += n.W + GapBetween(n, row[i + 1]);
                    }
                    curY += rowMaxH + rowGapY;
                }

                curBandY += band.H + bandGapY;
            }

            bandLeftRef = bandX;
            bandRightRef = bandX + maxBandW;
            totalW = bandX + maxBandW + sideChannelPad + framePad;
            totalH = Math.Max(240, curBandY - bandGapY + 20 + legendH + framePad);
        }

        // 関係リストを収集（外部参照箱を始点とする関係は出さない）
        var relEdges = new List<RelEdge>();
        foreach (var node in included.Values.Where(n => !n.IsExternal).OrderBy(n => n.OrderIndex))
        {
            foreach (var rel in node.Obj.Relations)
            {
                if (!included.TryGetValue(rel.To, out var target)) continue;
                if (focus is not null && node.Obj != focus && target.Obj != focus) continue;
                var isCross = !string.Equals(node.GroupName, target.GroupName, StringComparison.Ordinal);
                relEdges.Add(new RelEdge(node, target, rel, isCross));
            }
        }

        // マーカー ID
        string arrId, arrCrossId, compId, aggId;
        if (useSharedMarkers)
        {
            arrId = SvgHelper.SharedCdMarker;
            arrCrossId = SvgHelper.SharedCdMarkerCross;
            compId = SvgHelper.SharedCdCompMarker;
            aggId = SvgHelper.SharedCdAggMarker;
        }
        else
        {
            var mfx = string.IsNullOrEmpty(markerSuffix) ? "cd" : $"cd-{SvgHelper.SanitizeId(markerSuffix)}";
            arrId = $"{mfx}-arr";
            arrCrossId = $"{mfx}-arr-cross";
            compId = $"{mfx}-comp";
            aggId = $"{mfx}-agg";
        }

        var sb = new StringBuilder();
        var titleLabel = focus is not null ? $"class {focus.Name}" : string.IsNullOrWhiteSpace(groupFilter) ? $"class {model.Manifest.Name}" : $"class {groupFilter}";
        var layoutViewAttr = includeLayoutHandles ? $" data-cd-view=\"{SvgHelper.Esc(viewKey)}\"" : "";
        var vbX = hasManualLayout ? Math.Min(10.0, manualMinX - 16.0) : 10.0;
        var vbY = hasManualLayout ? Math.Min(framePad + headerH + 2.0, manualMinY - 16.0) : framePad + headerH + 2.0;
        var vbW = Math.Max(100, totalW - vbX - 10.0);
        var vbH = Math.Max(100, totalH - vbY - framePad + 4.0);
        sb.Append($"<svg class=\"diagram-svg\"{layoutViewAttr} viewBox=\"{SvgHelper.F(vbX)} {SvgHelper.F(vbY)} {SvgHelper.F(vbW)} {SvgHelper.F(vbH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(titleLabel)} クラス図\">");
        if (!useSharedMarkers)
        {
            sb.Append("<defs>");
            SvgHelper.AppendClassDiagramArrowMarker(sb, arrId, "cd-mk");
            SvgHelper.AppendClassDiagramArrowMarker(sb, arrCrossId, "cd-mk-cross");
            SvgHelper.AppendClassDiagramDiamondMarker(sb, compId, "cd-dia-comp");
            SvgHelper.AppendClassDiagramDiamondMarker(sb, aggId, "cd-dia-agg");
            sb.Append("</defs>");
        }

        // パッケージ（グループ）バンド背景
        foreach (var band in bands)
        {
            var bandCls = band.IsExternalBand ? "cd-band cd-band-ext" : "cd-band";
            sb.Append($"<rect class=\"{bandCls}\" x=\"{SvgHelper.F(band.X)}\" y=\"{SvgHelper.F(band.Y)}\" width=\"{SvgHelper.F(band.W)}\" height=\"{SvgHelper.F(band.H)}\" rx=\"6\"/>");
            sb.Append($"<text class=\"cd-band-title\" x=\"{SvgHelper.F(band.X + 14)}\" y=\"{SvgHelper.F(band.Y + 22)}\">{SvgHelper.Esc(band.Name)}</text>");
        }

        var labelPills = new List<string>();

        // 1. 汎化（継承）ツリーを親ごとに束ねて描画
        var inheritParentIds = new HashSet<string>(StringComparer.Ordinal);
        var inheritGroups = included.Values
            .Where(n => !n.IsExternal && !string.IsNullOrWhiteSpace(n.Obj.Extends) && included.ContainsKey(n.Obj.Extends!))
            .Where(n => focus is null || n.Obj == focus || n.Obj.Extends == focus.Id)
            .GroupBy(n => n.Obj.Extends!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var grp in inheritGroups)
        {
            var parent = included[grp.Key];
            inheritParentIds.Add(parent.Obj.Id);
            var children = grp.OrderBy(c => c.Cx).ThenBy(c => c.Cy).ToList();

            InheritanceLayout? inhLayout = null;
            viewLayout?.Inheritances.TryGetValue(parent.Obj.Id, out inhLayout);

            RenderInheritance(sb, parent, children, inhLayout, labelPills);
        }

        // 2. 関係線（コンポジション・集約・関連・依存）を描画
        var pairGroups = new Dictionary<(string, string), List<RelEdge>>();
        foreach (var e in relEdges)
        {
            var pk = SvgHelper.MakeUndirectedPair(e.From.Obj.Id, e.To.Obj.Id);
            if (!pairGroups.TryGetValue(pk, out var list)) pairGroups[pk] = list = [];
            list.Add(e);
        }

        Dictionary<(string From, string To), List<EdgeLayout>>? manualEdgesByPair = null;
        if (viewLayout is { Edges.Count: > 0 })
        {
            manualEdgesByPair = new Dictionary<(string From, string To), List<EdgeLayout>>();
            foreach (var el in viewLayout.Edges)
            {
                var k = (el.From, el.To);
                if (!manualEdgesByPair.TryGetValue(k, out var list)) manualEdgesByPair[k] = list = [];
                list.Add(el);
            }
        }

        var bandIndexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var bi = 0; bi < bands.Count; bi++)
        {
            foreach (var n in bands[bi].Nodes) bandIndexOf[n.Obj.Id] = bi;
        }

        var usedManualEdges = new HashSet<EdgeLayout>(ReferenceEqualityComparer.Instance);
        var leftLaneIdx = 0;
        var rightLaneIdx = 0;
        var interBandIdx = new Dictionary<int, int>();
        var placedLabels = new List<(double X1, double Y1, double X2, double Y2)>();

        foreach (var edge in relEdges)
        {
            var manualEdge = FindManualEdge(manualEdgesByPair, edge, usedManualEdges);
            if (manualEdge is { Hide: true }) continue;

            var kind = string.IsNullOrWhiteSpace(edge.Rel.Kind) ? "association" : edge.Rel.Kind;
            var isDashed = kind == "dependency" || (edge.IsCrossBand && manualEdge is null);
            var lineCls = edge.IsCrossBand ? "cd-rel cd-rel-cross" : (kind == "dependency" ? "cd-rel cd-rel-dep" : "cd-rel");
            var markerStart = kind switch
            {
                "composition" => $" marker-start=\"url(#{compId})\"",
                "aggregation" => $" marker-start=\"url(#{aggId})\"",
                _ => "",
            };
            var markerEnd = $" marker-end=\"url(#{(edge.IsCrossBand ? arrCrossId : arrId)})\"";

            List<(double X, double Y)> pts;
            (double X, double Y) labelPos;
            bool respectExactLabelPos = false;

            if (manualEdge is not null)
            {
                (pts, labelPos) = RouteManualEdge(edge, manualEdge);
                respectExactLabelPos = manualEdge.LabelPos is { Count: 2 };
            }
            else
            {
                var pairList = pairGroups[SvgHelper.MakeUndirectedPair(edge.From.Obj.Id, edge.To.Obj.Id)];
                var idxInPair = pairList.IndexOf(edge);
                var pairOffset = (idxInPair - (pairList.Count - 1) / 2.0) * 24.0;

                (pts, labelPos) = hasManualLayout
                    ? RouteSmartManualNodeEdge(edge, pairOffset, idxInPair, inheritParentIds)
                    : RouteRelation(
                        edge,
                        pairOffset,
                        idxInPair,
                        bandLeftRef,
                        bandRightRef,
                        bands,
                        bandIndexOf,
                        inheritParentIds,
                        included.Values,
                        interBandIdx,
                        ref leftLaneIdx,
                        ref rightLaneIdx);
            }

            var pathData = SvgHelper.BuildPolylineData(pts);
            sb.Append($"<path class=\"{lineCls}\"{(isDashed ? " stroke-dasharray=\"5 3\"" : "")} d=\"{pathData}\"{markerStart}{markerEnd}/>");

            var labelText = BuildRelationLabel(edge.Rel);
            if (!string.IsNullOrEmpty(labelText))
            {
                var lblCls = edge.IsCrossBand ? "ft ft-loop" : "ft";
                var finalPos = respectExactLabelPos
                    ? labelPos
                    : ResolveLabelCollision(labelPos.X, labelPos.Y, labelText, framePad + 8, totalW - framePad - 8, placedLabels);
                labelPills.Add(SvgHelper.LabelPill(finalPos.X, finalPos.Y, labelText, lblCls));
            }
        }

        // 3. クラスボックスを描画
        foreach (var node in included.Values)
        {
            RenderClassBox(sb, node, includeLayoutHandles, focus is not null && node.Obj != focus);
        }

        // 4. ラベルピルを最前面に描画
        foreach (var pill in labelPills)
        {
            sb.Append(pill);
        }

        // 5. 凡例
        var ly = totalH - framePad - legendH + 4;
        var lx = Math.Max(vbX + 4, framePad + 12);
        sb.Append($"<g transform=\"translate({SvgHelper.F(lx)},{SvgHelper.F(ly)})\">");
        sb.Append($"<rect class=\"flg\" x=\"0\" y=\"0\" width=\"{SvgHelper.F(Math.Min(Math.Max(totalW - framePad * 2 - 24, 720), 750))}\" height=\"26\" rx=\"5\"/>");
        sb.Append("<polygon class=\"cd-dia-comp\" points=\"12,13 18,9 24,13 18,17\"/>");
        sb.Append("<line class=\"cd-rel\" x1=\"24\" y1=\"13\" x2=\"44\" y2=\"13\"/>");
        sb.Append("<text class=\"flt\" x=\"50\" y=\"17\">持つ（コンポジション）</text>");
        sb.Append("<polygon class=\"cd-dia-agg\" points=\"196,13 202,9 208,13 202,17\"/>");
        sb.Append("<line class=\"cd-rel\" x1=\"208\" y1=\"13\" x2=\"228\" y2=\"13\"/>");
        sb.Append("<text class=\"flt\" x=\"234\" y=\"17\">集約</text>");
        sb.Append("<polygon class=\"cd-tri\" points=\"274,13 284,8 284,18\"/>");
        sb.Append("<line class=\"cd-inh\" x1=\"284\" y1=\"13\" x2=\"304\" y2=\"13\"/>");
        sb.Append("<text class=\"flt\" x=\"310\" y=\"17\">種類・継承</text>");
        sb.Append("<line class=\"cd-rel\" x1=\"392\" y1=\"13\" x2=\"422\" y2=\"13\"/>");
        sb.Append("<text class=\"flt\" x=\"428\" y=\"17\">関連</text>");
        sb.Append("<line class=\"cd-rel cd-rel-cross\" stroke-dasharray=\"5 3\" x1=\"474\" y1=\"13\" x2=\"506\" y2=\"13\"/>");
        sb.Append("<text class=\"flt\" x=\"512\" y=\"17\">依存・別グループ参照</text>");
        sb.Append("</g>");

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void RenderInheritance(
        StringBuilder sb,
        BoxNode parent,
        List<BoxNode> children,
        InheritanceLayout? layout,
        List<string> labelPills)
    {
        var side = layout?.Side?.ToLowerInvariant() ?? "bottom";
        var (px, py) = GetSidePoint(parent, side, layout?.Anchor);

        // 1. 親の下端（または上端）に白三角を置き、垂直バス線（bus_x）から左右の子の側面へ繋ぐ形（gen.js の節点パターン）
        if (layout?.BusX is double busX && side is "bottom" or "top")
        {
            var dir = side == "bottom" ? 1.0 : -1.0;
            var tipY = py + dir * 12;
            var turnY = tipY + dir * 10;
            DrawTriangle(sb, px, py, side);

            var childYs = new List<double>();
            foreach (var c in children)
            {
                var cSide = layout.ChildSides is not null && layout.ChildSides.TryGetValue(c.Obj.Id, out var cs)
                    ? cs
                    : (c.Cx < busX ? "right" : "left");
                double? cAnchor = layout.ChildAnchors is not null && layout.ChildAnchors.TryGetValue(c.Obj.Id, out var ca) ? ca : null;
                var (cx, cy) = GetSidePoint(c, cSide, cAnchor);
                childYs.Add(cy);
                sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(busX)} {SvgHelper.F(cy)} L{SvgHelper.F(cx)} {SvgHelper.F(cy)}\"/>");
            }
            var minY = Math.Min(turnY, childYs.Min());
            var maxY = Math.Max(turnY, childYs.Max());
            sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(px)} {SvgHelper.F(tipY)} L{SvgHelper.F(px)} {SvgHelper.F(turnY)} L{SvgHelper.F(busX)} {SvgHelper.F(turnY)}\"/>");
            sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(busX)} {SvgHelper.F(minY)} L{SvgHelper.F(busX)} {SvgHelper.F(maxY)}\"/>");
        }
        // 2. 親の左辺・右辺に白三角を置き、垂直バス線または直交線で子へ繋ぐ形（gen.js のシステムユースケースパターン）
        else if (side is "left" or "right")
        {
            var dir = side == "right" ? 1.0 : -1.0;
            var tipX = px + dir * 12;
            var busXLine = layout?.Bus ?? (tipX + dir * 16);
            DrawTriangle(sb, px, py, side);
            sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(tipX)} {SvgHelper.F(py)} L{SvgHelper.F(busXLine)} {SvgHelper.F(py)}\"/>");

            var childPts = new List<(double X, double Y, string Side)>();
            foreach (var c in children)
            {
                var cSide = layout?.ChildSides is not null && layout.ChildSides.TryGetValue(c.Obj.Id, out var cs)
                    ? cs
                    : (layout?.ChildSide ?? (side == "right" ? "left" : "right"));
                double? cAnchor = layout?.ChildAnchors is not null && layout.ChildAnchors.TryGetValue(c.Obj.Id, out var ca) ? ca : null;
                var (cx, cy) = GetSidePoint(c, cSide, cAnchor);
                childPts.Add((cx, cy, cSide));
            }

            // 子が top/bottom 接続を含む場合も美しく直交接続
            var vertYs = new List<double> { py };
            foreach (var (cx, cy, cSide) in childPts)
            {
                if (cSide is "top" or "bottom")
                {
                    var approachY = cSide == "top" ? cy - 22 : cy + 22;
                    vertYs.Add(approachY);
                    sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(busXLine)} {SvgHelper.F(approachY)} L{SvgHelper.F(cx)} {SvgHelper.F(approachY)} L{SvgHelper.F(cx)} {SvgHelper.F(cy)}\"/>");
                }
                else
                {
                    vertYs.Add(cy);
                    sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(busXLine)} {SvgHelper.F(cy)} L{SvgHelper.F(cx)} {SvgHelper.F(cy)}\"/>");
                }
            }
            sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(busXLine)} {SvgHelper.F(vertYs.Min())} L{SvgHelper.F(busXLine)} {SvgHelper.F(vertYs.Max())}\"/>");
        }
        // 3. 通常の親下端（または上端）→ 水平バス線 → 各子の上端（または下端）
        else if (side == "bottom" && (layout is not null || children.All(c => c.Y > parent.Bottom + 10)))
        {
            var busY = layout?.Bus ?? (py + Math.Min(28, Math.Max(18, (children.Min(c => c.Y) - py) * 0.48)));
            DrawHorizontalInheritanceBus(sb, px, py, py + 12, "bottom", busY, children, c => c.Y);
        }
        else if (side == "top")
        {
            var busY = layout?.Bus ?? (py - 28);
            DrawHorizontalInheritanceBus(sb, px, py, py - 12, "top", busY, children, c => c.Bottom);
        }
        else
        {
            // 親が下段・同段にある場合の自動フォールバック（親の三角は1回だけ描画）
            var pTopY = parent.Y;
            var busY = Math.Min(pTopY - 24, children.Min(c => c.Bottom) + 18);
            DrawHorizontalInheritanceBus(sb, parent.Cx, pTopY, pTopY - 12, "top", busY, children, c => c.Bottom <= busY ? c.Bottom : c.Y);
        }

        if (!string.IsNullOrWhiteSpace(layout?.Label) && layout.LabelPos is { Count: 2 })
        {
            labelPills.Add(SvgHelper.LabelPill(layout.LabelPos[0], layout.LabelPos[1], layout.Label!, "ft ft-loop"));
        }
    }

    private static void DrawHorizontalInheritanceBus(
        StringBuilder sb,
        double parentX,
        double parentY,
        double tipY,
        string triangleSide,
        double busY,
        List<BoxNode> children,
        Func<BoxNode, double> childYSelector)
    {
        DrawTriangle(sb, parentX, parentY, triangleSide);
        sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(parentX)} {SvgHelper.F(tipY)} L{SvgHelper.F(parentX)} {SvgHelper.F(busY)}\"/>");
        var minX = Math.Min(parentX, children.Min(c => c.Cx));
        var maxX = Math.Max(parentX, children.Max(c => c.Cx));
        sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(minX)} {SvgHelper.F(busY)} L{SvgHelper.F(maxX)} {SvgHelper.F(busY)}\"/>");
        foreach (var child in children)
        {
            sb.Append($"<path class=\"cd-inh\" d=\"M{SvgHelper.F(child.Cx)} {SvgHelper.F(busY)} L{SvgHelper.F(child.Cx)} {SvgHelper.F(childYSelector(child))}\"/>");
        }
    }

    private static void DrawTriangle(StringBuilder sb, double x, double y, string side)
    {
        var pts = side switch
        {
            "bottom" => $"{SvgHelper.F(x)},{SvgHelper.F(y)} {SvgHelper.F(x - 7)},{SvgHelper.F(y + 12)} {SvgHelper.F(x + 7)},{SvgHelper.F(y + 12)}",
            "top" => $"{SvgHelper.F(x)},{SvgHelper.F(y)} {SvgHelper.F(x - 7)},{SvgHelper.F(y - 12)} {SvgHelper.F(x + 7)},{SvgHelper.F(y - 12)}",
            "right" => $"{SvgHelper.F(x)},{SvgHelper.F(y)} {SvgHelper.F(x + 12)},{SvgHelper.F(y - 7)} {SvgHelper.F(x + 12)},{SvgHelper.F(y + 7)}",
            "left" => $"{SvgHelper.F(x)},{SvgHelper.F(y)} {SvgHelper.F(x - 12)},{SvgHelper.F(y - 7)} {SvgHelper.F(x - 12)},{SvgHelper.F(y + 7)}",
            _ => $"{SvgHelper.F(x)},{SvgHelper.F(y)} {SvgHelper.F(x - 7)},{SvgHelper.F(y + 12)} {SvgHelper.F(x + 7)},{SvgHelper.F(y + 12)}",
        };
        sb.Append($"<polygon class=\"cd-tri\" points=\"{pts}\"/>");
    }

    private static EdgeLayout? FindManualEdge(
        Dictionary<(string From, string To), List<EdgeLayout>>? manualEdgesByPair,
        RelEdge edge,
        HashSet<EdgeLayout> used)
    {
        if (manualEdgesByPair is null || !manualEdgesByPair.TryGetValue((edge.From.Obj.Id, edge.To.Obj.Id), out var candidates))
            return null;

        // 1. from + to + label 完全一致を優先
        foreach (var el in candidates)
        {
            if (used.Contains(el)) continue;
            if (!string.IsNullOrWhiteSpace(el.Label) && string.Equals(el.Label, edge.Rel.Label, StringComparison.Ordinal))
            {
                used.Add(el);
                return el;
            }
        }
        // 2. label 未指定の from + to 一致
        foreach (var el in candidates)
        {
            if (used.Contains(el)) continue;
            if (string.IsNullOrWhiteSpace(el.Label))
            {
                used.Add(el);
                return el;
            }
        }
        return null;
    }

    private static (List<(double X, double Y)> Pts, (double X, double Y) LabelPos) RouteManualEdge(RelEdge edge, EdgeLayout el)
    {
        var a = edge.From;
        var b = edge.To;

        var fromSide = el.FromSide?.ToLowerInvariant() ?? GuessBestSide(a, b);
        var toSide = el.ToSide?.ToLowerInvariant() ?? GuessBestSide(b, a);

        var start = GetSidePoint(a, fromSide, el.FromPos);
        var end = GetSidePoint(b, toSide, el.ToPos);

        var pts = new List<(double X, double Y)> { start };
        if (el.Points.Count > 0)
        {
            foreach (var p in el.Points)
            {
                if (p.Count >= 2) pts.Add((p[0], p[1]));
            }
            pts.Add(end);
        }
        else
        {
            pts.AddRange(BuildOrthogonalMidpoints(start, fromSide, end, toSide));
            pts.Add(end);
        }

        (double X, double Y) labelPos;
        if (el.LabelPos is { Count: 2 })
        {
            labelPos = (el.LabelPos[0], el.LabelPos[1]);
        }
        else
        {
            labelPos = ComputePolylineMidpoint(pts);
        }
        return (pts, labelPos);
    }

    private static (List<(double X, double Y)> Pts, (double X, double Y) LabelPos) RouteSmartManualNodeEdge(
        RelEdge edge,
        double pairOffset,
        int idxInPair,
        HashSet<string> inheritParentIds)
    {
        var a = edge.From;
        var b = edge.To;

        if (ReferenceEquals(a, b))
        {
            return BuildSelfLoop(a, idxInPair, baseOffset: 26, labelOffset: 20);
        }

        var fromSide = GuessBestSide(a, b);
        var toSide = GuessBestSide(b, a);

        var start = GetSidePointWithOffset(a, fromSide, pairOffset, fromSide == "bottom" && inheritParentIds.Contains(a.Obj.Id));
        var end = GetSidePointWithOffset(b, toSide, pairOffset, avoidCenter: false);

        var pts = new List<(double X, double Y)> { start };
        pts.AddRange(BuildOrthogonalMidpoints(start, fromSide, end, toSide));
        pts.Add(end);
        var mid = ComputePolylineMidpoint(pts);
        return (pts, (mid.X, mid.Y - 8));
    }

    private static string GuessBestSide(BoxNode from, BoxNode to)
    {
        var dx = to.Cx - from.Cx;
        var dy = to.Cy - from.Cy;
        // 水平の重なりが大きければ上下、垂直の重なりが大きければ左右を優先
        var overlapX = Math.Min(from.Right, to.Right) - Math.Max(from.X, to.X);
        var overlapY = Math.Min(from.Bottom, to.Bottom) - Math.Max(from.Y, to.Y);
        if (overlapY > 12) return dx >= 0 ? "right" : "left";
        if (overlapX > 12) return dy >= 0 ? "bottom" : "top";
        return Math.Abs(dx) >= Math.Abs(dy)
            ? (dx >= 0 ? "right" : "left")
            : (dy >= 0 ? "bottom" : "top");
    }

    private static (double X, double Y) GetSidePoint(BoxNode node, string side, double? pos)
    {
        if (side is "top" or "bottom")
        {
            var y = side == "top" ? node.Y : node.Bottom;
            double x;
            if (!pos.HasValue) x = node.Cx;
            else if (pos.Value <= 1.0) x = node.X + node.W * Math.Clamp(pos.Value, 0.05, 0.95);
            else x = Math.Clamp(pos.Value, node.X + 8, node.Right - 8);
            return (x, y);
        }
        else
        {
            var x = side == "left" ? node.X : node.Right;
            double y;
            if (!pos.HasValue) y = node.Cy;
            else if (pos.Value <= 1.0) y = node.Y + node.H * Math.Clamp(pos.Value, 0.05, 0.95);
            else y = Math.Clamp(pos.Value, node.Y + 8, node.Bottom - 8);
            return (x, y);
        }
    }

    private static (double X, double Y) GetSidePointWithOffset(BoxNode node, string side, double offset, bool avoidCenter)
    {
        if (avoidCenter && Math.Abs(offset) < 20) offset = 30;
        if (side is "top" or "bottom")
        {
            return (Math.Clamp(node.Cx + offset, node.X + 14, node.Right - 14), side == "top" ? node.Y : node.Bottom);
        }
        return (side == "left" ? node.X : node.Right, Math.Clamp(node.Cy + offset, node.Y + 12, node.Bottom - 12));
    }

    private static List<(double X, double Y)> BuildOrthogonalMidpoints(
        (double X, double Y) start,
        string fromSide,
        (double X, double Y) end,
        string toSide)
    {
        var fromHoriz = fromSide is "left" or "right";
        var toHoriz = toSide is "left" or "right";

        if (fromHoriz && toHoriz)
        {
            if (Math.Abs(start.Y - end.Y) < 2) return [];
            var midX = (start.X + end.X) / 2.0;
            return [(midX, start.Y), (midX, end.Y)];
        }
        if (!fromHoriz && !toHoriz)
        {
            if (Math.Abs(start.X - end.X) < 2) return [];
            var midY = (start.Y + end.Y) / 2.0;
            return [(start.X, midY), (end.X, midY)];
        }
        if (fromHoriz && !toHoriz)
        {
            return [(end.X, start.Y)];
        }
        return [(start.X, end.Y)];
    }

    private static (double X, double Y) ComputePolylineMidpoint(IReadOnlyList<(double X, double Y)> pts)
    {
        if (pts.Count == 0) return (0, 0);
        if (pts.Count == 1) return pts[0];

        double totalLen = 0;
        var segLens = new double[pts.Count - 1];
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var dx = pts[i + 1].X - pts[i].X;
            var dy = pts[i + 1].Y - pts[i].Y;
            segLens[i] = Math.Sqrt(dx * dx + dy * dy);
            totalLen += segLens[i];
        }
        var half = totalLen / 2.0;
        double acc = 0;
        for (var i = 0; i < segLens.Length; i++)
        {
            if (acc + segLens[i] >= half && segLens[i] > 0.001)
            {
                var t = (half - acc) / segLens[i];
                return (
                    pts[i].X + (pts[i + 1].X - pts[i].X) * t,
                    pts[i].Y + (pts[i + 1].Y - pts[i].Y) * t);
            }
            acc += segLens[i];
        }
        return pts[pts.Count / 2];
    }

    private static BoxNode BuildNode(BusinessObject obj, string groupName, bool isExternal, int orderIndex)
    {
        var stereo = isExternal
            ? $"«{groupName}»"
            : (!string.IsNullOrWhiteSpace(obj.Stereotype) ? $"«{obj.Stereotype}»" : null);

        var headerLines = SvgHelper.WrapText(obj.Name, 14);
        var attrLines = new List<string>();
        var stateLines = new List<string>();

        if (!isExternal)
        {
            foreach (var a in obj.Attributes)
            {
                var line = string.IsNullOrWhiteSpace(a.Type) ? $"・{a.Name}" : $"・{a.Name} : {a.Type}";
                attrLines.AddRange(SvgHelper.WrapText(line, 26));
            }
            foreach (var ax in obj.StateAxes)
            {
                var st = string.Join(" / ", ax.States.Select(s => s.Name));
                stateLines.AddRange(SvgHelper.WrapText($"[{ax.Name}] {st}", 26));
            }
        }

        double maxTextW = headerLines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
        if (stereo is not null)
        {
            maxTextW = Math.Max(maxTextW, SvgHelper.EstimateTextWidth(stereo, 10.5));
        }
        foreach (var l in attrLines)
        {
            maxTextW = Math.Max(maxTextW, SvgHelper.EstimateTextWidth(l, 11));
        }
        foreach (var l in stateLines)
        {
            maxTextW = Math.Max(maxTextW, SvgHelper.EstimateTextWidth(l, 10.5));
        }

        var w = Math.Clamp(maxTextW + 24, isExternal ? 132 : 156, 340);
        var headerH = (stereo is not null ? 16 : 0) + headerLines.Count * 17 + 16;
        var attrH = attrLines.Count > 0 ? attrLines.Count * 16 + 12 : 0;
        var stateH = stateLines.Count > 0 ? stateLines.Count * 15 + 12 : 0;
        var h = headerH + attrH + stateH;
        if (!isExternal && attrH == 0 && stateH == 0)
        {
            h = Math.Max(h, 44);
        }

        return new BoxNode
        {
            Obj = obj,
            GroupName = groupName,
            IsExternal = isExternal,
            OrderIndex = orderIndex,
            StereotypeText = stereo,
            HeaderLines = headerLines,
            AttrLines = attrLines,
            StateLines = stateLines,
            W = w,
            H = h,
            HeaderH = headerH,
            AttrH = attrH,
        };
    }

    private static List<List<BoxNode>> ComputeBandRows(BandLayout band)
    {
        var byId = band.Nodes.ToDictionary(n => n.Obj.Id, StringComparer.Ordinal);
        foreach (var n in band.Nodes) n.Rank = 0;

        var parentEdges = new List<(string ParentId, string ChildId)>();
        foreach (var n in band.Nodes)
        {
            if (!string.IsNullOrWhiteSpace(n.Obj.Extends) && byId.ContainsKey(n.Obj.Extends!))
            {
                parentEdges.Add((n.Obj.Extends!, n.Obj.Id));
            }
            foreach (var rel in n.Obj.Relations)
            {
                if (rel.To != n.Obj.Id && byId.ContainsKey(rel.To) && (rel.Kind is "composition" or "aggregation"))
                {
                    parentEdges.Add((n.Obj.Id, rel.To));
                }
            }
        }

        // Remove cyclic parentEdges via DFS so cyclic composition/aggregation never inflates ranks
        var adjParent = parentEdges.GroupBy(e => e.ParentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ChildId).ToList(), StringComparer.Ordinal);
        var dfsVisited = new HashSet<string>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var dagEdges = new List<(string ParentId, string ChildId)>();

        void PruneCycles(string u)
        {
            dfsVisited.Add(u);
            onStack.Add(u);
            if (adjParent.TryGetValue(u, out var children))
            {
                foreach (var v in children)
                {
                    if (onStack.Contains(v)) continue;
                    dagEdges.Add((u, v));
                    if (!dfsVisited.Contains(v)) PruneCycles(v);
                }
            }
            onStack.Remove(u);
        }
        foreach (var n in band.Nodes)
        {
            if (!dfsVisited.Contains(n.Obj.Id)) PruneCycles(n.Obj.Id);
        }

        var dagAdj = new Dictionary<string, List<string>>(band.Nodes.Count, StringComparer.Ordinal);
        var inDeg = new Dictionary<string, int>(band.Nodes.Count, StringComparer.Ordinal);
        foreach (var n in band.Nodes) inDeg[n.Obj.Id] = 0;
        foreach (var (pId, cId) in dagEdges)
        {
            if (!dagAdj.TryGetValue(pId, out var list)) dagAdj[pId] = list = [];
            list.Add(cId);
            inDeg[cId]++;
        }
        var topoQ = new Queue<string>();
        foreach (var n in band.Nodes)
        {
            if (inDeg[n.Obj.Id] == 0) topoQ.Enqueue(n.Obj.Id);
        }
        while (topoQ.Count > 0)
        {
            var pId = topoQ.Dequeue();
            var pRank = byId[pId].Rank;
            if (!dagAdj.TryGetValue(pId, out var children)) continue;
            foreach (var cId in children)
            {
                var c = byId[cId];
                if (c.Rank < pRank + 1) c.Rank = pRank + 1;
                if (--inDeg[cId] == 0) topoQ.Enqueue(cId);
            }
        }

        var parentsByChild = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var e in parentEdges)
        {
            if (!parentsByChild.TryGetValue(e.ChildId, out var list)) parentsByChild[e.ChildId] = list = [];
            list.Add(e.ParentId);
        }

        var maxRank = band.Nodes.Count > 0 ? band.Nodes.Max(n => n.Rank) : 0;
        var rows = new List<List<BoxNode>>();
        var posInPrev = new Dictionary<string, double>(StringComparer.Ordinal);

        for (var r = 0; r <= maxRank; r++)
        {
            var rankNodes = band.Nodes.Where(n => n.Rank == r).ToList();
            if (rankNodes.Count == 0) continue;

            if (r == 0)
            {
                rankNodes.Sort((a, b) => a.OrderIndex.CompareTo(b.OrderIndex));
            }
            else
            {
                rankNodes = rankNodes
                    .OrderBy(n =>
                    {
                        if (!string.IsNullOrWhiteSpace(n.Obj.Extends) && posInPrev.TryGetValue(n.Obj.Extends!, out var px))
                            return px;
                        if (parentsByChild.TryGetValue(n.Obj.Id, out var pList))
                        {
                            double sum = 0;
                            var cnt = 0;
                            foreach (var pid in pList)
                            {
                                if (posInPrev.TryGetValue(pid, out var ppos))
                                {
                                    sum += ppos;
                                    cnt++;
                                }
                            }
                            if (cnt > 0) return sum / cnt;
                        }
                        return 999.0 + n.OrderIndex;
                    })
                    .ThenBy(n => n.OrderIndex)
                    .ToList();
            }

            const int maxCols = 6;
            for (var start = 0; start < rankNodes.Count; start += maxCols)
            {
                var count = Math.Min(maxCols, rankNodes.Count - start);
                var chunk = rankNodes.GetRange(start, count);
                rows.Add(chunk);
                for (var idx = 0; idx < chunk.Count; idx++)
                {
                    posInPrev[chunk[idx].Obj.Id] = idx;
                }
            }
        }

        return rows;
    }

    private static (List<(double X, double Y)> Pts, (double X, double Y) LabelPos) BuildSelfLoop(
        BoxNode a, int idxInPair, double baseOffset, double labelOffset)
    {
        var x0 = a.Right;
        var y0 = a.Y + Math.Min(18, a.H * 0.3);
        var y1 = a.Y + Math.Max(a.H - 16, a.H * 0.72);
        var loopX = a.Right + baseOffset + idxInPair * 24.0;
        var pts = new List<(double, double)> { (x0, y0), (loopX, y0), (loopX, y1), (x0, y1) };
        return (pts, (loopX + labelOffset, (y0 + y1) / 2.0));
    }

    private static (List<(double X, double Y)> Pts, (double X, double Y) LabelPos) RouteRelation(
        RelEdge edge,
        double pairOffset,
        int idxInPair,
        double bandLeft,
        double bandRight,
        List<BandLayout> bands,
        Dictionary<string, int> bandIndexOf,
        HashSet<string> inheritParentIds,
        IEnumerable<BoxNode> allNodes,
        Dictionary<int, int> interBandIdx,
        ref int leftLaneIdx,
        ref int rightLaneIdx)
    {
        var a = edge.From;
        var b = edge.To;

        if (ReferenceEquals(a, b))
        {
            return BuildSelfLoop(a, idxInPair, baseOffset: 28, labelOffset: 18);
        }

        var sameRow = Math.Abs(a.Cy - b.Cy) < 28;
        var aAboveB = a.Bottom < b.Y - 8;
        var bAboveA = b.Bottom < a.Y - 8;

        if (sameRow && !HasNodeBetweenHorizontal(a, b, allNodes))
        {
            var leftToRight = a.Cx < b.Cx;
            var sx = leftToRight ? a.Right : a.X;
            var ex = leftToRight ? b.X : b.Right;
            var y = Math.Clamp(a.Cy + pairOffset, Math.Max(a.Y + 10, b.Y + 10), Math.Min(a.Bottom - 10, b.Bottom - 10));
            return ([(sx, y), (ex, y)], ((sx + ex) / 2.0, y - 10));
        }

        if (edge.IsCrossBand
            && bandIndexOf.TryGetValue(a.Obj.Id, out var aBi)
            && bandIndexOf.TryGetValue(b.Obj.Id, out var bBi)
            && bBi == aBi + 1
            && !HasNodeBelowInBand(a, bands[aBi])
            && !HasNodeAboveInBand(b, bands[bBi]))
        {
            var idx = interBandIdx.GetValueOrDefault(aBi);
            interBandIdx[aBi] = idx + 1;
            var sxShift = (idx - 2) * 14.0 + pairOffset;
            if (inheritParentIds.Contains(a.Obj.Id) && Math.Abs(sxShift) < 20) sxShift = 30;
            var sx = Math.Clamp(a.Cx + sxShift, a.X + 16, a.Right - 16);
            var ex = Math.Clamp(b.Cx + pairOffset, b.X + 16, b.Right - 16);
            var sy = a.Bottom;
            var ey = b.Y;
            var gapTop = bands[aBi].Y + bands[aBi].H;
            var gapBot = bands[bBi].Y;
            var busY = gapTop + 12 + (idx % 4) * 10;
            if (busY > gapBot - 10) busY = (gapTop + gapBot) / 2.0;
            var pts = new List<(double, double)> { (sx, sy), (sx, busY), (ex, busY), (ex, ey) };
            return (pts, ((sx + ex) / 2.0, busY - 8));
        }

        if (!edge.IsCrossBand && (aAboveB || bAboveA) && !HasNodeBetweenVertical(a, b, allNodes))
        {
            var startShift = pairOffset;
            if (aAboveB && inheritParentIds.Contains(a.Obj.Id) && Math.Abs(startShift) < 22)
            {
                startShift = b.Cx >= a.Cx ? 34 : -34;
            }
            var sx = Math.Clamp(a.Cx + startShift, a.X + 16, a.Right - 16);
            var ex = Math.Clamp(b.Cx + pairOffset, b.X + 16, b.Right - 16);
            var sy = aAboveB ? a.Bottom : a.Y;
            var ey = aAboveB ? b.Y : b.Bottom;
            var midY = (sy + ey) / 2.0 + (pairOffset * 0.25);
            var pts = Math.Abs(sx - ex) < 2
                ? new List<(double, double)> { (sx, sy), (ex, ey) }
                : new List<(double, double)> { (sx, sy), (sx, midY), (ex, midY), (ex, ey) };
            var lblX = Math.Abs(sx - ex) < 2 ? sx + (pairOffset >= 0 ? 22 : -22) : (sx + ex) / 2.0;
            return (pts, (lblX, midY - 8));
        }

        var useLeft = (a.Cx + b.Cx) / 2.0 < (bandLeft + bandRight) / 2.0;
        double laneX;
        if (useLeft)
        {
            laneX = bandLeft - 22 - (leftLaneIdx % 6) * 14;
            leftLaneIdx++;
        }
        else
        {
            laneX = bandRight + 22 + (rightLaneIdx % 6) * 14;
            rightLaneIdx++;
        }

        var startX = useLeft ? a.X : a.Right;
        var endX = useLeft ? b.X : b.Right;
        var startY = Math.Clamp(a.Cy + pairOffset * 0.6, a.Y + 12, a.Bottom - 12);
        var endY = Math.Clamp(b.Cy + pairOffset * 0.6, b.Y + 12, b.Bottom - 12);
        var routePts = new List<(double, double)> { (startX, startY), (laneX, startY), (laneX, endY), (endX, endY) };
        var labelY = (startY + endY) / 2.0 + pairOffset * 0.35;
        return (routePts, (laneX, labelY));
    }

    private static bool HasNodeBelowInBand(BoxNode node, BandLayout band) =>
        band.Nodes.Any(n => !ReferenceEquals(n, node) && n.Y > node.Bottom + 4);

    private static bool HasNodeAboveInBand(BoxNode node, BandLayout band) =>
        band.Nodes.Any(n => !ReferenceEquals(n, node) && n.Bottom < node.Y - 4);

    private static (double X, double Y) ResolveLabelCollision(
        double x,
        double y,
        string text,
        double minX,
        double maxX,
        List<(double X1, double Y1, double X2, double Y2)> placed)
    {
        var (w, _) = SvgHelper.LabelPillSize(text);
        var clampMin = minX + w / 2.0;
        var clampMax = maxX - w / 2.0;
        var cx = clampMin <= clampMax ? Math.Clamp(x, clampMin, clampMax) : (minX + maxX) / 2.0;
        var cy = y;

        for (var step = 0; step < 12; step++)
        {
            var tryY = step == 0 ? cy : cy + (step % 2 == 1 ? 1 : -1) * ((step + 1) / 2) * 20.0;
            var rect = SvgHelper.LabelRect(cx, tryY, text);

            var overlaps = false;
            foreach (var p in placed)
            {
                if (SvgHelper.RectOverlaps(rect, p, margin: 2)) { overlaps = true; break; }
            }
            if (!overlaps)
            {
                placed.Add(rect);
                return (cx, tryY);
            }
        }

        placed.Add(SvgHelper.LabelRect(cx, cy, text));
        return (cx, cy);
    }

    private static bool HasNodeBetweenHorizontal(BoxNode a, BoxNode b, IEnumerable<BoxNode> allNodes)
    {
        var minX = Math.Min(a.Right, b.Right);
        var maxX = Math.Max(a.X, b.X);
        var minY = Math.Min(a.Y, b.Y);
        var maxY = Math.Max(a.Bottom, b.Bottom);
        foreach (var n in allNodes)
        {
            if (ReferenceEquals(n, a) || ReferenceEquals(n, b)) continue;
            if (n.Right > minX + 2 && n.X < maxX - 2 && n.Bottom > minY + 4 && n.Y < maxY - 4)
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasNodeBetweenVertical(BoxNode a, BoxNode b, IEnumerable<BoxNode> allNodes)
    {
        var topY = Math.Min(a.Bottom, b.Bottom);
        var botY = Math.Max(a.Y, b.Y);
        var minX = Math.Min(a.Cx, b.Cx) - 24;
        var maxX = Math.Max(a.Cx, b.Cx) + 24;
        foreach (var n in allNodes)
        {
            if (ReferenceEquals(n, a) || ReferenceEquals(n, b)) continue;
            if (n.Bottom > topY + 6 && n.Y < botY - 6 && n.Right > minX && n.X < maxX)
            {
                return true;
            }
        }
        return false;
    }

    private static void RenderClassBox(StringBuilder sb, BoxNode node, bool includeLayoutHandles, bool linkToPage = false)
    {
        var boxCls = node.IsExternal ? "cd-box cd-box-ext" : "cd-box";
        var handleAttrs = includeLayoutHandles
            ? $" data-node-id=\"{SvgHelper.Esc(node.Obj.Id)}\" data-x=\"{SvgHelper.F(node.X)}\" data-y=\"{SvgHelper.F(node.Y)}\""
            : "";
        // 注目するビジネスオブジェクトの図では、つながる相手の箱からその相手のページを開ける
        var linkAttrs = linkToPage
            ? $" data-nav=\"#/business/objects/{SvgHelper.Esc(node.Obj.Id)}\" role=\"link\" tabindex=\"0\" aria-label=\"{SvgHelper.Esc(node.Obj.Name)} を開く\""
            : "";
        if (linkToPage) boxCls += " cd-link";
        sb.Append($"<g class=\"{boxCls}\"{handleAttrs}{linkAttrs}>");
        sb.Append($"<rect class=\"cd-rect\" x=\"{SvgHelper.F(node.X)}\" y=\"{SvgHelper.F(node.Y)}\" width=\"{SvgHelper.F(node.W)}\" height=\"{SvgHelper.F(node.H)}\" rx=\"4\"/>");

        var curY = node.Y + 14;
        if (node.StereotypeText is not null)
        {
            sb.Append($"<text class=\"cd-stereo\" x=\"{SvgHelper.F(node.Cx)}\" y=\"{SvgHelper.F(curY)}\" text-anchor=\"middle\">{SvgHelper.Esc(node.StereotypeText)}</text>");
            curY += 16;
        }
        var isAbstract = string.Equals(node.Obj.Stereotype, "abstract", StringComparison.OrdinalIgnoreCase);
        var nameCls = isAbstract ? "cd-name cd-name-abs" : "cd-name";
        SvgHelper.AppendCenteredTextLines(sb, node.Cx, curY + 3, 17, node.HeaderLines, nameCls);

        var sepY = node.Y + node.HeaderH;
        if (node.AttrLines.Count > 0)
        {
            sb.Append($"<line class=\"cd-sep\" x1=\"{SvgHelper.F(node.X)}\" y1=\"{SvgHelper.F(sepY)}\" x2=\"{SvgHelper.F(node.Right)}\" y2=\"{SvgHelper.F(sepY)}\"/>");
            var ay = sepY + 15;
            foreach (var a in node.AttrLines)
            {
                sb.Append($"<text class=\"cd-attr\" x=\"{SvgHelper.F(node.X + 10)}\" y=\"{SvgHelper.F(ay)}\">{SvgHelper.Esc(a)}</text>");
                ay += 16;
            }
            sepY += node.AttrH;
        }

        if (node.StateLines.Count > 0)
        {
            sb.Append($"<line class=\"cd-sep\" x1=\"{SvgHelper.F(node.X)}\" y1=\"{SvgHelper.F(sepY)}\" x2=\"{SvgHelper.F(node.Right)}\" y2=\"{SvgHelper.F(sepY)}\"/>");
            var sy = sepY + 14;
            foreach (var st in node.StateLines)
            {
                sb.Append($"<text class=\"cd-state\" x=\"{SvgHelper.F(node.X + 10)}\" y=\"{SvgHelper.F(sy)}\">{SvgHelper.Esc(st)}</text>");
                sy += 15;
            }
        }

        sb.Append("</g>");
    }

    private static string BuildRelationLabel(ObjectRelation rel)
    {
        var lbl = rel.Label?.Trim() ?? "";
        var mul = rel.Multiplicity?.Trim() ?? "";
        if (lbl.Length == 0 && mul.Length == 0) return "";
        if (lbl.Length == 0) return mul;
        if (mul.Length == 0) return lbl;
        return $"{lbl} ({mul})";
    }
}
