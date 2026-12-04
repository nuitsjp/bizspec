using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

public sealed class BpmnSvgRenderer
{
    private sealed class VNode
    {
        public required string Id { get; init; }
        public required string Kind { get; init; } // start | end | task | xgw | fork | join
        public string Label { get; init; } = "";
        public string SubTag { get; init; } = "";
        public string? LinkHash { get; init; }
        public string ActorId { get; set; } = "";
        public int Col { get; set; }
        public int SubRow { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    private sealed record VEdge(
        string From,
        string To,
        string Label,
        string? TransitionId,
        bool IsUncovered,
        IReadOnlyList<string>? LinkedTransitionIds = null);

    public string Render(BizSpecModel model, BusinessUseCase buc, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null)
    {
        var tasksById = model.Tasks.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var actorsById = model.Actors.GroupBy(a => a.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var sucByTaskId = model.SystemUseCases.GroupBy(s => s.Refines, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var coveredTids = buc.Scenarios.SelectMany(s => ScenarioFlowAnalyzer.AnalyzeBusiness(buc, s).ExecutedTransitions).ToHashSet(StringComparer.Ordinal);

        if (buc.Nodes.Count == 0)
        {
            return $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc(buc.Name + " の業務フロー図（BPMN）")}\"><rect class=\"pl\" x=\"1\" y=\"1\" width=\"358\" height=\"118\"/><text class=\"fs\" x=\"180\" y=\"64\" text-anchor=\"middle\">節点が定義されていません</text></svg>";
        }

        // 1. Expand task nodes with >= 2 outcomes into task + exclusive gateway (ADR-10, concept-model)
        var vNodes = new Dictionary<string, VNode>(StringComparer.Ordinal);
        var vEdges = new List<VEdge>();

        var outgoingByNode = buc.Transitions
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var incomingByNode = buc.Transitions
            .GroupBy(t => t.To, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // Determine actor for each logical node
        var actorOfNode = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in buc.Nodes)
        {
            if (n.Kind == "task" && n.Task is not null && tasksById.TryGetValue(n.Task, out var t))
            {
                actorOfNode[n.Id] = t.Actor;
            }
        }
        // Infer actor for non-task nodes from connected task nodes
        var defaultActor = model.Actors.FirstOrDefault()?.Id ?? "default";
        foreach (var n in buc.Nodes)
        {
            if (actorOfNode.ContainsKey(n.Id)) continue;
            string? inferred = null;
            if (n.Kind == "start" && outgoingByNode.TryGetValue(n.Id, out var outs))
            {
                inferred = outs.Select(e => actorOfNode.GetValueOrDefault(e.To)).FirstOrDefault(a => a is not null);
            }
            else if (incomingByNode.TryGetValue(n.Id, out var ins))
            {
                inferred = ins.Select(e => actorOfNode.GetValueOrDefault(e.From)).FirstOrDefault(a => a is not null);
            }
            if (inferred is null && outgoingByNode.TryGetValue(n.Id, out var outs2))
            {
                inferred = outs2.Select(e => actorOfNode.GetValueOrDefault(e.To)).FirstOrDefault(a => a is not null);
            }
            actorOfNode[n.Id] = inferred ?? defaultActor;
        }

        var gatewayForTask = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodesById = buc.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var n in nodesById.Values)
        {
            var actorId = actorOfNode[n.Id];
            if (n.Kind == "task" && n.Task is not null && tasksById.TryGetValue(n.Task, out var task))
            {
                var lines = SvgHelper.WrapText(task.Name, 11);
                var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
                var boxW = Math.Clamp(maxW + 28, 144, 340);
                var boxH = Math.Max(56, 26 + lines.Count * 16 + 12);
                var kindTag = task.Kind switch
                {
                    "user" => "ユーザー",
                    "service" => "サービス",
                    "manual" => "マニュアル",
                    _ => task.Kind,
                };
                var linkHash = sucByTaskId.TryGetValue(task.Id, out var suc) ? $"#/systems/{suc.SystemId}/use-cases/{suc.Id}" : null;
                vNodes[n.Id] = new VNode
                {
                    Id = n.Id,
                    Kind = "task",
                    Label = task.Name,
                    SubTag = kindTag,
                    LinkHash = linkHash,
                    ActorId = actorId,
                    W = boxW,
                    H = boxH,
                };

                if (task.Outcomes.Count > 1)
                {
                    var gwId = $"__gw_{n.Id}";
                    gatewayForTask[n.Id] = gwId;
                    vNodes[gwId] = new VNode
                    {
                        Id = gwId,
                        Kind = "xgw",
                        ActorId = actorId,
                        W = 36,
                        H = 36,
                    };
                    var linkedTids = outgoingByNode.TryGetValue(n.Id, out var taskOuts)
                        ? taskOuts.Select(tr => tr.Id).ToList()
                        : [];
                    var allUncovered = buc.Scenarios.Count > 0 && linkedTids.Count > 0 && linkedTids.All(tid => !coveredTids.Contains(tid));
                    vEdges.Add(new VEdge(n.Id, gwId, "", null, allUncovered, linkedTids));
                }
            }
            else if (n.Kind == "start")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "start", ActorId = actorId, W = 24, H = 24 };
            }
            else if (n.Kind == "end")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "end", Label = n.Name ?? "", ActorId = actorId, W = 24, H = 24 };
            }
            else if (n.Kind == "fork" || n.Kind == "join")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = n.Kind, ActorId = actorId, W = 36, H = 36 };
            }
        }

        if (vNodes.Count == 0)
        {
            return $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc(buc.Name + " の業務フロー図（BPMN）")}\"><rect class=\"pl\" x=\"1\" y=\"1\" width=\"358\" height=\"118\"/></svg>";
        }

        foreach (var tr in buc.Transitions)
        {
            if (!vNodes.ContainsKey(tr.From) || !vNodes.ContainsKey(tr.To)) continue;
            var uncovered = buc.Scenarios.Count > 0 && !coveredTids.Contains(tr.Id);
            if (gatewayForTask.TryGetValue(tr.From, out var gwId))
            {
                var task = tasksById[nodesById[tr.From].Task!];
                var outcomeName = task.Outcomes.FirstOrDefault(o => o.Id == tr.Outcome)?.Name ?? tr.Outcome ?? "";
                vEdges.Add(new VEdge(gwId, tr.To, outcomeName, tr.Id, uncovered));
            }
            else
            {
                vEdges.Add(new VEdge(tr.From, tr.To, "", tr.Id, uncovered));
            }
        }

        // 2. Order lanes according to actors.yaml definition order (only participating actors)
        var usedActors = vNodes.Values.Select(v => v.ActorId).ToHashSet(StringComparer.Ordinal);
        var laneOrder = model.Actors
            .Where(a => usedActors.Contains(a.Id))
            .Select(a => a.Id)
            .ToList();
        if (laneOrder.Count == 0) laneOrder.Add(defaultActor);

        // 3. Identify cycle back-edges via deterministic DFS and compute longest-path columns on the resulting DAG
        //    so asymmetric parallel branches converging at join (or nested fork/join) always stay forward.
        var rawAdj = vEdges
            .Select((e, idx) => (Edge: e, Idx: idx))
            .GroupBy(x => x.Edge.From, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => vNodes[x.Edge.To].Kind == "end" ? 1 : 0)
                    .ThenBy(x => x.Edge.TransitionId ?? x.Edge.To, StringComparer.Ordinal)
                    .ToList(),
                StringComparer.Ordinal);

        var backEdges = new HashSet<int>();
        var dfsVisited = new HashSet<string>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);

        void Dfs(string u)
        {
            dfsVisited.Add(u);
            onStack.Add(u);
            if (rawAdj.TryGetValue(u, out var outs))
            {
                foreach (var (e, idx) in outs)
                {
                    if (onStack.Contains(e.To))
                    {
                        backEdges.Add(idx);
                    }
                    else if (!dfsVisited.Contains(e.To))
                    {
                        Dfs(e.To);
                    }
                }
            }
            onStack.Remove(u);
        }

        foreach (var sn in vNodes.Values.Where(v => v.Kind == "start").OrderBy(v => v.Id, StringComparer.Ordinal))
        {
            if (!dfsVisited.Contains(sn.Id)) Dfs(sn.Id);
        }
        foreach (var vn in vNodes.Values.OrderBy(v => v.Id, StringComparer.Ordinal))
        {
            if (!dfsVisited.Contains(vn.Id)) Dfs(vn.Id);
        }

        var dagEdges = vEdges.Where((_, idx) => !backEdges.Contains(idx)).ToList();
        var dagAdj = dagEdges.GroupBy(e => e.From, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var inDeg = vNodes.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var e in dagEdges)
        {
            inDeg[e.To]++;
        }

        var topo = new List<string>(vNodes.Count);
        var queue = new Queue<string>(
            vNodes.Values
                .Where(v => inDeg[v.Id] == 0)
                .OrderBy(v => v.Kind == "start" ? 0 : 1)
                .ThenBy(v => v.Id, StringComparer.Ordinal)
                .Select(v => v.Id));
        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            topo.Add(u);
            if (!dagAdj.TryGetValue(u, out var outs)) continue;
            foreach (var e in outs)
            {
                inDeg[e.To]--;
                if (inDeg[e.To] == 0) queue.Enqueue(e.To);
            }
        }
        foreach (var id in vNodes.Keys.Where(id => !topo.Contains(id))) topo.Add(id);

        foreach (var u in topo)
        {
            if (!dagAdj.TryGetValue(u, out var outs)) continue;
            var curCol = vNodes[u].Col;
            foreach (var e in outs)
            {
                if (vNodes[e.To].Col < curCol + 1)
                {
                    vNodes[e.To].Col = curCol + 1;
                }
            }
        }

        // Place end nodes to the right of all incoming predecessors so merging end flows stay forward
        foreach (var endNode in vNodes.Values.Where(v => v.Kind == "end"))
        {
            var maxPredCol = vEdges
                .Where(e => e.To == endNode.Id)
                .Select(e => vNodes[e.From].Col)
                .DefaultIfEmpty(endNode.Col - 1)
                .Max();
            endNode.Col = Math.Max(endNode.Col, maxPredCol + 1);
        }

        // 4. Resolve (lane, col) collisions by assigning SubRow within the lane
        foreach (var group in vNodes.Values.GroupBy(v => (v.ActorId, v.Col)))
        {
            var list = group
                .OrderBy(v => v.Kind == "end" ? 1 : 0)
                .ThenBy(v => v.Id, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < list.Count; i++)
            {
                list[i].SubRow = i;
            }
        }

        // 5. Compute column X centers dynamically from node widths
        var maxCol = vNodes.Values.Max(v => v.Col);
        var colWidths = new double[maxCol + 1];
        for (var c = 0; c <= maxCol; c++)
        {
            var inCol = vNodes.Values.Where(v => v.Col == c).ToList();
            colWidths[c] = inCol.Count > 0 ? inCol.Max(v => Math.Max(v.W, v.Kind == "end" ? SvgHelper.EstimateTextWidth(v.Label, 11.5) + 12 : 0)) : 40;
        }

        const double headerW = 54;
        const double leftPad = 36;
        const double minColGap = 64;

        // Compute per-column gap considering outgoing label widths so labels never collide with boxes
        var colGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++)
        {
            double gap = minColGap;
            foreach (var e in vEdges)
            {
                if (string.IsNullOrEmpty(e.Label)) continue;
                var f = vNodes[e.From];
                var t = vNodes[e.To];
                if (f.Col == c && t.Col == c + 1)
                {
                    var labelW = SvgHelper.EstimateTextWidth(e.Label, 11.5) + 30;
                    if (labelW > gap) gap = labelW;
                }
            }
            colGaps[c] = gap;
        }

        var colCenterX = new double[maxCol + 1];
        double curX = headerW + leftPad;
        for (var c = 0; c <= maxCol; c++)
        {
            colCenterX[c] = curX + colWidths[c] / 2.0;
            curX += colWidths[c] + (c < maxCol ? colGaps[c] : 0);
        }
        var totalW = curX + 44;

        // 6. Identify backward edges (loops/reworks) to allocate top routing tracks cleanly inside the pool
        var backwardEdges = new List<VEdge>();
        var forwardEdges = new List<VEdge>();
        foreach (var e in vEdges)
        {
            var from = vNodes[e.From];
            var to = vNodes[e.To];
            if (to.Col <= from.Col)
            {
                backwardEdges.Add(e);
            }
            else
            {
                forwardEdges.Add(e);
            }
        }

        const double trackSpacing = 26;
        const double topPadBase = 14;
        var topTracksHeight = backwardEdges.Count > 0 ? backwardEdges.Count * trackSpacing + 14 : 0;

        // 7. Compute lane Y coordinates (top lane absorbs the loop-track headroom so all flows stay inside the pool)
        const double lanePadTop = 26;
        const double lanePadBottom = 34;
        var laneTop = new Dictionary<string, double>(StringComparer.Ordinal);
        var laneBottom = new Dictionary<string, double>(StringComparer.Ordinal);
        var laneNodeTopOffset = new Dictionary<string, double>(StringComparer.Ordinal);
        var laneRowHeight = new Dictionary<string, double>(StringComparer.Ordinal);
        double curY = 2;

        for (var i = 0; i < laneOrder.Count; i++)
        {
            var actorId = laneOrder[i];
            var extraTop = i == 0 ? topTracksHeight : 0;
            var laneNodes = vNodes.Values.Where(v => v.ActorId == actorId).ToList();
            var maxSubRow = laneNodes.Select(v => v.SubRow).DefaultIfEmpty(0).Max();
            var maxNodeH = laneNodes.Select(v => v.H).DefaultIfEmpty(60.0).Max();
            var rowH = Math.Max(96.0, maxNodeH + 34.0);
            var laneH = lanePadTop + extraTop + (maxSubRow + 1) * rowH + lanePadBottom;
            laneTop[actorId] = curY;
            laneBottom[actorId] = curY + laneH;
            laneNodeTopOffset[actorId] = lanePadTop + extraTop;
            laneRowHeight[actorId] = rowH;
            curY += laneH;
        }
        var totalH = curY + 4;

        // Assign exact Cx, Cy to all nodes
        foreach (var vn in vNodes.Values)
        {
            var rowH = laneRowHeight[vn.ActorId];
            vn.Cx = colCenterX[vn.Col];
            vn.Cy = laneTop[vn.ActorId] + laneNodeTopOffset[vn.ActorId] + vn.SubRow * rowH + rowH / 2.0;
        }

        // Build SVG
        var sb = new StringBuilder();
        var suffix = string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SanitizeId(markerSuffix);
        var markerId = $"fa-{SanitizeId(buc.Id)}{suffix}";
        var markerHiId = markerId + "-hi";
        var markerUncId = markerId + "-unc";

        bool IsHighlighted(VEdge e)
        {
            if (highlightTransitions is null) return false;
            if (!string.IsNullOrEmpty(e.TransitionId)) return highlightTransitions.Contains(e.TransitionId);
            if (e.LinkedTransitionIds is { Count: > 0 }) return e.LinkedTransitionIds.Any(highlightTransitions.Contains);
            return false;
        }

        bool HasHighlightScope(VEdge e) =>
            highlightTransitions is not null && (!string.IsNullOrEmpty(e.TransitionId) || e.LinkedTransitionIds is { Count: > 0 });

        (string EdgeClass, string Marker) ResolveEdgeStyle(string baseCls, VEdge e)
        {
            var cls = e.IsUncovered ? baseCls + " fl-uncovered" : baseCls;
            var mk = e.IsUncovered ? markerUncId : markerId;
            if (HasHighlightScope(e))
            {
                if (IsHighlighted(e))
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

        string ResolveLabelClass(string baseCls, VEdge e)
        {
            if (!HasHighlightScope(e)) return baseCls;
            return IsHighlighted(e) ? baseCls + " ft-hi" : baseCls + " is-dimmed";
        }

        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(buc.Name + " の業務フロー図（BPMN）")}\">");
        sb.Append($"<defs>");
        sb.Append($"<marker id=\"{markerId}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fa\" d=\"M1 1.5 L11 6 L1 10.5 Z\"/></marker>");
        sb.Append($"<marker id=\"{markerHiId}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path fill=\"#2563eb\" d=\"M1 1.5 L11 6 L1 10.5 Z\"/></marker>");
        sb.Append($"<marker id=\"{markerUncId}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path fill=\"#d97706\" d=\"M1 1.5 L11 6 L1 10.5 Z\"/></marker>");
        sb.Append("</defs>");

        // Pool frame & lane dividers
        var poolY = laneTop[laneOrder[0]];
        var poolH = laneBottom[laneOrder[^1]] - poolY;
        sb.Append($"<rect class=\"pl\" x=\"1\" y=\"{SvgHelper.F(poolY)}\" width=\"{SvgHelper.F(totalW - 2)}\" height=\"{SvgHelper.F(poolH)}\"/>");
        sb.Append($"<line class=\"pl\" x1=\"27\" y1=\"{SvgHelper.F(poolY)}\" x2=\"27\" y2=\"{SvgHelper.F(poolY + poolH)}\"/>");
        sb.Append($"<line class=\"pl\" x1=\"{SvgHelper.F(headerW)}\" y1=\"{SvgHelper.F(poolY)}\" x2=\"{SvgHelper.F(headerW)}\" y2=\"{SvgHelper.F(poolY + poolH)}\"/>");
        sb.Append($"<text class=\"ll\" transform=\"translate(18,{SvgHelper.F(poolY + poolH / 2.0)}) rotate(-90)\" text-anchor=\"middle\">{SvgHelper.Esc(buc.Name)}</text>");

        for (var i = 0; i < laneOrder.Count; i++)
        {
            var actorId = laneOrder[i];
            var y0 = laneTop[actorId];
            var y1 = laneBottom[actorId];
            if (i > 0)
            {
                sb.Append($"<line class=\"pl\" x1=\"27\" y1=\"{SvgHelper.F(y0)}\" x2=\"{SvgHelper.F(totalW - 1)}\" y2=\"{SvgHelper.F(y0)}\"/>");
            }
            var actorName = actorsById.TryGetValue(actorId, out var a) ? a.Name : actorId;
            sb.Append($"<text class=\"ll\" transform=\"translate(44,{SvgHelper.F((y0 + y1) / 2.0)}) rotate(-90)\" text-anchor=\"middle\">{SvgHelper.Esc(actorName)}</text>");
        }

        // Draw edges first, labels after edges
        var labels = new List<string>();
        var forwardPairGroups = forwardEdges
            .GroupBy(e => (e.From, e.To))
            .ToDictionary(g => g.Key, g => g.ToList());
        var rowBypassCount = new Dictionary<(string ActorId, int SubRow), int>();

        // Forward edges (draw highlighted edges last so shared segments stay crisp on top)
        var orderedForwardEdges = highlightTransitions is null
            ? forwardEdges
            : forwardEdges.OrderBy(e => IsHighlighted(e) ? 1 : 0).ToList();
        foreach (var e in orderedForwardEdges)
        {
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            var pairGroup = forwardPairGroups[(e.From, e.To)];
            var pairIdx = pairGroup.IndexOf(e);
            var pairCount = pairGroup.Count;
            var yMultiOffset = pairCount > 1 ? (pairIdx - (pairCount - 1) / 2.0) * 18.0 : 0.0;

            var x1 = f.Cx + f.W / 2.0;
            var y1 = f.Cy + yMultiOffset;
            var x2 = t.Cx - t.W / 2.0 - 2;
            var y2 = t.Cy + yMultiOffset;

            List<(double X, double Y)> pts;
            double lx, ly;

            if (Math.Abs(f.Cy - t.Cy) < 1.0)
            {
                var obstacles = vNodes.Values
                    .Where(n => n.Col > f.Col && n.Col < t.Col && Math.Abs(n.Cy - f.Cy) < Math.Max(f.H, n.H) / 2.0 + 4)
                    .ToList();
                if (obstacles.Count > 0)
                {
                    var key = (f.ActorId, f.SubRow);
                    var bIdx = rowBypassCount.GetValueOrDefault(key);
                    rowBypassCount[key] = bIdx + 1;
                    var maxH = Math.Max(Math.Max(f.H, t.H), obstacles.Max(o => o.H));
                    var bypassY = f.Cy + maxH / 2.0 + 20.0 + bIdx * 18.0;
                    var c1x = x1 + 14;
                    var c2x = x2 - 14;
                    pts = [(x1, f.Cy), (c1x, f.Cy), (c1x, bypassY), (c2x, bypassY), (c2x, t.Cy), (x2, t.Cy)];
                    lx = (c1x + c2x) / 2.0;
                    ly = bypassY - 11;
                }
                else
                {
                    pts = [(x1, y1), (x2, y2)];
                    lx = (x1 + x2) / 2.0;
                    ly = pairCount > 1 && pairIdx > 0 ? y1 + 14 : y1 - 14;
                }
            }
            else if (f.Kind == "xgw" || f.Kind == "fork")
            {
                // Exit vertically from gateway top/bottom when going to another row/lane
                var exitY = y2 > f.Cy ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
                pts = [(f.Cx, exitY), (f.Cx, y2), (x2, y2)];
                lx = (f.Cx + x2) / 2.0;
                ly = y2 - 14;
            }
            else
            {
                var midX = x1 + Math.Min(26, (x2 - x1) / 2.0) + pairIdx * 10;
                pts = [(x1, y1), (midX, y1), (midX, y2), (x2, y2)];
                lx = (midX + x2) / 2.0;
                ly = y2 - 14;
            }

            var (edgeClass, mk) = ResolveEdgeStyle("fl", e);
            sb.Append(SvgHelper.PolylinePath(pts, edgeClass, mk, e.TransitionId));
            if (!string.IsNullOrEmpty(e.Label))
            {
                labels.Add(SvgHelper.LabelPill(lx, ly, e.Label, ResolveLabelClass("ft", e)));
            }
        }

        // Backward edges (routed cleanly through dedicated top tracks to guarantee zero collisions; highlighted drawn last)
        var indexedBackward = backwardEdges
            .Select((e, idx) => (Edge: e, TrackIndex: idx))
            .OrderBy(x => IsHighlighted(x.Edge) ? 1 : 0)
            .ThenBy(x => x.TrackIndex)
            .ToList();
        foreach (var (e, i) in indexedBackward)
        {
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            var trackY = topPadBase + 10 + i * trackSpacing;

            // Spread entry X slightly on target top edge if multiple loops return to same node
            var sameTargetCount = backwardEdges.Count(b => b.To == e.To);
            var sameTargetIdx = backwardEdges.Take(i).Count(b => b.To == e.To);
            var entryOffset = sameTargetCount > 1 ? (sameTargetIdx - (sameTargetCount - 1) / 2.0) * 26 : 0;

            var startX = f.Cx;
            var startY = f.Cy - f.H / 2.0;
            var endX = t.Cx + entryOffset;
            var endY = t.Cy - t.H / 2.0 - 2;

            var pts = new List<(double X, double Y)>
            {
                (startX, startY),
                (startX, trackY),
                (endX, trackY),
                (endX, endY),
            };
            var (loopClass, mk) = ResolveEdgeStyle("fl fl-loop", e);
            sb.Append(SvgHelper.PolylinePath(pts, loopClass, mk, e.TransitionId));
            if (!string.IsNullOrEmpty(e.Label))
            {
                labels.Add(SvgHelper.LabelPill((startX + endX) / 2.0, trackY, e.Label, ResolveLabelClass("ft ft-loop", e)));
            }
        }

        // Draw nodes
        foreach (var vn in vNodes.Values)
        {
            switch (vn.Kind)
            {
                case "start":
                    sb.Append($"<circle class=\"fb\" cx=\"{SvgHelper.F(vn.Cx)}\" cy=\"{SvgHelper.F(vn.Cy)}\" r=\"11\"/>");
                    break;
                case "end":
                    sb.Append($"<circle class=\"fe\" cx=\"{SvgHelper.F(vn.Cx)}\" cy=\"{SvgHelper.F(vn.Cy)}\" r=\"10\"/>");
                    sb.Append($"<text class=\"fs\" x=\"{SvgHelper.F(vn.Cx)}\" y=\"{SvgHelper.F(vn.Cy + 26)}\" text-anchor=\"middle\">{SvgHelper.Esc(vn.Label)}</text>");
                    break;
                case "xgw":
                    AppendGateway(sb, vn.Cx, vn.Cy, isParallel: false);
                    break;
                case "fork":
                case "join":
                    AppendGateway(sb, vn.Cx, vn.Cy, isParallel: true);
                    break;
                case "task":
                    AppendTask(sb, vn);
                    break;
            }
        }

        // Draw labels on top
        foreach (var l in labels) sb.Append(l);

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void AppendTask(StringBuilder sb, VNode vn)
    {
        var x = vn.Cx - vn.W / 2.0;
        var y = vn.Cy - vn.H / 2.0;
        var lines = SvgHelper.WrapText(vn.Label, 11);
        var hasLink = !string.IsNullOrEmpty(vn.LinkHash);
        if (hasLink)
        {
            sb.Append($"<g class=\"task-link\" data-nav=\"{SvgHelper.Esc(vn.LinkHash)}\" role=\"link\" tabindex=\"0\"><title>{SvgHelper.Esc(vn.Label + " のシステム詳細化を開く")}</title>");
        }
        var rectCls = hasLink ? "fb fb-linked" : "fb";
        sb.Append($"<rect class=\"{rectCls}\" x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(y)}\" width=\"{SvgHelper.F(vn.W)}\" height=\"{SvgHelper.F(vn.H)}\" rx=\"9\"/>");
        sb.Append($"<text class=\"fy\" x=\"{SvgHelper.F(x + 8)}\" y=\"{SvgHelper.F(y + 14)}\">{SvgHelper.Esc(vn.SubTag)}</text>");
        if (hasLink)
        {
            sb.Append($"<text class=\"link-ind\" x=\"{SvgHelper.F(x + vn.W - 9)}\" y=\"{SvgHelper.F(y + 14)}\" text-anchor=\"end\">詳細 ↗</text>");
        }
        var textAreaTop = y + 20.0;
        var textAreaCenterY = textAreaTop + (vn.H - 20.0) / 2.0;
        var baseY = textAreaCenterY - (lines.Count - 1) * 8.0 + 4.5;
        for (var i = 0; i < lines.Count; i++)
        {
            sb.Append($"<text class=\"fn\" x=\"{SvgHelper.F(vn.Cx)}\" y=\"{SvgHelper.F(baseY + i * 16)}\" text-anchor=\"middle\">{SvgHelper.Esc(lines[i])}</text>");
        }
        if (hasLink) sb.Append("</g>");
    }

    private static void AppendGateway(StringBuilder sb, double cx, double cy, bool isParallel)
    {
        const double r = 18;
        sb.Append($"<polygon class=\"fb\" points=\"{SvgHelper.F(cx)},{SvgHelper.F(cy - r)} {SvgHelper.F(cx + r)},{SvgHelper.F(cy)} {SvgHelper.F(cx)},{SvgHelper.F(cy + r)} {SvgHelper.F(cx - r)},{SvgHelper.F(cy)}\"/>");
        if (isParallel)
        {
            sb.Append($"<path class=\"fg\" d=\"M{SvgHelper.F(cx - 8)} {SvgHelper.F(cy)} L{SvgHelper.F(cx + 8)} {SvgHelper.F(cy)} M{SvgHelper.F(cx)} {SvgHelper.F(cy - 8)} L{SvgHelper.F(cx)} {SvgHelper.F(cy + 8)}\"/>");
        }
        else
        {
            sb.Append($"<path class=\"fg\" d=\"M{SvgHelper.F(cx - 6)} {SvgHelper.F(cy - 6)} L{SvgHelper.F(cx + 6)} {SvgHelper.F(cy + 6)} M{SvgHelper.F(cx + 6)} {SvgHelper.F(cy - 6)} L{SvgHelper.F(cx - 6)} {SvgHelper.F(cy + 6)}\"/>");
        }
    }

    private static string SanitizeId(string id) =>
        new(id.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
}
