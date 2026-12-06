using System.Collections.Immutable;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed record BusinessFlowSimulationResult(
    IReadOnlyList<string> ExecutedTransitions,
    IReadOnlyList<string> EndNodes,
    IReadOnlyList<(string First, string Second)> CausalPairs,
    IReadOnlySet<(string WriterTaskId, string ReaderTaskId)>? CausalTaskPairs,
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
/// 並行分岐（fork）・並行合流（join）を含む経路の妥当性検証と因果的な連続2遷移ペア・因果的タスク順序ペアの抽出を行う。
/// </summary>
internal static class BusinessFlowSimulator
{
    private readonly record struct FlowToken(string? SourceTid, ImmutableHashSet<string>? PrecedingTasks);

    private static readonly ImmutableHashSet<string> EmptyTasks =
        ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    public static BusinessFlowSimulationResult Simulate(
        BusinessScenario sc,
        BusinessFlowGraph graph,
        bool computeCausalTaskPairs = false)
    {
        var nodes = graph.Nodes;
        var transitions = graph.Transitions;
        var errors = new List<string>();
        var causalPairs = new List<(string First, string Second)>(Math.Max(0, sc.Path.Count - 1));
        var causalTaskPairs = computeCausalTaskPairs ? new HashSet<(string WriterTaskId, string ReaderTaskId)>() : null;
        var executed = new List<string>(sc.Path.Count);
        var endNodes = new List<string>();

        if (sc.Path.Count == 0)
        {
            return new BusinessFlowSimulationResult(executed, endNodes, causalPairs, causalTaskPairs, errors);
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
            var initialToken = new FlowToken(null, computeCausalTaskPairs ? EmptyTasks : null);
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
        List<string>? joinSourceTids = null;

        for (var i = 0; i < sc.Path.Count; i++)
        {
            var tr = transitions[sc.Path[i]];
            var fromNode = nodes[tr.From];
            var toNode = nodes[tr.To];

            string? singleSourceTid = null;
            joinSourceTids?.Clear();
            ImmutableHashSet<string>? precedingTasks = computeCausalTaskPairs ? EmptyTasks : null;
            var fired = false;

            if (fromNode.Kind == "fork")
            {
                if (forkEdgeTokens is not null && forkEdgeTokens.TryGetValue(tr.Id, out var q) && q.Count > 0)
                {
                    var tok = q.Dequeue();
                    singleSourceTid = tok.SourceTid;
                    precedingTasks = tok.PrecedingTasks;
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
                        ImmutableHashSet<string>.Builder? builder = computeCausalTaskPairs
                            ? ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal)
                            : null;
                        foreach (var inTr in incoming)
                        {
                            var tok = joinEdgeTokens![inTr.Id].Dequeue();
                            if (tok.SourceTid is not null) joinSourceTids.Add(tok.SourceTid);
                            if (builder is not null && tok.PrecedingTasks is not null)
                                builder.UnionWith(tok.PrecedingTasks);
                        }
                        if (builder is not null) precedingTasks = builder.ToImmutable();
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
                    precedingTasks = tok.PrecedingTasks;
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
            if (toNode.Kind == "end") endNodes.Add(toNode.Id);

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

            if (computeCausalTaskPairs)
            {
                if (fromNode.Kind == "task" && !string.IsNullOrEmpty(fromNode.Task))
                {
                    precedingTasks = (precedingTasks ?? EmptyTasks).Add(fromNode.Task);
                }
                if (toNode.Kind == "task" && !string.IsNullOrEmpty(toNode.Task) && precedingTasks is { Count: > 0 })
                {
                    foreach (var writerTaskId in precedingTasks)
                    {
                        if (!string.Equals(writerTaskId, toNode.Task, StringComparison.Ordinal))
                        {
                            causalTaskPairs!.Add((writerTaskId, toNode.Task));
                        }
                    }
                }
            }

            var outToken = new FlowToken(tr.Id, precedingTasks);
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

        var lastTo = transitions[sc.Path[^1]].To;
        if (nodes.TryGetValue(lastTo, out var lastNode) && lastNode.Kind != "end")
        {
            errors.Add($"path が終点で終わっていません（終端節点: '{lastTo}'）。");
        }

        if (!hadFiringError)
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

        return new BusinessFlowSimulationResult(executed, endNodes, causalPairs, causalTaskPairs, errors);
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
