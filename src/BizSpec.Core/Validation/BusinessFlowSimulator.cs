using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed record BusinessFlowSimulationResult(
    IReadOnlyList<string> ExecutedTransitions,
    IReadOnlyList<string> EndNodes,
    IReadOnlyList<(string First, string Second)> CausalPairs,
    IReadOnlyList<string> Errors);

internal sealed class BusinessFlowGraph
{
    public Dictionary<string, BusinessNode> Nodes { get; }
    public Dictionary<string, BusinessTransition> Transitions { get; }
    public bool HasDuplicateIds { get; }
    public Dictionary<string, List<BusinessTransition>>? OutgoingByFork { get; }
    public Dictionary<string, List<BusinessTransition>>? IncomingByJoin { get; }

    private BusinessFlowGraph(
        Dictionary<string, BusinessNode> nodes,
        Dictionary<string, BusinessTransition> transitions,
        bool hasDuplicateIds,
        Dictionary<string, List<BusinessTransition>>? outgoingByFork,
        Dictionary<string, List<BusinessTransition>>? incomingByJoin)
    {
        Nodes = nodes;
        Transitions = transitions;
        HasDuplicateIds = hasDuplicateIds;
        OutgoingByFork = outgoingByFork;
        IncomingByJoin = incomingByJoin;
    }

    public (Func<string, string> Node, Func<BusinessTransition, string> Transition) Labels(
        IReadOnlyDictionary<string, BusinessTask> tasksById)
    {
        string NodeName(string nodeId)
        {
            if (!Nodes.TryGetValue(nodeId, out var n)) return nodeId;
            if (n.Kind == "task" && n.Task is not null && tasksById.TryGetValue(n.Task, out var t)) return t.Name;
            return n.Kind switch
            {
                "start" => "開始",
                "end" => string.IsNullOrWhiteSpace(n.Name) ? "終了" : n.Name!,
                "fork" => "並行分岐",
                "join" => "並行合流",
                _ => n.Name ?? n.Id,
            };
        }

        string TransitionLabel(BusinessTransition tr)
        {
            if (!string.IsNullOrWhiteSpace(tr.Outcome)
                && Nodes.TryGetValue(tr.From, out var fn)
                && fn.Kind == "task"
                && fn.Task is not null
                && tasksById.TryGetValue(fn.Task, out var task))
            {
                foreach (var oc in task.Outcomes)
                {
                    if (string.Equals(oc.Id, tr.Outcome, StringComparison.Ordinal))
                    {
                        return $"{task.Name}［{oc.Name}］→ {NodeName(tr.To)}";
                    }
                }
            }
            return $"{NodeName(tr.From)} → {NodeName(tr.To)}";
        }

        return (NodeName, TransitionLabel);
    }

    public HashSet<(string Task, string Outcome)> ExecutedOutcomes(ScenarioFlowAnalysis analysis)
    {
        var outcomes = new HashSet<(string, string)>();
        foreach (var id in analysis.ExecutedTransitions)
        {
            var transition = Transitions[id];
            if (!string.IsNullOrEmpty(transition.Outcome) && Nodes[transition.From] is { Kind: "task", Task: { } task })
                outcomes.Add((task, transition.Outcome));
        }
        return outcomes;
    }

    public static BusinessFlowGraph Build(BusinessUseCase useCase)
    {
        var nodes = useCase.Nodes.ToFirstById(n => n.Id);
        var transitions = useCase.Transitions.ToFirstById(t => t.Id);
        var hasDuplicateIds = nodes.Count != useCase.Nodes.Count || transitions.Count != useCase.Transitions.Count;
        return BuildFromMaps(nodes, transitions, hasDuplicateIds);
    }

