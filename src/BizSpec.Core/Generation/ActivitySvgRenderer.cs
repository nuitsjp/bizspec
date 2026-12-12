using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

public sealed class ActivitySvgRenderer
{
    private sealed class LayoutNode
    {
        public required ServiceNode Node { get; init; }
        public string Label { get; init; } = "";
        public List<string> Lines { get; init; } = [];
        public int Col { get; set; }
        public int Row { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    internal sealed record RoutedEdge(
        ServiceTransition Transition,
        bool IsLoop,
        List<(double X, double Y)> Points,
        double LabelX,
        double LabelY,
        int TrackIndex);

    internal sealed class PreparedLayout
    {
        public required SystemUseCase Suc { get; init; }
        public string? EmptySvg { get; init; }
        public double TotalW { get; init; }
        public double TotalH { get; init; }
        public string StaticNodes { get; init; } = "";
        public IReadOnlySet<string> CoveredTransitions { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        public IReadOnlyList<RoutedEdge> ForwardEdges { get; init; } = [];
        public IReadOnlyList<RoutedEdge> BackwardEdges { get; init; } = [];
    }

    public string Render(BizSpecModel model, SystemUseCase suc, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null)
    {
        var prepared = Prepare(model, suc);
        return RenderPrepared(prepared, highlightTransitions, markerSuffix, useSharedMarkers: false);
    }

    internal PreparedLayout Prepare(
        BizSpecModel model,
        SystemUseCase suc,
        IReadOnlySet<string>? coveredTransitions = null,
        ModelAnalysisContext? context = null)
    {
        if (suc.Nodes.Count == 0)
        {
            return new PreparedLayout
            {
                Suc = suc,
                EmptySvg = $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc("サービスユースケース「" + suc.Name + "」のアクティビティ図")}\"><text class=\"fs\" x=\"180\" y=\"64\" text-anchor=\"middle\">処理節点が定義されていません</text></svg>",
            };
        }

        BusinessTask? task = null;
        if (context is not null) context.TasksById.TryGetValue(suc.Refines, out task);
        else task = model.Tasks.FirstOrDefault(t => string.Equals(t.Id, suc.Refines, StringComparison.Ordinal));

        var outcomesById = new Dictionary<string, string>(StringComparer.Ordinal);
        if (task is not null)
        {
            foreach (var oc in task.Outcomes) outcomesById.TryAdd(oc.Id, oc.Name);
        }

        var nodes = new Dictionary<string, LayoutNode>(suc.Nodes.Count, StringComparer.Ordinal);
        foreach (var n in suc.Nodes)
        {
            if (nodes.ContainsKey(n.Id)) continue;
            if (n.Kind == "action")
            {
                var label = n.Name ?? n.Id;
                var lines = SvgHelper.WrapText(label, 13);
                var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
                nodes[n.Id] = new LayoutNode
                {
                    Node = n,
                    Label = label,
                    Lines = lines,
                    W = Math.Clamp(maxW + 30, 160, 340),
                    H = Math.Max(44, lines.Count * 16 + 24),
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

        if (nodes.Count == 0)
        {
            return new PreparedLayout
            {
                Suc = suc,
                EmptySvg = $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc("サービスユースケース「" + suc.Name + "」のアクティビティ図")}\"></svg>",
            };
        }

        var validTransitions = new List<ServiceTransition>(suc.Transitions.Count);
        foreach (var t in suc.Transitions)
        {
            if (nodes.ContainsKey(t.From) && nodes.ContainsKey(t.To)) validTransitions.Add(t);
        }

        // 1-2. Cycle removal DFS + longest-path DAG columns
        var dag = DirectedFlowLayout.ComputeColumns(
            nodes.Keys,
            id => nodes[id].Node.Kind == "start",
            id => nodes[id].Node.Kind == "end",
            validTransitions,
            t => t.From,
            t => t.To,
            t => t.Id);
        foreach (var (id, col) in dag.Columns) nodes[id].Col = col;

        // 3. Assign rows deterministically along forward edges
        var assignedRow = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        foreach (var u in dag.TopologicalOrder)
        {
            if (!assignedRow.TryGetValue(u, out var curRow))
            {
                curRow = 0;
                assignedRow[u] = 0;
            }
            if (!dag.DagAdjacency.TryGetValue(u, out var outs)) continue;

            if (nodes[u].Node.Kind == "decision")
            {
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

        var nodesByCol = new Dictionary<int, List<LayoutNode>>();
        var maxCol = 0;
        var maxRow = 0;
        var maxNodeH = 0.0;
        foreach (var (id, row) in assignedRow) nodes[id].Row = row;
        foreach (var ln in nodes.Values)
        {
            if (ln.Col > maxCol) maxCol = ln.Col;
            if (ln.H > maxNodeH) maxNodeH = ln.H;
            if (!nodesByCol.TryGetValue(ln.Col, out var list)) nodesByCol[ln.Col] = list = [];
            list.Add(ln);
        }

        // Resolve (col, row) collisions globally per column
        foreach (var list in nodesByCol.Values)
        {
            list.Sort((a, b) =>
            {
                var c = a.Row.CompareTo(b.Row);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a.Node.Id, b.Node.Id);
            });
            var occupied = new HashSet<int>();
            foreach (var ln in list)
            {
                var r = ln.Row;
                while (!occupied.Add(r)) r++;
                ln.Row = r;
                if (r > maxRow) maxRow = r;
            }
        }

        var backwardEdges = new List<ServiceTransition>();
        var forwardEdges = new List<ServiceTransition>();
        foreach (var tr in validTransitions)
        {
            if (nodes[tr.To].Col <= nodes[tr.From].Col) backwardEdges.Add(tr);
            else forwardEdges.Add(tr);
        }

        // Coordinates
        var colWidths = new double[maxCol + 1];
        for (var c = 0; c <= maxCol; c++)
        {
            if (nodesByCol.TryGetValue(c, out var inCol) && inCol.Count > 0)
            {
                double maxW = 0;
                foreach (var n in inCol)
                {
                    var w = Math.Max(n.W, n.Node.Kind == "end" ? SvgHelper.EstimateTextWidth(n.Label, 11.5) + 12 : 0);
                    if (w > maxW) maxW = w;
                }
                colWidths[c] = maxW;
            }
            else
            {
                colWidths[c] = 40;
            }
        }

        const double leftPad = 42;
        const double minColGap = 76;
        const double frameTop = 8;
        const double topPad = 24;
        var rowStep = Math.Max(112.0, maxNodeH + 54.0);
        const double loopTrackSpacing = 32;
        var topTracksHeight = backwardEdges.Count > 0 ? backwardEdges.Count * loopTrackSpacing + 22 : 0;

        var colGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++) colGaps[c] = minColGap;
        foreach (var tr in forwardEdges)
        {
            if (string.IsNullOrWhiteSpace(tr.Guard)) continue;
            var f = nodes[tr.From];
            var t = nodes[tr.To];
            if (t.Col == f.Col + 1)
            {
                var labelW = SvgHelper.EstimateTextWidth($"[{tr.Guard}]", 11.5) + 34;
                if (labelW > colGaps[f.Col]) colGaps[f.Col] = labelW;
            }
        }

        var (colCenterX, curX) = DirectedFlowLayout.ComputeColumnCenters(leftPad, colWidths, colGaps);
        var totalW = Math.Max(curX + 48, 360);
        var totalH = frameTop + topTracksHeight + topPad + (maxRow + 1) * rowStep + 26;

        foreach (var ln in nodes.Values)
        {
            ln.Cx = colCenterX[ln.Col];
            ln.Cy = frameTop + topTracksHeight + topPad + ln.Row * rowStep + maxNodeH / 2.0 + 12;
        }

        // Covered transitions
        IReadOnlySet<string> coveredTids;
        if (coveredTransitions is not null)
        {
            coveredTids = coveredTransitions;
        }
        else
        {
            var graph = context?.GetServiceGraph(suc) ?? ServiceFlowGraph.Build(suc);
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sc in suc.Scenarios)
            {
                foreach (var tid in ScenarioFlowAnalyzer.AnalyzeService(graph, sc).ExecutedTransitions)
                    set.Add(tid);
            }
            coveredTids = set;
        }

        // Pre-route forward edges
        var forwardPairGroups = new Dictionary<(string From, string To), List<ServiceTransition>>();
        foreach (var t in forwardEdges)
        {
            var key = (t.From, t.To);
            if (!forwardPairGroups.TryGetValue(key, out var list)) forwardPairGroups[key] = list = [];
            list.Add(t);
        }
        var rowBypassCount = new Dictionary<int, int>();
        var routedForward = new List<RoutedEdge>(forwardEdges.Count);
        for (var idx = 0; idx < forwardEdges.Count; idx++)
        {
            var tr = forwardEdges[idx];
            var f = nodes[tr.From];
            var t = nodes[tr.To];
            var pairGroup = forwardPairGroups[(tr.From, tr.To)];
            var pairIdx = pairGroup.IndexOf(tr);
            var pairCount = pairGroup.Count;
            var yMultiOffset = pairCount > 1 ? (pairIdx - (pairCount - 1) / 2.0) * 18.0 : 0.0;

            List<(double X, double Y)> pts;
            double lx, ly;

            if (Math.Abs(f.Cy - t.Cy) < 1.0)
            {
                var x1 = f.Cx + f.W / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                double maxObstacleH = 0;
                var hasObstacle = false;
                foreach (var n in nodes.Values)
                {
                    if (n.Col > f.Col && n.Col < t.Col && n.Row == f.Row)
                    {
                        hasObstacle = true;
                        if (n.H > maxObstacleH) maxObstacleH = n.H;
                    }
                }
                if (hasObstacle)
                {
                    var bIdx = rowBypassCount.GetValueOrDefault(f.Row);
                    rowBypassCount[f.Row] = bIdx + 1;
                    var maxH = Math.Max(Math.Max(f.H, t.H), maxObstacleH);
                    var bypassY = f.Cy + maxH / 2.0 + 24.0 + bIdx * 20.0 + Math.Abs(yMultiOffset);
                    var c1x = x1 + 14;
                    var c2x = x2 - 14;
                    pts = [(x1, f.Cy), (c1x, f.Cy), (c1x, bypassY), (c2x, bypassY), (c2x, t.Cy), (x2, t.Cy)];
                    lx = (c1x + c2x) / 2.0;
                    ly = bypassY - 11;
                }
                else
                {
                    var y = f.Cy + yMultiOffset;
                    pts = [(x1, y), (x2, y)];
                    lx = (x1 + x2) / 2.0;
                    ly = pairCount > 1 && pairIdx > 0 ? y + 14 : y - 14;
                }
            }
            else if (f.Node.Kind == "decision")
            {
                var exitY = t.Cy > f.Cy ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                var y2 = t.Cy + yMultiOffset;
                pts = [(f.Cx, exitY), (f.Cx, y2), (x2, y2)];
                lx = f.Cx + Math.Min(72, (x2 - f.Cx) / 2.0);
                ly = y2 - 14;
            }
            else if (t.Node.Kind == "merge")
            {
                var x1 = f.Cx + f.W / 2.0;
                var enterY = f.Cy < t.Cy ? t.Cy - t.H / 2.0 - 2 : t.Cy + t.H / 2.0 + 2;
                var y1 = f.Cy + yMultiOffset;
                pts = [(x1, y1), (t.Cx, y1), (t.Cx, enterY)];
                lx = (x1 + t.Cx) / 2.0;
                ly = y1 - 14;
            }
            else
            {
                var x1 = f.Cx + f.W / 2.0;
                var x2 = t.Cx - t.W / 2.0 - 2;
                var midX = (x1 + x2) / 2.0 + pairIdx * 12;
                var y1 = f.Cy + yMultiOffset;
                var y2 = t.Cy + yMultiOffset;
                pts = [(x1, y1), (midX, y1), (midX, y2), (x2, y2)];
                lx = midX;
                ly = (y1 + y2) / 2.0;
            }

            routedForward.Add(new RoutedEdge(tr, IsLoop: false, pts, lx, ly, idx));
        }

        // Pre-route backward edges in O(B)
        var backFromTotal = new Dictionary<string, int>(StringComparer.Ordinal);
        var backToTotal = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var b in backwardEdges)
        {
            backFromTotal[b.From] = backFromTotal.GetValueOrDefault(b.From) + 1;
            backToTotal[b.To] = backToTotal.GetValueOrDefault(b.To) + 1;
        }
        var backFromSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var backToSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var backSelfSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var routedBackward = new List<RoutedEdge>(backwardEdges.Count);
        for (var i = 0; i < backwardEdges.Count; i++)
        {
            var tr = backwardEdges[i];
            var f = nodes[tr.From];
            var t = nodes[tr.To];
            var trackY = frameTop + 18 + i * loopTrackSpacing;

            var sameFromCount = backFromTotal[tr.From];
            var sameFromIdx = backFromSeen.GetValueOrDefault(tr.From);
            backFromSeen[tr.From] = sameFromIdx + 1;
            var exitOffset = sameFromCount > 1 ? (sameFromIdx - (sameFromCount - 1) / 2.0) * 18.0 : 0.0;

            var sameTargetCount = backToTotal[tr.To];
            var sameTargetIdx = backToSeen.GetValueOrDefault(tr.To);
            backToSeen[tr.To] = sameTargetIdx + 1;
            var entryOffset = sameTargetCount > 1 ? (sameTargetIdx - (sameTargetCount - 1) / 2.0) * 22.0 : 0.0;

            var startX = f.Cx + exitOffset;
            var startY = f.Cy - f.H / 2.0;
            var endX = t.Cx + entryOffset;
            var endY = t.Cy - t.H / 2.0 - 2;

            List<(double X, double Y)> pts;
            if (string.Equals(tr.From, tr.To, StringComparison.Ordinal))
            {
                var selfIdx = backSelfSeen.GetValueOrDefault(tr.From);
                backSelfSeen[tr.From] = selfIdx + 1;
                var spread = Math.Min(f.W / 3.0, 22 + selfIdx * 10);
                var loopLeft = f.Cx - spread;
                var loopRight = f.Cx + spread;
                var selfStartY = f.Node.Kind is "decision" or "merge" ? f.Cy : startY;
                pts = [(loopRight, selfStartY), (loopRight, trackY), (loopLeft, trackY), (loopLeft, endY)];
                startX = loopRight;
                endX = loopLeft;
            }
            else
            {
                pts = [(startX, startY), (startX, trackY), (endX, trackY), (endX, endY)];
            }

            routedBackward.Add(new RoutedEdge(tr, IsLoop: true, pts, (startX + endX) / 2.0, trackY - 11, i));
        }

        // Place guard labels after all routes are known so labels from different
        // decision nodes can be separated deterministically. The initial route
        // position remains the first candidate; later candidates move only when
        // a node or an already placed label would be covered.
        var nodeObstacles = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (var node in nodes.Values)
        {
            nodeObstacles.Add((
                node.Cx - node.W / 2.0,
                node.Cy - node.H / 2.0,
                node.Cx + node.W / 2.0,
                node.Cy + node.H / 2.0));
            if (node.Node.Kind == "end" && !string.IsNullOrWhiteSpace(node.Label))
            {
                nodeObstacles.Add(SvgHelper.LabelRect(node.Cx, node.Cy + 26, node.Label));
            }
        }

        static bool Inside(
            (double X1, double Y1, double X2, double Y2) rect,
            double width,
            double height) =>
            rect.X1 >= 4 && rect.Y1 >= 4 && rect.X2 <= width - 4 && rect.Y2 <= height - 4;

        var placedLabelRects = new List<(double X1, double Y1, double X2, double Y2)>();
        var labelPositions = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        var labelEdges = routedForward
            .Concat(routedBackward)
            .Where(edge => !string.IsNullOrWhiteSpace(edge.Transition.Guard))
            .OrderBy(edge => edge.Transition.Id, StringComparer.Ordinal)
            .ThenBy(edge => edge.TrackIndex)
            .ToList();

        foreach (var edge in labelEdges)
        {
            var label = $"[{edge.Transition.Guard}]";
            var candidates = new List<(double X, double Y)>
            {
                (edge.LabelX, edge.LabelY),
                (edge.LabelX, edge.LabelY - 24),
                (edge.LabelX, edge.LabelY + 24),
                (edge.LabelX, edge.LabelY - 48),
                (edge.LabelX, edge.LabelY + 48),
                (edge.LabelX - 36, edge.LabelY),
                (edge.LabelX + 36, edge.LabelY),
                (edge.LabelX - 36, edge.LabelY - 24),
                (edge.LabelX + 36, edge.LabelY - 24),
                (edge.LabelX - 36, edge.LabelY + 24),
                (edge.LabelX + 36, edge.LabelY + 24),
            };

            var chosen = candidates.FirstOrDefault(candidate =>
            {
                var rect = SvgHelper.LabelRect(candidate.X, candidate.Y, label);
                return Inside(rect, totalW, totalH)
                    && nodeObstacles.All(obstacle => !SvgHelper.RectOverlaps(rect, obstacle, 4))
                    && placedLabelRects.All(previous => !SvgHelper.RectOverlaps(rect, previous, 6));
            }, (X: edge.LabelX, Y: edge.LabelY));
            var chosenRect = SvgHelper.LabelRect(chosen.X, chosen.Y, label);
            labelPositions[edge.Transition.Id] = chosen;
            placedLabelRects.Add(chosenRect);
        }

        for (var i = 0; i < routedForward.Count; i++)
        {
            if (labelPositions.TryGetValue(routedForward[i].Transition.Id, out var position))
            {
                routedForward[i] = routedForward[i] with { LabelX = position.X, LabelY = position.Y };
            }
        }
        for (var i = 0; i < routedBackward.Count; i++)
        {
            if (labelPositions.TryGetValue(routedBackward[i].Transition.Id, out var position))
            {
                routedBackward[i] = routedBackward[i] with { LabelX = position.X, LabelY = position.Y };
            }
        }

        // Pre-render static nodes
        var nodesSb = new StringBuilder();
        foreach (var ln in nodes.Values)
        {
            switch (ln.Node.Kind)
            {
                case "start":
                    nodesSb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(ln.Cx)}\" cy=\"{SvgHelper.F(ln.Cy)}\" r=\"9\"/>");
                    break;
                case "end":
                    nodesSb.Append($"<circle class=\"fb\" cx=\"{SvgHelper.F(ln.Cx)}\" cy=\"{SvgHelper.F(ln.Cy)}\" r=\"10.5\"/>");
                    nodesSb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(ln.Cx)}\" cy=\"{SvgHelper.F(ln.Cy)}\" r=\"6\"/>");
                    nodesSb.Append($"<text class=\"fs\" x=\"{SvgHelper.F(ln.Cx)}\" y=\"{SvgHelper.F(ln.Cy + 26)}\" text-anchor=\"middle\">{SvgHelper.Esc(ln.Label)}</text>");
                    break;
                case "decision":
                case "merge":
                    const double r = 16;
                    nodesSb.Append($"<polygon class=\"fb\" points=\"{SvgHelper.F(ln.Cx)},{SvgHelper.F(ln.Cy - r)} {SvgHelper.F(ln.Cx + r)},{SvgHelper.F(ln.Cy)} {SvgHelper.F(ln.Cx)},{SvgHelper.F(ln.Cy + r)} {SvgHelper.F(ln.Cx - r)},{SvgHelper.F(ln.Cy)}\"/>");
                    break;
                case "action":
                    var x = ln.Cx - ln.W / 2.0;
                    var y = ln.Cy - ln.H / 2.0;
                    nodesSb.Append($"<rect class=\"fb\" x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(y)}\" width=\"{SvgHelper.F(ln.W)}\" height=\"{SvgHelper.F(ln.H)}\" rx=\"16\"/>");
                    var startY = ln.Cy - (ln.Lines.Count - 1) * 8.0 + 4.5;
                    SvgHelper.AppendCenteredTextLines(nodesSb, ln.Cx, startY, 16, ln.Lines, "fn");
                    break;
            }
        }

        return new PreparedLayout
        {
            Suc = suc,
            TotalW = totalW,
            TotalH = totalH,
            StaticNodes = nodesSb.ToString(),
            CoveredTransitions = coveredTids,
            ForwardEdges = routedForward,
            BackwardEdges = routedBackward,
        };
    }

    internal string RenderPrepared(
        PreparedLayout layout,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false)
    {
        if (layout.EmptySvg is not null) return layout.EmptySvg;

        var sb = new StringBuilder(layout.StaticNodes.Length + 512);
        string markerId, markerHiId, markerUncId;
        if (useSharedMarkers)
        {
            markerId = SvgHelper.SharedOpenMarker;
            markerHiId = SvgHelper.SharedOpenMarkerHi;
            markerUncId = SvgHelper.SharedOpenMarkerUnc;
        }
        else
        {
            var suffix = string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SvgHelper.SanitizeId(markerSuffix);
            markerId = $"msv-{SvgHelper.SanitizeId(layout.Suc.Id)}{suffix}";
            markerHiId = markerId + "-hi";
            markerUncId = markerId + "-unc";
        }

        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(layout.TotalW)} {SvgHelper.F(layout.TotalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc("サービスユースケース「" + layout.Suc.Name + "」のアクティビティ図")}\">");
        if (!useSharedMarkers)
        {
            sb.Append("<defs>");
            SvgHelper.AppendOpenArrowMarker(sb, markerId, "fmo");
            SvgHelper.AppendOpenArrowMarker(sb, markerHiId, "fmhi");
            SvgHelper.AppendOpenArrowMarker(sb, markerUncId, "fmunc");
            sb.Append("</defs>");
        }

        var labels = new List<string>();

        (string EdgeClass, string Marker) ResolveEdgeStyle(string tid, bool isLoop)
        {
            var uncovered = !layout.CoveredTransitions.Contains(tid);
            var cls = isLoop ? "fl fl-loop" : "fl";
            var mk = uncovered ? markerUncId : markerId;
            if (uncovered) cls += " fl-uncovered";
            if (highlightTransitions is not null)
            {
                if (highlightTransitions.Contains(tid))
                {
                    cls += " is-highlighted";
                    mk = markerHiId;
                }
                else
                {
                    cls += " is-dimmed";
                }
            }
            return (cls, mk);
        }

        string ResolveLabelClass(string baseCls, string tid) =>
            highlightTransitions is null ? baseCls
            : highlightTransitions.Contains(tid) ? baseCls + " ft-hi"
            : baseCls + " is-dimmed";

        void RenderEdgeGroup(IReadOnlyList<RoutedEdge> edges, string labelBaseCls)
        {
            IEnumerable<RoutedEdge> ordered = highlightTransitions is null
                ? edges
                : edges.OrderBy(r => highlightTransitions.Contains(r.Transition.Id) ? 1 : 0).ThenBy(r => r.TrackIndex);
            foreach (var r in ordered)
            {
                var (edgeCls, mk) = ResolveEdgeStyle(r.Transition.Id, r.IsLoop);
                var coverage = layout.CoveredTransitions.Contains(r.Transition.Id) ? "covered" : "uncovered";
                sb.Append(SvgHelper.PolylinePath(r.Points, edgeCls, mk, r.Transition.Id, coverage));
                if (!string.IsNullOrWhiteSpace(r.Transition.Guard))
                {
                    labels.Add(SvgHelper.LabelPill(r.LabelX, r.LabelY, $"[{r.Transition.Guard}]", ResolveLabelClass(labelBaseCls, r.Transition.Id), coverage));
                }
            }
        }

        RenderEdgeGroup(layout.ForwardEdges, "ft");
        RenderEdgeGroup(layout.BackwardEdges, "ft ft-loop");

        sb.Append(layout.StaticNodes);
        foreach (var l in labels) sb.Append(l);
        sb.Append("</svg>");
        return sb.ToString();
    }
}
