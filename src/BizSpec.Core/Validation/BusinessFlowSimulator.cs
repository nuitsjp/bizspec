using System.Collections.Immutable;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed record BusinessFlowSimulationResult(
    IReadOnlyList<string> ExecutedTransitions,
    IReadOnlyList<string> EndNodes,
    IReadOnlyList<(string First, string Second)> CausalPairs,
    IReadOnlySet<(string WriterTaskId, string ReaderTaskId)> CausalTaskPairs,
    IReadOnlyList<string> Errors);

/// <summary>
/// ビジネスユースケースのシナリオ path を BPMN トークン意味論で実行し、
/// 並行分岐（fork）・並行合流（join）を含む経路の妥当性検証と因果的な連続2遷移ペア・因果的タスク順序ペアの抽出を行う。
/// </summary>
internal static class BusinessFlowSimulator
{
    private sealed record FlowToken(string? SourceTid, ImmutableHashSet<string> PrecedingTasks);

    private static readonly ImmutableHashSet<string> EmptyTasks =
        ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    public static BusinessFlowSimulationResult Simulate(
        BusinessUseCase buc,
        BusinessScenario sc,
        IReadOnlyDictionary<string, BusinessNode> nodes,
        IReadOnlyDictionary<string, BusinessTransition> transitions)
    {
        var errors = new List<string>();
        var causalPairs = new List<(string First, string Second)>();
        var causalTaskPairs = new HashSet<(string WriterTaskId, string ReaderTaskId)>();
        var executed = new List<string>();
        var endNodes = new List<string>();

        if (sc.Path.Count == 0)
        {
            return new BusinessFlowSimulationResult(executed, endNodes, causalPairs, causalTaskPairs, errors);
        }

        var outgoingByNode = transitions.Values
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var incomingByNode = transitions.Values
            .GroupBy(t => t.To, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var nodeTokens = new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);
        var forkEdgeTokens = new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);
        var joinEdgeTokens = new Dictionary<string, Queue<FlowToken>>(StringComparer.Ordinal);

        void EnqueueNodeToken(string nodeId, FlowToken token)
        {
            if (!nodeTokens.TryGetValue(nodeId, out var q))
            {
                q = new Queue<FlowToken>();
                nodeTokens[nodeId] = q;
            }
            q.Enqueue(token);
        }

        void EnqueueForkToken(string edgeId, FlowToken token)
        {
            if (!forkEdgeTokens.TryGetValue(edgeId, out var q))
            {
                q = new Queue<FlowToken>();
                forkEdgeTokens[edgeId] = q;
            }
            q.Enqueue(token);
        }