    public static BusinessFlowGraph BuildFromMaps(
        Dictionary<string, BusinessNode> nodes,
        Dictionary<string, BusinessTransition> transitions,
        bool hasDuplicateIds)
    {
        Dictionary<string, List<BusinessTransition>>? outgoingByFork = null;
        Dictionary<string, List<BusinessTransition>>? incomingByJoin = null;

        var hasFork = false;
        var hasJoin = false;
        foreach (var n in nodes.Values)
        {
            if (n.Kind == "fork") hasFork = true;
            else if (n.Kind == "join") hasJoin = true;
        }

        if (hasFork || hasJoin)
        {
            if (hasFork) outgoingByFork = new Dictionary<string, List<BusinessTransition>>(StringComparer.Ordinal);
            if (hasJoin) incomingByJoin = new Dictionary<string, List<BusinessTransition>>(StringComparer.Ordinal);

            foreach (var tr in transitions.Values)
            {
                if (outgoingByFork is not null
                    && nodes.TryGetValue(tr.From, out var fn)
                    && fn.Kind == "fork")
                {
                    if (!outgoingByFork.TryGetValue(tr.From, out var list))
                    {
                        list = [];
                        outgoingByFork[tr.From] = list;
                    }
                    list.Add(tr);
                }
                if (incomingByJoin is not null
                    && nodes.TryGetValue(tr.To, out var tn)
                    && tn.Kind == "join")
                {
                    if (!incomingByJoin.TryGetValue(tr.To, out var list))
                    {
                        list = [];
                        incomingByJoin[tr.To] = list;
                    }
                    list.Add(tr);
                }
            }
        }

        return new BusinessFlowGraph(nodes, transitions, hasDuplicateIds, outgoingByFork, incomingByJoin);
    }
}

/// <summary>
/// ビジネスユースケースのシナリオ path を BPMN トークン意味論で実行し、
/// 並行分岐（fork）・並行合流（join）・停止終点（terminate）を含む経路の妥当性検証と因果的な連続2遷移ペアの抽出を行う。
/// </summary>
internal static class BusinessFlowSimulator
{
    private readonly record struct FlowToken(string? SourceTid, int Step = -1);

