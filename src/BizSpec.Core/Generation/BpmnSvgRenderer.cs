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

    private sealed record VEdge(string From, string To, string Label, string? TransitionId, bool IsUncovered);

    public string Render(BizSpecModel model, BusinessUseCase buc, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null)
    {
        var tasksById = model.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var actorsById = model.Actors.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var sucByTaskId = model.SystemUseCases.ToDictionary(s => s.Refines, StringComparer.Ordinal);
        var coveredTids = buc.Scenarios.SelectMany(s => ScenarioFlowAnalyzer.AnalyzeBusiness(buc, s).ExecutedTransitions).ToHashSet(StringComparer.Ordinal);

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
        foreach (var n in buc.Nodes)
        {
            var actorId = actorOfNode[n.Id];
            if (n.Kind == "task")
            {
                var task = tasksById[n.Task!];
                var lines = SvgHelper.WrapText(task.Name, 11);
                var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
                var boxW = Math.Clamp(maxW + 28, 144, 210);
                var boxH = lines.Count > 1 ? 68 : 56;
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
                    vEdges.Add(new VEdge(n.Id, gwId, "", null, false));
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

        foreach (var tr in buc.Transitions)
        {
            var uncovered = buc.Scenarios.Count > 0 && !coveredTids.Contains(tr.Id);
            if (gatewayForTask.TryGetValue(tr.From, out var gwId))
            {
                var task = tasksById[buc.Nodes.First(n => n.Id == tr.From).Task!];
                var outcomeName = task.Outcomes.First(o => o.Id == tr.Outcome).Name;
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

        // 3. Assign columns via BFS from start node(s)
        var adj = vEdges.GroupBy(e => e.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var sn in vNodes.Values.Where(v => v.Kind == "start"))
        {
            sn.Col = 0;
            visited.Add(sn.Id);
            queue.Enqueue(sn.Id);
        }
        while (queue.Count > 0)
        {
            var curId = queue.Dequeue();
            var cur = vNodes[curId];
            if (!adj.TryGetValue(curId, out var outs)) continue;
            // Visit non-end targets first so main flow advances cleanly, then end targets
            foreach (var e in outs.OrderBy(x => vNodes[x.To].Kind == "end" ? 1 : 0))
            {
                if (!visited.Add(e.To)) continue;
                vNodes[e.To].Col = cur.Col + 1;
                queue.Enqueue(e.To);
            }
        }
        // Any unreachable node
        foreach (var vn in vNodes.Values.Where(v => !visited.Contains(v.Id)))
        {
            vn.Col = 0;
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
        const double rowHeight = 96;
        const double lanePadTop = 26;
        const double lanePadBottom = 34;
        var laneTop = new Dictionary<string, double>(StringComparer.Ordinal);
        var laneBottom = new Dictionary<string, double>(StringComparer.Ordinal);
        var laneNodeTopOffset = new Dictionary<string, double>(StringComparer.Ordinal);
        double curY = 2;

        for (var i = 0; i < laneOrder.Count; i++)
        {
            var actorId = laneOrder[i];
            var extraTop = i == 0 ? topTracksHeight : 0;
            var maxSubRow = vNodes.Values.Where(v => v.ActorId == actorId).Select(v => v.SubRow).DefaultIfEmpty(0).Max();
            var laneH = lanePadTop + extraTop + (maxSubRow + 1) * rowHeight + lanePadBottom;
            laneTop[actorId] = curY;
            laneBottom[actorId] = curY + laneH;
            laneNodeTopOffset[actorId] = lanePadTop + extraTop;
            curY += laneH;
        }
        var totalH = curY + 4;

        // Assign exact Cx, Cy to all nodes
        foreach (var vn in vNodes.Values)
        {
            vn.Cx = colCenterX[vn.Col];
            vn.Cy = laneTop[vn.ActorId] + laneNodeTopOffset[vn.ActorId] + vn.SubRow * rowHeight + rowHeight / 2.0;
        }

        // Build SVG
        var sb = new StringBuilder();
        var suffix = string.IsNullOrEmpty(markerSuffix) ? "" : "-" + SanitizeId(markerSuffix);
        var markerId = $"fa-{SanitizeId(buc.Id)}{suffix}";

        string ApplyHighlight(string baseCls, string? tid)
        {
            if (highlightTransitions is null || string.IsNullOrEmpty(tid)) return baseCls;
            return highlightTransitions.Contains(tid) ? baseCls + " is-highlighted" : baseCls + " is-dimmed";
        }
        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(totalW)} {SvgHelper.F(totalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(buc.Name + " の業務フロー図（BPMN）")}\">");
        sb.Append($"<defs><marker id=\"{markerId}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"fa\" d=\"M1 1.5 L11 6 L1 10.5 Z\"/></marker></defs>");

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

        // Forward edges (draw highlighted edges last so shared segments stay crisp on top)
        var orderedForwardEdges = highlightTransitions is null
            ? forwardEdges
            : forwardEdges.OrderBy(e => !string.IsNullOrEmpty(e.TransitionId) && highlightTransitions.Contains(e.TransitionId) ? 1 : 0).ToList();
        foreach (var e in orderedForwardEdges)
        {
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            var x1 = f.Cx + f.W / 2.0;
            var y1 = f.Cy;
            var x2 = t.Cx - t.W / 2.0 - 2;
            var y2 = t.Cy;

            List<(double X, double Y)> pts;
            double lx, ly;

            if (Math.Abs(y1 - y2) < 1.0)
            {
                pts = [(x1, y1), (x2, y2)];
                lx = (x1 + x2) / 2.0;
                ly = y1 - 14;
            }
            else if (f.Kind == "xgw" || f.Kind == "fork")
            {
                // Exit vertically from gateway top/bottom when going to another row/lane
                var exitY = y2 > y1 ? f.Cy + f.H / 2.0 : f.Cy - f.H / 2.0;
                pts = [(f.Cx, exitY), (f.Cx, y2), (x2, y2)];
                lx = (f.Cx + x2) / 2.0;
                ly = y2 - 14;
            }
            else
            {
                var midX = x1 + Math.Min(26, (x2 - x1) / 2.0);
                pts = [(x1, y1), (midX, y1), (midX, y2), (x2, y2)];
                lx = (midX + x2) / 2.0;
                ly = y2 - 14;
            }

            var edgeClass = ApplyHighlight(e.IsUncovered ? "fl fl-uncovered" : "fl", e.TransitionId);
            sb.Append(SvgHelper.PolylinePath(pts, edgeClass, markerId, e.TransitionId));
            if (!string.IsNullOrEmpty(e.Label))
            {
                labels.Add(SvgHelper.LabelPill(lx, ly, e.Label));
            }
        }

        // Backward edges (routed cleanly through dedicated top tracks to guarantee zero collisions)
        for (var i = 0; i < backwardEdges.Count; i++)
        {
            var e = backwardEdges[i];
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
            var loopClass = ApplyHighlight(e.IsUncovered ? "fl fl-loop fl-uncovered" : "fl fl-loop", e.TransitionId);
            sb.Append(SvgHelper.PolylinePath(pts, loopClass, markerId, e.TransitionId));
            if (!string.IsNullOrEmpty(e.Label))
            {
                labels.Add(SvgHelper.LabelPill((startX + endX) / 2.0, trackY, e.Label, "ft ft-loop"));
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
        if (lines.Count == 1)
        {
            sb.Append($"<text class=\"fn\" x=\"{SvgHelper.F(vn.Cx)}\" y=\"{SvgHelper.F(vn.Cy + 10)}\" text-anchor=\"middle\">{SvgHelper.Esc(lines[0])}</text>");
        }
        else
        {
            var baseY = vn.Cy + 2;
            for (var i = 0; i < lines.Count; i++)
            {
                sb.Append($"<text class=\"fn\" x=\"{SvgHelper.F(vn.Cx)}\" y=\"{SvgHelper.F(baseY + i * 16)}\" text-anchor=\"middle\">{SvgHelper.Esc(lines[i])}</text>");
            }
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