        void EnqueueJoinToken(string inEdgeId, FlowToken token)
        {
            if (!joinEdgeTokens.TryGetValue(inEdgeId, out var q))
            {
                q = new Queue<FlowToken>();
                joinEdgeTokens[inEdgeId] = q;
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
            var initialToken = new FlowToken(null, EmptyTasks);
            if (firstNode.Kind == "fork")
            {
                if (outgoingByNode.TryGetValue(firstFrom, out var forkOuts) && forkOuts.Count > 0)
                {
                    foreach (var outTr in forkOuts)
                    {
                        EnqueueForkToken(outTr.Id, initialToken);
                    }
                }
                else
                {
                    EnqueueForkToken(firstTr.Id, initialToken);
                }
            }
            else if (firstNode.Kind != "join")
            {
                EnqueueNodeToken(firstFrom, initialToken);
            }
        }

        var hadFiringError = false;
        for (var i = 0; i < sc.Path.Count; i++)
        {
            var tr = transitions[sc.Path[i]];
            if (!nodes.TryGetValue(tr.From, out var fromNode) || !nodes.TryGetValue(tr.To, out var toNode))
            {
                hadFiringError = true;
                continue;
            }

            var sourceTids = new List<string>();
            var precedingTasks = EmptyTasks;
            var fired = false;

            if (fromNode.Kind == "fork")
            {
                if (forkEdgeTokens.TryGetValue(tr.Id, out var q) && q.Count > 0)
                {
                    var tok = q.Dequeue();
                    if (tok.SourceTid is not null) sourceTids.Add(tok.SourceTid);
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
                var incoming = incomingByNode.TryGetValue(fromNode.Id, out var ins) ? ins : [];
                if (incoming.Count == 0)
                {
                    hadFiringError = true;
                    errors.Add($"並行合流 '{fromNode.Id}' に入る遷移が定義されていないため、遷移 '{tr.Id}' を実行できません。");
                }
                else
                {
                    var missing = incoming
                        .Where(inTr => !joinEdgeTokens.TryGetValue(inTr.Id, out var q) || q.Count == 0)
                        .Select(inTr => inTr.Id)
                        .ToList();

                    if (missing.Count == 0)
                    {
                        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
                        foreach (var inTr in incoming)
                        {
                            var tok = joinEdgeTokens[inTr.Id].Dequeue();
                            if (tok.SourceTid is not null) sourceTids.Add(tok.SourceTid);
                            builder.UnionWith(tok.PrecedingTasks);
                        }
                        precedingTasks = builder.ToImmutable();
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
                    if (tok.SourceTid is not null) sourceTids.Add(tok.SourceTid);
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

            foreach (var srcTid in sourceTids)
            {
                causalPairs.Add((srcTid, tr.Id));
            }

            if (fromNode.Kind == "task" && !string.IsNullOrEmpty(fromNode.Task))
            {
                precedingTasks = precedingTasks.Add(fromNode.Task);
            }
            if (toNode.Kind == "task" && !string.IsNullOrEmpty(toNode.Task))
            {
                foreach (var writerTaskId in precedingTasks)
                {
                    if (!string.Equals(writerTaskId, toNode.Task, StringComparison.Ordinal))
                    {
                        causalTaskPairs.Add((writerTaskId, toNode.Task));
                    }
                }
            }

            var outToken = new FlowToken(tr.Id, precedingTasks);
            if (toNode.Kind == "fork")
            {
                if (outgoingByNode.TryGetValue(toNode.Id, out var forkOuts))
                {
                    foreach (var outTr in forkOuts)
                    {
                        EnqueueForkToken(outTr.Id, outToken);
                    }
                }
            }
            else if (toNode.Kind == "join")
            {
                EnqueueJoinToken(tr.Id, outToken);
            }
            else
            {
                EnqueueNodeToken(toNode.Id, outToken);
            }
        }

        var lastTo = transitions[sc.Path[^1]].To;
        if (nodes.TryGetValue(lastTo, out var lastNode) && lastNode.Kind != "end")
        {
            errors.Add($"path が終点で終わっていません（終端節点: '{lastTo}'）。");
        }

        if (!hadFiringError)
        {
            var unconsumedForkEdges = forkEdgeTokens
                .Where(kv => kv.Value.Count > 0)
                .Select(kv => kv.Key)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
            if (unconsumedForkEdges.Count > 0)
            {
                errors.Add($"並行分岐の遷移 '{string.Join("', '", unconsumedForkEdges)}' が未実行のままシナリオが終了しています。");
            }

            var unconsumedNodes = nodeTokens
                .Where(kv => kv.Value.Count > 0 && nodes.TryGetValue(kv.Key, out var n) && n.Kind != "end")
                .Select(kv => kv.Key)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
            if (unconsumedNodes.Count > 0)
            {
                errors.Add($"節点 '{string.Join("', '", unconsumedNodes)}' が未完了のままシナリオが終了しています。");
            }

            var waitingJoinEdges = joinEdgeTokens
                .Where(kv => kv.Value.Count > 0)
                .Select(kv => kv.Key)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
            if (waitingJoinEdges.Count > 0)
            {
                errors.Add($"並行合流で待機中の遷移 '{string.Join("', '", waitingJoinEdges)}' が未完了のままシナリオが終了しています。");
            }
        }

        return new BusinessFlowSimulationResult(executed, endNodes, causalPairs, causalTaskPairs, errors);
    }
}