    public static BusinessFlowSimulationResult Simulate(
        BusinessScenario sc,
        BusinessFlowGraph graph,
        List<(int From, int To)>? causes = null,
        List<string>? enabled = null)
    {
        var nodes = graph.Nodes;
        var transitions = graph.Transitions;
        var errors = new List<string>();
        var causalPairs = new List<(string First, string Second)>(Math.Max(0, sc.Path.Count - 1));
        var executed = new List<string>(sc.Path.Count);
        var endNodes = new List<string>();

        if (sc.Path.Count == 0)
        {
            return new BusinessFlowSimulationResult(executed, endNodes, causalPairs, errors);
        }

        var nodeTokens = new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);
        Dictionary<string, Queue<FlowToken>>? forkEdgeTokens = graph.OutgoingByFork is not null
            ? new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal)
            : null;
        Dictionary<string, Queue<FlowToken>>? joinEdgeTokens = graph.IncomingByJoin is not null
            ? new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal)
            : null;

        static void EnqueueToken(Dictionary<string, Queue<FlowToken>> map, string key, FlowToken token)
        {
            if (!map.TryGetValue(key, out var q))
            {
                q = new Queue<FlowToken>();
                map[key] = q;
            }
            q.Enqueue(token);
        }

        var firstTr = transitions[sc.Path[0]];
        var firstFrom = firstTr.From;
        if (nodes.TryGetValue(firstFrom, out var firstNode))
        {
            if (firstNode.Kind != "start")
            {
                errors.Add($"path が始点から始まっていません（先頭節点: '{firstFrom}'）。");
            }

            // 最初の遷移元に応じた初期トークンを置いて後続の連続性検証を継続する
            var initialToken = new FlowToken(null);
            if (firstNode.Kind == "fork")
            {
                forkEdgeTokens ??= new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);
                if (graph.OutgoingByFork is not null
                    && graph.OutgoingByFork.TryGetValue(firstFrom, out var forkOuts)
                    && forkOuts.Count > 0)
                {
                    foreach (var outTr in forkOuts)
                    {
                        EnqueueToken(forkEdgeTokens, outTr.Id, initialToken);
                    }
                }
                else
                {
                    EnqueueToken(forkEdgeTokens, firstTr.Id, initialToken);
                }
            }
            else if (firstNode.Kind != "join")
            {
                EnqueueToken(nodeTokens, firstFrom, initialToken);
            }
        }

        var hadFiringError = false;
        string? terminatedEndId = null;
        List<string>? joinSourceTids = null;

        for (var i = 0; i < sc.Path.Count; i++)
        {
            var tr = transitions[sc.Path[i]];
            if (terminatedEndId is not null)
            {
                hadFiringError = true;
                errors.Add($"停止終点 '{terminatedEndId}' に到達したあとに遷移 '{tr.Id}' を実行できません。");
                continue;
            }

            var fromNode = nodes[tr.From];
            var toNode = nodes[tr.To];

            string? singleSourceTid = null;
            joinSourceTids?.Clear();
            var fired = false;

            if (fromNode.Kind == "fork")
            {
                if (forkEdgeTokens is not null && forkEdgeTokens.TryGetValue(tr.Id, out var q) && q.Count > 0)
                {
                    var tok = q.Dequeue();
                    singleSourceTid = tok.SourceTid;
                    if (tok.Step >= 0) causes?.Add((tok.Step, i));
                    fired = true;
                }
                else
                {
                    hadFiringError = true;
                    var prev = i > 0 ? transitions[sc.Path[i - 1]] : null;
                    errors.Add(prev is not null
                        ? $"path の遷移 '{prev.Id}' (→{prev.To}) と並行分岐遷移 '{tr.Id}' ({tr.From}→) が連続していません（並行分岐が未到達または実行済みです）。"
                        : $"並行分岐 '{fromNode.Id}' の遷移 '{tr.Id}' を実行できる状態ではありません。");
                }
            }
            else if (fromNode.Kind == "join")
            {
                List<BusinessTransition>? incoming = null;
                graph.IncomingByJoin?.TryGetValue(fromNode.Id, out incoming);
                if (incoming is null || incoming.Count == 0)
                {
                    hadFiringError = true;
                    errors.Add($"並行合流 '{fromNode.Id}' に入る遷移が定義されていないため、遷移 '{tr.Id}' を実行できません。");
                }
                else
                {
                    List<string>? missing = null;
                    foreach (var inTr in incoming)
                    {
                        if (joinEdgeTokens is null || !joinEdgeTokens.TryGetValue(inTr.Id, out var q) || q.Count == 0)
                        {
                            missing ??= [];
                            missing.Add(inTr.Id);
                        }
                    }

                    if (missing is null)
                    {
                        joinSourceTids ??= new List<string>(incoming.Count);
                        foreach (var inTr in incoming)
                        {
                            var tok = joinEdgeTokens![inTr.Id].Dequeue();
                            if (tok.SourceTid is not null) joinSourceTids.Add(tok.SourceTid);
                            if (tok.Step >= 0) causes?.Add((tok.Step, i));
                        }
                        fired = true;
                    }
                    else
                    {
                        hadFiringError = true;
                        errors.Add($"並行合流 '{fromNode.Id}' の入力遷移 '{string.Join("', '", missing)}' が完了していないため、遷移 '{tr.Id}' を実行できません。");
                    }
                }
            }
            else
            {
                if (nodeTokens.TryGetValue(fromNode.Id, out var q) && q.Count > 0)
                {
                    var tok = q.Dequeue();
                    singleSourceTid = tok.SourceTid;
                    if (tok.Step >= 0) causes?.Add((tok.Step, i));
                    fired = true;
                }
                else
                {
                    hadFiringError = true;
                    var prev = i > 0 ? transitions[sc.Path[i - 1]] : null;
                    errors.Add(prev is not null
                        ? $"path の遷移 '{prev.Id}' (→{prev.To}) と '{tr.Id}' ({tr.From}→) が連続していません。"
                        : $"遷移 '{tr.Id}' の遷移元 '{tr.From}' に到達していません。");
                }
            }

            if (!fired) continue;
            executed.Add(tr.Id);
            if (toNode.Kind == "end")
            {
                endNodes.Add(toNode.Id);
                if (toNode.Terminate) terminatedEndId = toNode.Id;
            }

            if (singleSourceTid is not null)
            {
                causalPairs.Add((singleSourceTid, tr.Id));
            }
            else if (joinSourceTids is { Count: > 0 })
            {
                foreach (var srcTid in joinSourceTids)
                {
                    causalPairs.Add((srcTid, tr.Id));
                }
            }

            var outToken = new FlowToken(tr.Id, i);
            if (toNode.Kind == "fork")
            {
                if (graph.OutgoingByFork is not null && graph.OutgoingByFork.TryGetValue(toNode.Id, out var forkOuts))
                {
                    forkEdgeTokens ??= new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);
                    foreach (var outTr in forkOuts)
                    {
                        EnqueueToken(forkEdgeTokens, outTr.Id, outToken);
                    }
                }
            }
            else if (toNode.Kind == "join")
            {
                joinEdgeTokens ??= new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);
                EnqueueToken(joinEdgeTokens, tr.Id, outToken);
            }
            else
            {
                EnqueueToken(nodeTokens, toNode.Id, outToken);
            }
        }

        // 経路候補の探索では、未完了の枝を含む途中の実行状態から次の遷移を選ぶ。
        if (enabled is not null && !hadFiringError && terminatedEndId is null)
        {
            foreach (var tr in transitions.Values)
            {
                var canFire = nodes[tr.From].Kind switch
                {
                    "fork" => forkEdgeTokens?.GetValueOrDefault(tr.Id)?.Count > 0,
                    "join" => graph.IncomingByJoin![tr.From].All(t => joinEdgeTokens?.GetValueOrDefault(t.Id)?.Count > 0),
                    _ => nodeTokens.GetValueOrDefault(tr.From)?.Count > 0,
                };
                if (canFire) enabled.Add(tr.Id);
            }
        }

        var lastTo = transitions[sc.Path[^1]].To;
        if (nodes.TryGetValue(lastTo, out var lastNode) && lastNode.Kind != "end")
        {
            errors.Add($"path が終点で終わっていません（終端節点: '{lastTo}'）。");
        }

        // 停止終点（terminate: true）へ到達した場合は、他の並行枝の残トークンを打ち切って正常終了とする（ADR-65）
        if (!hadFiringError && terminatedEndId is null)
        {
            if (forkEdgeTokens is not null)
            {
                var unconsumedForkEdges = CollectNonEmptyKeys(forkEdgeTokens);
                if (unconsumedForkEdges is not null)
                {
                    errors.Add($"並行分岐の遷移 '{string.Join("', '", unconsumedForkEdges)}' が未実行のままシナリオが終了しています。");
                }
            }

            List<string>? unconsumedNodes = null;
            foreach (var (key, q) in nodeTokens)
            {
                if (q.Count > 0 && nodes.TryGetValue(key, out var n) && n.Kind != "end")
                {
                    unconsumedNodes ??= [];
                    unconsumedNodes.Add(key);
                }
            }
            if (unconsumedNodes is not null)
            {
                unconsumedNodes.Sort(StringComparer.Ordinal);
                errors.Add($"節点 '{string.Join("', '", unconsumedNodes)}' が未完了のままシナリオが終了しています。");
            }

            if (joinEdgeTokens is not null)
            {
                var waitingJoinEdges = CollectNonEmptyKeys(joinEdgeTokens);
                if (waitingJoinEdges is not null)
                {
                    errors.Add($"並行合流で待機中の遷移 '{string.Join("', '", waitingJoinEdges)}' が未完了のままシナリオが終了しています。");
                }
            }
        }

        return new BusinessFlowSimulationResult(executed, endNodes, causalPairs, errors);
    }

    private static List<string>? CollectNonEmptyKeys(Dictionary<string, Queue<FlowToken>> map)
    {
        List<string>? list = null;
        foreach (var (key, q) in map)
        {
            if (q.Count > 0)
            {
                list ??= [];
                list.Add(key);
            }
        }
        list?.Sort(StringComparer.Ordinal);
        return list;
    }
}
