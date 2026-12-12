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
        public List<string> Lines { get; init; } = [];
        public string SubTag { get; init; } = "";
        public string? LinkHash { get; init; }
        public bool IsCallActivity { get; init; }
        public bool Terminate { get; init; }
        public string ActorId { get; set; } = "";
        public int Col { get; set; }
        public int SubRow { get; set; }
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double W { get; set; }
        public double H { get; set; }
    }

    internal sealed record VEdge(
        string From,
        string To,
        string Label,
        string? TransitionId,
        bool IsUncovered,
        IReadOnlyList<string>? LinkedTransitionIds = null);

    internal sealed record RoutedEdge(
        VEdge Edge,
        bool IsLoop,
        List<(double X, double Y)> Points,
        double LabelX,
        double LabelY,
        int TrackIndex);

    internal sealed class PreparedLayout
    {
        public required string DiagramId { get; init; }
        public string DiagramTitle { get; init; } = "";
        public string? EmptySvg { get; init; }
        public double TotalW { get; init; }
        public double TotalH { get; init; }
        public string StaticBody { get; init; } = "";
        public string StaticNodes { get; init; } = "";
        public IReadOnlyList<RoutedEdge> ForwardEdges { get; init; } = [];
        public IReadOnlyList<RoutedEdge> BackwardEdges { get; init; } = [];
    }

    public string Render(BizSpecModel model, BusinessUseCase buc, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null)
    {
        var prepared = Prepare(model, buc);
        return RenderPrepared(prepared, highlightTransitions, markerSuffix, useSharedMarkers: false);
    }

    public string RenderManualProcess(BizSpecModel model, BusinessTask task, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null)
    {
        var prepared = PrepareManualProcess(model, task);
        return RenderPrepared(prepared, highlightTransitions, markerSuffix, useSharedMarkers: false);
    }

    internal PreparedLayout PrepareManualProcess(
        BizSpecModel model,
        BusinessTask task,
        IReadOnlySet<string>? coveredTransitions = null,
        ModelAnalysisContext? context = null)
    {
        var proc = task.Process;
        if (proc is null || proc.Nodes.Count == 0)
        {
            return new PreparedLayout
            {
                DiagramId = $"manual-{task.Id}",
                EmptySvg = $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc(task.Name + " の独立プロセス図（BPMN）")}\"><rect class=\"pl\" x=\"1\" y=\"1\" width=\"358\" height=\"118\"/><text class=\"fs\" x=\"180\" y=\"64\" text-anchor=\"middle\">節点が定義されていません</text></svg>",
            };
        }

        var actorsById = context?.ActorsById ?? model.Actors.ToFirstById(a => a.Id);
        var defaultActor = !string.IsNullOrWhiteSpace(task.Actor) ? task.Actor : (model.Actors.Count > 0 ? model.Actors[0].Id : "default");
        IReadOnlySet<string> coveredTids = coveredTransitions
            ?? context?.GetManualProcessCoverage(task).CoveredTransitions
            ?? new HashSet<string>(StringComparer.Ordinal);

        var outcomeNames = task.Outcomes.ToFirstById(o => o.Id);
        var vNodes = new Dictionary<string, VNode>(proc.Nodes.Count, StringComparer.Ordinal);
        foreach (var n in proc.Nodes)
        {
            if (n.Kind == "action")
            {
                var label = string.IsNullOrWhiteSpace(n.Name) ? n.Id : n.Name!;
                var lines = SvgHelper.WrapText(label, 11);
                var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
                var boxW = Math.Clamp(maxW + 28, 144, 340);
                var boxH = Math.Max(56, 26 + lines.Count * 16 + 12);
                vNodes[n.Id] = new VNode
                {
                    Id = n.Id,
                    Kind = "task",
                    Label = label,
                    Lines = lines,
                    SubTag = "マニュアル",
                    ActorId = defaultActor,
                    W = boxW,
                    H = boxH,
                };
            }
            else if (n.Kind == "start")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "start", ActorId = defaultActor, W = 24, H = 24 };
            }
            else if (n.Kind == "end")
            {
                var endLabel = !string.IsNullOrWhiteSpace(n.Outcome) && outcomeNames.TryGetValue(n.Outcome, out var oc)
                    ? oc.Name
                    : (n.Outcome ?? "終了");
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "end", Label = endLabel, ActorId = defaultActor, W = 24, H = 24 };
            }
            else if (n.Kind == "decision" || n.Kind == "merge")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "xgw", ActorId = defaultActor, W = 36, H = 36 };
            }
        }

        var vEdges = new List<VEdge>(proc.Transitions.Count);
        foreach (var tr in proc.Transitions)
        {
            if (!vNodes.ContainsKey(tr.From) || !vNodes.ContainsKey(tr.To)) continue;
            var uncovered = !coveredTids.Contains(tr.Id);
            vEdges.Add(new VEdge(tr.From, tr.To, tr.Guard ?? "", tr.Id, uncovered));
        }

        return LayoutAndBuildPrepared(model, $"manual-{task.Id}", task.Name, actorsById, defaultActor, vNodes, vEdges);
    }

    internal PreparedLayout Prepare(
        BizSpecModel model,
        BusinessUseCase buc,
        IReadOnlySet<string>? coveredTransitions = null,
        ModelAnalysisContext? context = null)
    {
        if (buc.Nodes.Count == 0)
        {
            return new PreparedLayout
            {
                DiagramId = buc.Id,
                EmptySvg = $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc(buc.Name + " の業務フロー図（BPMN）")}\"><rect class=\"pl\" x=\"1\" y=\"1\" width=\"358\" height=\"118\"/><text class=\"fs\" x=\"180\" y=\"64\" text-anchor=\"middle\">節点が定義されていません</text></svg>",
            };
        }

        var tasksById = context?.TasksById ?? model.Tasks.ToFirstById(t => t.Id);
        var actorsById = context?.ActorsById ?? model.Actors.ToFirstById(a => a.Id);
        var sucByTaskId = context?.SystemUseCaseByTaskId ?? model.SystemUseCases.ToFirstById(s => s.Refines);

        IReadOnlySet<string> coveredTids;
        if (coveredTransitions is not null)
        {
            coveredTids = coveredTransitions;
        }
        else if (context is not null)
        {
            coveredTids = context.GetBusinessCoverage(buc).CoveredTransitions;
        }
        else
        {
            var graph = BusinessFlowGraph.Build(buc);
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sc in buc.Scenarios)
            {
                foreach (var tid in ScenarioFlowAnalyzer.AnalyzeBusiness(graph, sc).ExecutedTransitions)
                    set.Add(tid);
            }
            coveredTids = set;
        }

        // 1. Expand task nodes with >= 2 outcomes into task + exclusive gateway (ADR-10, concept-model)
        var vNodes = new Dictionary<string, VNode>(buc.Nodes.Count + 4, StringComparer.Ordinal);
        var vEdges = new List<VEdge>(buc.Transitions.Count + 4);

        var outgoingByNode = new Dictionary<string, List<BusinessTransition>>(StringComparer.Ordinal);
        var incomingByNode = new Dictionary<string, List<BusinessTransition>>(StringComparer.Ordinal);
        foreach (var tr in buc.Transitions)
        {
            if (!outgoingByNode.TryGetValue(tr.From, out var olist)) outgoingByNode[tr.From] = olist = [];
            olist.Add(tr);
            if (!incomingByNode.TryGetValue(tr.To, out var ilist)) incomingByNode[tr.To] = ilist = [];
            ilist.Add(tr);
        }

        // Determine actor for each logical node
        var actorOfNode = new Dictionary<string, string>(buc.Nodes.Count, StringComparer.Ordinal);
        foreach (var n in buc.Nodes)
        {
            if (n.Kind == "task" && n.Task is not null && tasksById.TryGetValue(n.Task, out var t))
            {
                actorOfNode[n.Id] = t.Actor;
            }
        }
        var defaultActor = model.Actors.Count > 0 ? model.Actors[0].Id : "default";
        foreach (var n in buc.Nodes)
        {
            if (actorOfNode.ContainsKey(n.Id)) continue;
            string? inferred = null;
            if (n.Kind == "start" && outgoingByNode.TryGetValue(n.Id, out var outs))
            {
                foreach (var e in outs) if (actorOfNode.TryGetValue(e.To, out inferred)) break;
            }
            else if (incomingByNode.TryGetValue(n.Id, out var ins))
            {
                foreach (var e in ins) if (actorOfNode.TryGetValue(e.From, out inferred)) break;
            }
            if (inferred is null && outgoingByNode.TryGetValue(n.Id, out var outs2))
            {
                foreach (var e in outs2) if (actorOfNode.TryGetValue(e.To, out inferred)) break;
            }
            actorOfNode[n.Id] = inferred ?? defaultActor;
        }

        var gatewayForTask = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodesById = buc.Nodes.ToFirstById(n => n.Id);
        foreach (var n in nodesById.Values)
        {
            var actorId = actorOfNode[n.Id];
            if (n.Kind == "task" && n.Task is not null && tasksById.TryGetValue(n.Task, out var task))
            {
                var lines = SvgHelper.WrapText(task.Name, 11);
                var maxW = lines.Max(l => SvgHelper.EstimateTextWidth(l, 12.5));
                var boxW = Math.Clamp(maxW + 28, 144, 340);
                var boxH = Math.Max(56, 26 + lines.Count * 16 + 12);
                var isCallActivity = task.Kind == "manual" && task.Process is not null;
                var kindTag = isCallActivity
                    ? "コールアクティビティ"
                    : task.Kind switch
                    {
                        "user" => "ユーザー",
                        "service" => "サービス",
                        "manual" => "マニュアル",
                        _ => task.Kind,
                    };
                var linkHash = isCallActivity
                    ? $"#/business/tasks/{task.Id}"
                    : sucByTaskId.TryGetValue(task.Id, out var suc) ? $"#/systems/{suc.SystemId}/use-cases/{suc.Id}" : null;
                vNodes[n.Id] = new VNode
                {
                    Id = n.Id,
                    Kind = "task",
                    Label = task.Name,
                    Lines = lines,
                    SubTag = kindTag,
                    LinkHash = linkHash,
                    IsCallActivity = isCallActivity,
                    ActorId = actorId,
                    W = boxW,
                    H = boxH,
                };

                if (task.Outcomes.Count > 1)
                {
                    var gwId = $"__gw_{n.Id}";
                    gatewayForTask[n.Id] = gwId;
                    vNodes[gwId] = new VNode { Id = gwId, Kind = "xgw", ActorId = actorId, W = 36, H = 36 };
                    var linkedTids = outgoingByNode.TryGetValue(n.Id, out var taskOuts)
                        ? taskOuts.Select(tr => tr.Id).ToList()
                        : [];
                    var allUncovered = linkedTids.Count > 0 && linkedTids.All(tid => !coveredTids.Contains(tid));
                    vEdges.Add(new VEdge(n.Id, gwId, "", null, allUncovered, linkedTids));
                }
            }
            else if (n.Kind == "start")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "start", ActorId = actorId, W = 24, H = 24 };
            }
            else if (n.Kind == "end")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = "end", Label = n.Name ?? "", Terminate = n.Terminate, ActorId = actorId, W = 24, H = 24 };
            }
            else if (n.Kind == "fork" || n.Kind == "join")
            {
                vNodes[n.Id] = new VNode { Id = n.Id, Kind = n.Kind, ActorId = actorId, W = 36, H = 36 };
            }
        }

        if (vNodes.Count == 0)
        {
            return new PreparedLayout
            {
                DiagramId = buc.Id,
                EmptySvg = $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc(buc.Name + " の業務フロー図（BPMN）")}\"><rect class=\"pl\" x=\"1\" y=\"1\" width=\"358\" height=\"118\"/></svg>",
            };
        }

        foreach (var tr in buc.Transitions)
        {
            if (!vNodes.ContainsKey(tr.From) || !vNodes.ContainsKey(tr.To)) continue;
            var uncovered = !coveredTids.Contains(tr.Id);
            if (gatewayForTask.TryGetValue(tr.From, out var gwId))
            {
                var task = tasksById[nodesById[tr.From].Task!];
                string? outcomeName = null;
                foreach (var oc in task.Outcomes)
                {
                    if (string.Equals(oc.Id, tr.Outcome, StringComparison.Ordinal))
                    {
                        outcomeName = oc.Name;
                        break;
                    }
                }
                vEdges.Add(new VEdge(gwId, tr.To, outcomeName ?? tr.Outcome ?? "", tr.Id, uncovered));
            }
            else
            {
                vEdges.Add(new VEdge(tr.From, tr.To, "", tr.Id, uncovered));
            }
        }

        return LayoutAndBuildPrepared(model, buc.Id, buc.Name, actorsById, defaultActor, vNodes, vEdges);
    }

    private static PreparedLayout LayoutAndBuildPrepared(
        BizSpecModel model,
        string diagramId,
        string diagramTitle,
        Dictionary<string, Actor> actorsById,
        string defaultActor,
        Dictionary<string, VNode> vNodes,
        List<VEdge> vEdges)
    {
        // 2. Order lanes according to actors.yaml definition order (only participating actors)
        var usedActors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var vn in vNodes.Values) usedActors.Add(vn.ActorId);
        var laneOrder = new List<string>();
        foreach (var a in model.Actors)
        {
            if (usedActors.Contains(a.Id)) laneOrder.Add(a.Id);
        }
        if (laneOrder.Count == 0) laneOrder.Add(defaultActor);

        // 3. Cycle removal DFS + longest-path DAG columns
        var dag = DirectedFlowLayout.ComputeColumns(
            vNodes.Keys,
            id => vNodes[id].Kind == "start",
            id => vNodes[id].Kind == "end",
            vEdges,
            e => e.From,
            e => e.To,
            e => e.TransitionId ?? e.To);
        foreach (var (id, col) in dag.Columns) vNodes[id].Col = col;

        // Place end nodes to the right of all incoming predecessors so merging end flows stay forward
        var vIncoming = new Dictionary<string, List<VEdge>>(StringComparer.Ordinal);
        foreach (var e in vEdges)
        {
            if (!vIncoming.TryGetValue(e.To, out var list)) vIncoming[e.To] = list = [];
            list.Add(e);
        }
        foreach (var vn in vNodes.Values)
        {
            if (vn.Kind != "end" || !vIncoming.TryGetValue(vn.Id, out var ins)) continue;
            var maxPredCol = vn.Col - 1;
            foreach (var e in ins)
            {
                var fc = vNodes[e.From].Col;
                if (fc > maxPredCol) maxPredCol = fc;
            }
            vn.Col = Math.Max(vn.Col, maxPredCol + 1);
        }

        // 4. Resolve (lane, col) collisions by assigning SubRow within the lane
        var nodesByLaneCol = new Dictionary<(string ActorId, int Col), List<VNode>>();
        var nodesByLane = new Dictionary<string, List<VNode>>(StringComparer.Ordinal);
        var maxCol = 0;
        foreach (var vn in vNodes.Values)
        {
            if (vn.Col > maxCol) maxCol = vn.Col;
            var key = (vn.ActorId, vn.Col);
            if (!nodesByLaneCol.TryGetValue(key, out var lcList)) nodesByLaneCol[key] = lcList = [];
            lcList.Add(vn);
            if (!nodesByLane.TryGetValue(vn.ActorId, out var lList)) nodesByLane[vn.ActorId] = lList = [];
            lList.Add(vn);
        }
        foreach (var list in nodesByLaneCol.Values)
        {
            list.Sort((a, b) =>
            {
                var c = (a.Kind == "end" ? 1 : 0).CompareTo(b.Kind == "end" ? 1 : 0);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a.Id, b.Id);
            });
            for (var i = 0; i < list.Count; i++) list[i].SubRow = i;
        }

        // 5. Compute column X centers dynamically from node widths
        var colWidths = new double[maxCol + 1];
        for (var c = 0; c <= maxCol; c++) colWidths[c] = 40;
        var colHasNode = new bool[maxCol + 1];
        foreach (var vn in vNodes.Values)
        {
            var reqW = Math.Max(vn.W, vn.Kind == "end" ? SvgHelper.EstimateTextWidth(vn.Label, 11.5) + 12 : 0);
            if (!colHasNode[vn.Col] || reqW > colWidths[vn.Col])
            {
                colWidths[vn.Col] = reqW;
                colHasNode[vn.Col] = true;
            }
        }

        const double headerW = 54;
        const double leftPad = 36;
        const double minColGap = 64;

        var colGaps = new double[maxCol + 1];
        for (var c = 0; c < maxCol; c++) colGaps[c] = minColGap;
        foreach (var e in vEdges)
        {
            if (string.IsNullOrEmpty(e.Label)) continue;
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            if (t.Col == f.Col + 1)
            {
                var labelW = SvgHelper.EstimateTextWidth(e.Label, 11.5) + 30;
                if (labelW > colGaps[f.Col]) colGaps[f.Col] = labelW;
            }
        }

        var (colCenterX, curX) = DirectedFlowLayout.ComputeColumnCenters(headerW + leftPad, colWidths, colGaps);
        var totalW = curX + 44;

        // 6. Identify backward vs forward edges
        var backwardEdges = new List<VEdge>();
        var forwardEdges = new List<VEdge>();
        foreach (var e in vEdges)
        {
            if (vNodes[e.To].Col <= vNodes[e.From].Col) backwardEdges.Add(e);
            else forwardEdges.Add(e);
        }

        const double trackSpacing = 26;
        const double topPadBase = 14;
        var topTracksHeight = backwardEdges.Count > 0 ? backwardEdges.Count * trackSpacing + 14 : 0;

        // 7. Compute lane Y coordinates
        const double lanePadTop = 26;
        const double lanePadBottom = 34;
        var laneTop = new Dictionary<string, double>(laneOrder.Count, StringComparer.Ordinal);
        var laneBottom = new Dictionary<string, double>(laneOrder.Count, StringComparer.Ordinal);
        var laneNodeTopOffset = new Dictionary<string, double>(laneOrder.Count, StringComparer.Ordinal);
        var laneRowHeight = new Dictionary<string, double>(laneOrder.Count, StringComparer.Ordinal);
        double curY = 2;

        for (var i = 0; i < laneOrder.Count; i++)
        {
            var actorId = laneOrder[i];
            var extraTop = i == 0 ? topTracksHeight : 0;
            var maxSubRow = 0;
            var maxNodeH = 60.0;
            if (nodesByLane.TryGetValue(actorId, out var laneNodes) && laneNodes.Count > 0)
            {
                maxNodeH = 0;
                foreach (var vn in laneNodes)
                {
                    if (vn.SubRow > maxSubRow) maxSubRow = vn.SubRow;
                    if (vn.H > maxNodeH) maxNodeH = vn.H;
                }
            }
            var rowH = Math.Max(96.0, maxNodeH + 34.0);
            var laneH = lanePadTop + extraTop + (maxSubRow + 1) * rowH + lanePadBottom;
            laneTop[actorId] = curY;
            laneBottom[actorId] = curY + laneH;
            laneNodeTopOffset[actorId] = lanePadTop + extraTop;
            laneRowHeight[actorId] = rowH;
            curY += laneH;
        }
        var totalH = curY + 4;

        foreach (var vn in vNodes.Values)
        {
            var rowH = laneRowHeight[vn.ActorId];
            vn.Cx = colCenterX[vn.Col];
            vn.Cy = laneTop[vn.ActorId] + laneNodeTopOffset[vn.ActorId] + vn.SubRow * rowH + rowH / 2.0;
        }

        // Pre-render static pool frame & lanes
        var frameSb = new StringBuilder();
        var poolY = laneTop[laneOrder[0]];
        var poolH = laneBottom[laneOrder[^1]] - poolY;
        frameSb.Append($"<rect class=\"pl\" x=\"1\" y=\"{SvgHelper.F(poolY)}\" width=\"{SvgHelper.F(totalW - 2)}\" height=\"{SvgHelper.F(poolH)}\"/>");
        frameSb.Append($"<line class=\"pl\" x1=\"27\" y1=\"{SvgHelper.F(poolY)}\" x2=\"27\" y2=\"{SvgHelper.F(poolY + poolH)}\"/>");
        frameSb.Append($"<line class=\"pl\" x1=\"{SvgHelper.F(headerW)}\" y1=\"{SvgHelper.F(poolY)}\" x2=\"{SvgHelper.F(headerW)}\" y2=\"{SvgHelper.F(poolY + poolH)}\"/>");
        frameSb.Append($"<text class=\"ll\" transform=\"translate(18,{SvgHelper.F(poolY + poolH / 2.0)}) rotate(-90)\" text-anchor=\"middle\">{SvgHelper.Esc(diagramTitle)}</text>");

        for (var i = 0; i < laneOrder.Count; i++)
        {
            var actorId = laneOrder[i];
            var y0 = laneTop[actorId];
            var y1 = laneBottom[actorId];
            if (i > 0)
            {
                frameSb.Append($"<line class=\"pl\" x1=\"27\" y1=\"{SvgHelper.F(y0)}\" x2=\"{SvgHelper.F(totalW - 1)}\" y2=\"{SvgHelper.F(y0)}\"/>");
            }
            var actorName = actorsById.TryGetValue(actorId, out var a) ? a.Name : actorId;
            frameSb.Append($"<text class=\"ll\" transform=\"translate(44,{SvgHelper.F((y0 + y1) / 2.0)}) rotate(-90)\" text-anchor=\"middle\">{SvgHelper.Esc(actorName)}</text>");
        }

        // Pre-route forward edges
        var forwardPairGroups = new Dictionary<(string From, string To), List<VEdge>>();
        foreach (var e in forwardEdges)
        {
            var key = (e.From, e.To);
            if (!forwardPairGroups.TryGetValue(key, out var list)) forwardPairGroups[key] = list = [];
            list.Add(e);
        }
        var rowBypassCount = new Dictionary<(string ActorId, int SubRow), int>();
        var routedForward = new List<RoutedEdge>(forwardEdges.Count);
        for (var idx = 0; idx < forwardEdges.Count; idx++)
        {
            var e = forwardEdges[idx];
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
                double maxObstacleH = 0;
                var hasObstacle = false;
                foreach (var n in vNodes.Values)
                {
                    if (n.Col > f.Col && n.Col < t.Col && Math.Abs(n.Cy - f.Cy) < Math.Max(f.H, n.H) / 2.0 + 4)
                    {
                        hasObstacle = true;
                        if (n.H > maxObstacleH) maxObstacleH = n.H;
                    }
                }
                if (hasObstacle)
                {
                    var key = (f.ActorId, f.SubRow);
                    var bIdx = rowBypassCount.GetValueOrDefault(key);
                    rowBypassCount[key] = bIdx + 1;
                    var maxH = Math.Max(Math.Max(f.H, t.H), maxObstacleH);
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

            routedForward.Add(new RoutedEdge(e, IsLoop: false, pts, lx, ly, idx));
        }

        // Pre-route backward edges in O(B)
        var backTargetTotal = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in backwardEdges) backTargetTotal[e.To] = backTargetTotal.GetValueOrDefault(e.To) + 1;
        var backTargetSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var routedBackward = new List<RoutedEdge>(backwardEdges.Count);
        for (var i = 0; i < backwardEdges.Count; i++)
        {
            var e = backwardEdges[i];
            var f = vNodes[e.From];
            var t = vNodes[e.To];
            var trackY = topPadBase + 10 + i * trackSpacing;

            var sameTargetCount = backTargetTotal[e.To];
            var sameTargetIdx = backTargetSeen.GetValueOrDefault(e.To);
            backTargetSeen[e.To] = sameTargetIdx + 1;
            var entryOffset = sameTargetCount > 1 ? (sameTargetIdx - (sameTargetCount - 1) / 2.0) * 26 : 0;

            var startX = f.Cx;
            var startY = f.Cy - f.H / 2.0;
            var endX = t.Cx + entryOffset;
            var endY = t.Cy - t.H / 2.0 - 2;
            var pts = new List<(double X, double Y)> { (startX, startY), (startX, trackY), (endX, trackY), (endX, endY) };
            routedBackward.Add(new RoutedEdge(e, IsLoop: true, pts, (startX + endX) / 2.0, trackY, i));
        }

        // Pre-render static nodes
        var nodesSb = new StringBuilder();
        foreach (var vn in vNodes.Values)
        {
            switch (vn.Kind)
            {
                case "start":
                    nodesSb.Append($"<circle class=\"fb\" cx=\"{SvgHelper.F(vn.Cx)}\" cy=\"{SvgHelper.F(vn.Cy)}\" r=\"11\"/>");
                    break;
                case "end":
                    nodesSb.Append($"<circle class=\"fe\" cx=\"{SvgHelper.F(vn.Cx)}\" cy=\"{SvgHelper.F(vn.Cy)}\" r=\"10\"/>");
                    if (vn.Terminate)
                    {
                        nodesSb.Append($"<circle class=\"fk\" cx=\"{SvgHelper.F(vn.Cx)}\" cy=\"{SvgHelper.F(vn.Cy)}\" r=\"5.5\"/>");
                    }
                    nodesSb.Append($"<text class=\"fs\" x=\"{SvgHelper.F(vn.Cx)}\" y=\"{SvgHelper.F(vn.Cy + 26)}\" text-anchor=\"middle\">{SvgHelper.Esc(vn.Label)}</text>");
                    break;
                case "xgw":
                    AppendGateway(nodesSb, vn.Cx, vn.Cy, isParallel: false);
                    break;
                case "fork":
                case "join":
                    AppendGateway(nodesSb, vn.Cx, vn.Cy, isParallel: true);
                    break;
                case "task":
                    AppendTask(nodesSb, vn);
                    break;
            }
        }

        return new PreparedLayout
        {
            DiagramId = diagramId,
            DiagramTitle = diagramTitle,
            TotalW = totalW,
            TotalH = totalH,
            StaticBody = frameSb.ToString(),
            StaticNodes = nodesSb.ToString(),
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

        var sb = new StringBuilder(layout.StaticBody.Length + layout.StaticNodes.Length + 512);
        string markerId, markerHiId, markerUncId;
        if (useSharedMarkers)
        {
            markerId = SvgHelper.SharedBpmnMarker;
            markerHiId = SvgHelper.SharedBpmnMarkerHi;
            markerUncId = SvgHelper.SharedBpmnMarkerUnc;
        }
        else
        {
            var suffix = string.IsNullOrEmpty(markerSuffix) ? "" : "__" + SvgHelper.SanitizeId(markerSuffix);
            markerId = $"fa-{SvgHelper.SanitizeId(layout.DiagramId)}{suffix}";
            markerHiId = markerId + "-hi";
            markerUncId = markerId + "-unc";
        }

        bool IsHighlighted(VEdge e)
        {
            if (highlightTransitions is null) return false;
            if (!string.IsNullOrEmpty(e.TransitionId)) return highlightTransitions.Contains(e.TransitionId);
            if (e.LinkedTransitionIds is { Count: > 0 })
            {
                foreach (var tid in e.LinkedTransitionIds)
                    if (highlightTransitions.Contains(tid)) return true;
            }
            return false;
        }

        bool HasHighlightScope(VEdge e) =>
            highlightTransitions is not null && (!string.IsNullOrEmpty(e.TransitionId) || e.LinkedTransitionIds is { Count: > 0 });

        (string EdgeClass, string Marker) ResolveEdgeStyle(string baseCls, VEdge e)
        {
            var highlighted = IsHighlighted(e);
            var cls = e.IsUncovered && !highlighted ? baseCls + " fl-uncovered" : baseCls;
            var mk = e.IsUncovered ? markerUncId : markerId;
            if (HasHighlightScope(e))
            {
                if (highlighted)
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

        sb.Append($"<svg class=\"diagram-svg\" viewBox=\"0 0 {SvgHelper.F(layout.TotalW)} {SvgHelper.F(layout.TotalH)}\" role=\"img\" aria-label=\"{SvgHelper.Esc(layout.DiagramTitle + " の業務フロー図（BPMN）")}\">");
        if (!useSharedMarkers)
        {
            sb.Append("<defs>");
            SvgHelper.AppendFilledArrowMarker(sb, markerId, "fa");
            SvgHelper.AppendFilledArrowMarker(sb, markerHiId, "fa-hi");
            SvgHelper.AppendFilledArrowMarker(sb, markerUncId, "fa-unc");
            sb.Append("</defs>");
        }

        sb.Append(layout.StaticBody);

        var labels = new List<string>();
        void RenderEdgeGroup(IReadOnlyList<RoutedEdge> edges, string baseCls, string labelBaseCls)
        {
            IEnumerable<RoutedEdge> ordered = highlightTransitions is null
                ? edges
                : edges.OrderBy(r => IsHighlighted(r.Edge) ? 1 : 0).ThenBy(r => r.TrackIndex);
            foreach (var r in ordered)
            {
                var (edgeClass, mk) = ResolveEdgeStyle(baseCls, r.Edge);
                var coverage = !string.IsNullOrEmpty(r.Edge.TransitionId)
                    ? (r.Edge.IsUncovered ? "uncovered" : "covered")
                    : (r.Edge.IsUncovered ? "uncovered" : null);
                sb.Append(SvgHelper.PolylinePath(r.Points, edgeClass, mk, r.Edge.TransitionId, coverage));
                if (!string.IsNullOrEmpty(r.Edge.Label))
                {
                    labels.Add(SvgHelper.LabelPill(r.LabelX, r.LabelY, r.Edge.Label, ResolveLabelClass(labelBaseCls, r.Edge), coverage));
                }
            }
        }

        RenderEdgeGroup(layout.ForwardEdges, "fl", "ft");
        RenderEdgeGroup(layout.BackwardEdges, "fl fl-loop", "ft ft-loop");

        sb.Append(layout.StaticNodes);
        foreach (var l in labels) sb.Append(l);
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void AppendTask(StringBuilder sb, VNode vn)
    {
        var x = vn.Cx - vn.W / 2.0;
        var y = vn.Cy - vn.H / 2.0;
        var hasLink = !string.IsNullOrEmpty(vn.LinkHash);
        if (hasLink)
        {
            var titleSuffix = vn.IsCallActivity ? " の独立プロセスを開く" : " のシステム詳細化を開く";
            sb.Append($"<g class=\"task-link\" data-nav=\"{SvgHelper.Esc(vn.LinkHash)}\" role=\"link\" tabindex=\"0\"><title>{SvgHelper.Esc(vn.Label + titleSuffix)}</title>");
        }
        var rectCls = hasLink ? "fb fb-linked" : "fb";
        var strokeAttr = vn.IsCallActivity ? " stroke-width=\"2.8\"" : "";
        sb.Append($"<rect class=\"{rectCls}\" x=\"{SvgHelper.F(x)}\" y=\"{SvgHelper.F(y)}\" width=\"{SvgHelper.F(vn.W)}\" height=\"{SvgHelper.F(vn.H)}\" rx=\"9\"{strokeAttr}/>");
        sb.Append($"<text class=\"fy\" x=\"{SvgHelper.F(x + 8)}\" y=\"{SvgHelper.F(y + 14)}\">{SvgHelper.Esc(vn.SubTag)}</text>");
        if (hasLink)
        {
            sb.Append($"<text class=\"link-ind\" x=\"{SvgHelper.F(x + vn.W - 9)}\" y=\"{SvgHelper.F(y + 14)}\" text-anchor=\"end\">詳細 ↗</text>");
        }
        var textAreaTop = y + 20.0;
        var textAreaCenterY = textAreaTop + (vn.H - 20.0) / 2.0;
        var baseY = textAreaCenterY - (vn.Lines.Count - 1) * 8.0 + 4.5;
        SvgHelper.AppendCenteredTextLines(sb, vn.Cx, baseY, 16, vn.Lines, "fn");
        if (vn.IsCallActivity)
        {
            var mx = vn.Cx - 6.0;
            var my = y + vn.H - 14.0;
            sb.Append($"<rect class=\"fb\" x=\"{SvgHelper.F(mx)}\" y=\"{SvgHelper.F(my)}\" width=\"12\" height=\"12\" rx=\"2\"/>");
            sb.Append($"<path class=\"fg\" d=\"M{SvgHelper.F(vn.Cx - 3.5)} {SvgHelper.F(my + 6)} L{SvgHelper.F(vn.Cx + 3.5)} {SvgHelper.F(my + 6)} M{SvgHelper.F(vn.Cx)} {SvgHelper.F(my + 2.5)} L{SvgHelper.F(vn.Cx)} {SvgHelper.F(my + 9.5)}\"/>");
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
}
