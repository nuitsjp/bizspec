using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    // サービス処理とマニュアル作業で共通の節点と遷移を一度だけ組み立てる。
    private static (ServiceFlowGraph Graph, HashSet<string> EndOutcomes) ValidateServiceGraph(
        IReadOnlyList<ServiceNode> nodeList,
        IReadOnlyList<ServiceTransition> transitionList,
        IReadOnlySet<string> validOutcomes,
        string sourceFile,
        bool manual,
        List<Diagnostic> diagnostics)
    {
        var nodes = new Dictionary<string, ServiceNode>(nodeList.Count, StringComparer.Ordinal);
        var endOutcomes = new HashSet<string>(StringComparer.Ordinal);
        var startCount = 0;
        var endCount = 0;

        foreach (var node in nodeList)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                Error(diagnostics, sourceFile, "nodes", "節点 ID は空にできません。");
                continue;
            }
            if (!nodes.TryAdd(node.Id, node))
            {
                Error(diagnostics, sourceFile, $"node:{node.Id}", $"節点 ID '{node.Id}' が重複しています。");
                continue;
            }
            if (!ValidServiceNodeKinds.Contains(node.Kind))
            {
                Error(diagnostics, sourceFile, $"node:{node.Id}",
                    $"処理節点種別 '{node.Kind}' は無効です（start / end / action / decision / merge）。");
                continue;
            }

            switch (node.Kind)
            {
                case "start":
                    startCount++;
                    break;
                case "end":
                    endCount++;
                    if (string.IsNullOrWhiteSpace(node.Outcome) || !validOutcomes.Contains(node.Outcome))
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"終了節点の outcome '{node.Outcome}' が作業結果に存在しません。");
                    }
                    else if (!endOutcomes.Add(node.Outcome) && manual)
                    {
                        Error(diagnostics, sourceFile, $"process.node:{node.Id}",
                            $"作業結果 '{node.Outcome}' に対応する終了節点が重複しています（作業結果と終了節点は 1 対 1 である必要があります）。");
                    }
                    break;
                case "action":
                    if (string.IsNullOrWhiteSpace(node.Name))
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            "処理節点（action）には name が必要です。");
                    }
                    if (string.IsNullOrWhiteSpace(node.Description))
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            "処理節点（action）には description が必要です。");
                    }
                    break;
            }
        }

        if (startCount != 1)
        {
            Error(diagnostics, sourceFile, "nodes", $"始点（start）はちょうど 1 個必要です（現在 {startCount} 個）。");
        }
        if (endCount == 0)
        {
            Error(diagnostics, sourceFile, "nodes", "終点（end）は 1 個以上必要です。");
        }

        var transitions = new Dictionary<string, ServiceTransition>(transitionList.Count, StringComparer.Ordinal);
        var outgoing = new Dictionary<string, List<ServiceTransition>>(StringComparer.Ordinal);
        var incoming = new Dictionary<string, List<ServiceTransition>>(StringComparer.Ordinal);

        foreach (var transition in transitionList)
        {
            if (string.IsNullOrWhiteSpace(transition.Id))
            {
                Error(diagnostics, sourceFile, "transitions", "処理遷移 ID は空にできません。");
                continue;
            }
            if (!transitions.TryAdd(transition.Id, transition))
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    $"処理遷移 ID '{transition.Id}' が重複しています。");
                continue;
            }
            if (!nodes.TryGetValue(transition.From, out var fromNode))
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    $"未定義の遷移元節点 '{transition.From}' を参照しています。");
                continue;
            }
            if (!nodes.TryGetValue(transition.To, out var toNode))
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    $"未定義の遷移先節点 '{transition.To}' を参照しています。");
                continue;
            }

            if (!outgoing.TryGetValue(transition.From, out var outList))
            {
                outList = [];
                outgoing[transition.From] = outList;
            }
            outList.Add(transition);
            if (!incoming.TryGetValue(transition.To, out var inList))
            {
                inList = [];
                incoming[transition.To] = inList;
            }
            inList.Add(transition);

            if (toNode.Kind == "start")
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    "始点（start）へ入る遷移は禁止されています。");
            }
            if (fromNode.Kind == "end")
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    "終点（end）から出る遷移は禁止されています。");
            }
            if (fromNode.Kind == "decision" && string.IsNullOrWhiteSpace(transition.Guard))
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    $"分岐節点 '{fromNode.Id}' から出る遷移には guard が必要です。");
            }
            if (fromNode.Kind != "decision" && !string.IsNullOrWhiteSpace(transition.Guard))
            {
                Error(diagnostics, sourceFile, $"transition:{transition.Id}",
                    $"分岐以外の節点 '{fromNode.Id}' から出る遷移に guard は指定できません。");
            }
        }

        foreach (var node in nodes.Values)
        {
            var inCount = incoming.GetValueOrDefault(node.Id)?.Count ?? 0;
            var outCount = outgoing.GetValueOrDefault(node.Id)?.Count ?? 0;
            switch (node.Kind)
            {
                case "start":
                    if (outCount != 1)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"始点 '{node.Id}' から出る遷移はちょうど 1 本必要です（現在 {outCount} 本）。");
                    }
                    break;
                case "end":
                    if (inCount < 1)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"終点 '{node.Id}' には入る遷移が必要です。");
                    }
                    break;
                case "action":
                    if (inCount < 1)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"処理節点 '{node.Id}' には入る遷移が必要です。");
                    }
                    if (outCount != 1)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"処理節点 '{node.Id}' から出る遷移はちょうど 1 本必要です（現在 {outCount} 本）。分岐には decision 節点を使用してください。");
                    }
                    break;
                case "decision":
                    if (inCount < 1)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"分岐節点 '{node.Id}' には入る遷移が必要です。");
                    }
                    if (outCount < 2)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"分岐節点 '{node.Id}' から出る遷移は 2 本以上必要です。");
                    }
                    break;
                case "merge":
                    if (inCount < 2)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"合流節点 '{node.Id}' に入る遷移は 2 本以上必要です。");
                    }
                    if (outCount != 1)
                    {
                        Error(diagnostics, sourceFile, $"node:{node.Id}",
                            $"合流節点 '{node.Id}' から出る遷移はちょうど 1 本必要です（現在 {outCount} 本）。");
                    }
                    break;
            }
        }

        string? singleStartId = startCount == 1
            ? nodes.Values.FirstOrDefault(node => node.Kind == "start")?.Id
            : null;
        if (singleStartId is not null)
        {
            var reachable = ComputeReachableNodes(singleStartId, transitions.Values
                .Where(transition => nodes.ContainsKey(transition.From) && nodes.ContainsKey(transition.To))
                .Select(transition => (transition.From, transition.To)));
            foreach (var node in nodes.Values)
            {
                if (!reachable.Contains(node.Id))
                {
                    Error(diagnostics, sourceFile, $"node:{node.Id}",
                        $"節点 '{node.Id}' は始点から到達できません。");
                }
            }
        }

        var hasDuplicateIds = nodes.Count != nodeList.Count || transitions.Count != transitionList.Count;
        return (new ServiceFlowGraph(nodes, transitions, hasDuplicateIds), endOutcomes);
    }

    private static void ValidateProcess(
        BusinessTask task,
        SystemTests? suite,
        HashSet<string> outcomeIds,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        var service = suite?.UseCase;
        var manual = service is null;
        var file = service?.SourceFile ?? task.SourceFile;
        var scenarios = service?.Scenarios ?? task.Process!.Scenarios;
        var exclusions = service?.ExcludedPairs ?? task.Process!.ExcludedPairs;
        var (graph, endOutcomes) = ValidateServiceGraph(
            service?.Nodes ?? task.Process!.Nodes,
            service?.Transitions ?? task.Process!.Transitions,
            outcomeIds, file, manual, diagnostics);
        if (service is null) context.RegisterManualProcessGraph(task, graph);
        else context.RegisterServiceGraph(service, graph);

        foreach (var outcome in task.Outcomes)
        {
            if (string.IsNullOrWhiteSpace(outcome.Id) || endOutcomes.Contains(outcome.Id)) continue;
            if (manual)
                Error(diagnostics, file, "process.nodes",
                    $"作業結果 '{outcome.Id}'（{outcome.Name}）に対応する終了節点（end）が処理手順にありません。");
            else
                Error(diagnostics, file, "nodes",
                    $"詳細化先作業 '{task.Id}' の作業結果 '{outcome.Id}' に対応する終了節点がありません。");
        }

        var prefix = manual ? "process." : "";
        var scenarioIds = new HashSet<string>(scenarios.Count, StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string First, string Second)>();
        foreach (var scenario in scenarios)
        {
            if (!ValidateScenarioHeader(file, scenario.Id, scenario.Name, scenarioIds, diagnostics, prefix)) continue;
            if (!outcomeIds.Contains(scenario.Outcome))
                Error(diagnostics, file, $"{prefix}scenario:{scenario.Id}",
                    $"シナリオの outcome '{scenario.Outcome}' が作業 '{task.Id}' の作業結果に存在しません。");

            var analysis = ScenarioFlowAnalyzer.AnalyzeService(graph, scenario, suppressDuplicateGraphError: graph.HasDuplicateIds);
            if (!graph.HasDuplicateIds) context.CacheSystemScenarioAnalysis(scenario, analysis);
            if (analysis.Errors.Count == 0) coveredPairs.UnionWith(analysis.CausalPairs);
            foreach (var error in analysis.Errors)
                Error(diagnostics, file, $"{prefix}scenario:{scenario.Id}", error);
            ValidateSystemScenarioRules(file, scenario, task, analysis.Errors.Count == 0, confirmedDecisionRules, diagnostics, prefix);
        }

        if (exclusions.Count == 0) return;
        var labels = graph.Labels(task);
        ValidateExcludedPairs(
            file, exclusions,
            id => graph.Transitions.TryGetValue(id, out var transition) ? (transition.From, transition.To) : null,
            coveredPairs, diagnostics,
            resolveTransitionLabel: id => labels.Transition(graph.Transitions[id]),
            targetRoute: suite?.SpecRoute ?? $"/business/tasks/{task.Id}",
            targetLabel: service is null ? $"作業「{task.Name}」" : $"システムユースケース「{service.Name}」",
            targetAnchor: "sec-coverage",
            prefix: prefix);
    }
}
