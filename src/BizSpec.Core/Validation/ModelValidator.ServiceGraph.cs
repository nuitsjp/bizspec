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
                    else
                    {
                        endOutcomes.Add(node.Outcome);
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

    private static void ValidateManualProcess(
        BusinessTask task,
        ManualProcess process,
        HashSet<string> outcomeIds,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        if (task.Kind != "manual")
        {
            Error(diagnostics, task.SourceFile, "process",
                "処理手順（process）は manual 作業にだけ指定できます。");
            return;
        }

        var (graph, _) = ValidateServiceGraph(
            process.Nodes,
            process.Transitions,
            outcomeIds,
            task.SourceFile,
            diagnostics);
        var nodes = graph.Nodes;
        var transitions = graph.Transitions;
        context.RegisterManualProcessGraph(task, graph);

        // Manual processes additionally require a one-to-one mapping from task outcomes to end nodes.
        var endOutcomes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes.Values.Where(node => node.Kind == "end"))
        {
            if (string.IsNullOrWhiteSpace(node.Outcome) || !outcomeIds.Contains(node.Outcome)) continue;
            if (!endOutcomes.Add(node.Outcome))
            {
                Error(diagnostics, task.SourceFile, $"process.node:{node.Id}",
                    $"作業結果 '{node.Outcome}' に対応する終了節点が重複しています（作業結果と終了節点は 1 対 1 である必要があります）。");
            }
        }
        foreach (var outcome in task.Outcomes)
        {
            if (!string.IsNullOrWhiteSpace(outcome.Id) && !endOutcomes.Contains(outcome.Id))
            {
                Error(diagnostics, task.SourceFile, "process.nodes",
                    $"作業結果 '{outcome.Id}'（{outcome.Name}）に対応する終了節点（end）が処理手順にありません。");
            }
        }

        var seenExPairs = new HashSet<(string, string)>();
        var coveredPairs = new HashSet<(string, string)>();
        foreach (var excluded in process.ExcludedPairs)
        {
            if (string.IsNullOrWhiteSpace(excluded.Reason))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs",
                    "excluded_pairs には除外理由（reason）が必要です。");
            }
            if (!transitions.TryGetValue(excluded.First, out var first))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs",
                    $"未定義の処理遷移 '{excluded.First}' を指定しています。");
                continue;
            }
            if (!transitions.TryGetValue(excluded.Second, out var second))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs",
                    $"未定義の処理遷移 '{excluded.Second}' を指定しています。");
                continue;
            }
            if (!string.Equals(first.To, second.From, StringComparison.Ordinal))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs",
                    $"処理遷移 '{excluded.First}' と '{excluded.Second}' は連続していません。");
            }
            if (!seenExPairs.Add((excluded.First, excluded.Second)))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs",
                    $"除外ペア ({excluded.First}, {excluded.Second}) が重複しています。");
            }
        }

        var scenarioIds = new HashSet<string>(StringComparer.Ordinal);
        var rulesById = task.DecisionTable?.Rules.ToFirstById(rule => rule.Id);
        foreach (var scenario in process.Scenarios)
        {
            if (string.IsNullOrWhiteSpace(scenario.Id) || !scenarioIds.Add(scenario.Id))
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}",
                    $"シナリオ ID '{scenario.Id}' が空または重複しています。");
            }
            if (string.IsNullOrWhiteSpace(scenario.Name))
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}",
                    "シナリオ名（name）は空にできません。");
            }
            if (string.IsNullOrWhiteSpace(scenario.Outcome) || !outcomeIds.Contains(scenario.Outcome))
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}",
                    $"未定義の作業結果 '{scenario.Outcome}' を指定しています。");
            }

            var analysis = context.AnalyzeManualScenario(
                task,
                scenario,
                suppressDuplicateGraphError: graph.HasDuplicateIds);
            foreach (var error in analysis.Errors)
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}", error);
            }
            if (analysis.Errors.Count == 0)
            {
                foreach (var pair in analysis.CausalPairs)
                {
                    coveredPairs.Add(pair);
                }
            }

            if (scenario.Rules.Count == 0) continue;
            if (rulesById is null)
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}.rules",
                    "作業に判断規則（decision_table）が定義されていません。");
                continue;
            }

            var seenRuleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ruleId in scenario.Rules)
            {
                if (!seenRuleIds.Add(ruleId))
                {
                    Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}.rules",
                        $"判断規則 ID '{ruleId}' が重複しています。");
                    continue;
                }
                if (!rulesById.TryGetValue(ruleId, out var rule))
                {
                    Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}.rules",
                        $"未定義の判断規則 '{ruleId}' を指定しています。");
                    continue;
                }
                if (!string.Equals(rule.Outcome, scenario.Outcome, StringComparison.Ordinal))
                {
                    Error(diagnostics, task.SourceFile, $"process.scenario:{scenario.Id}.rules",
                        $"判断規則 '{ruleId}' の作業結果（{rule.Outcome}）がシナリオの終了結果（{scenario.Outcome}）と一致しません。");
                    continue;
                }
                if (analysis.Errors.Count == 0)
                {
                    confirmedDecisionRules.TryAdd((task.Id, ruleId), (scenario.Id, scenario.Name));
                }
            }
        }

        foreach (var excluded in process.ExcludedPairs)
        {
            if (coveredPairs.Contains((excluded.First, excluded.Second)))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    task.SourceFile,
                    "process.excluded_pairs",
                    $"除外ペア ({excluded.First}, {excluded.Second}) はシナリオで通過済みのため、除外指定を削除できます。"));
            }
        }
    }

    private static void ValidateServiceUseCase(
        SystemUseCase suc,
        BusinessTask task,
        HashSet<string> validOutcomes,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        var (graph, endOutcomes) = ValidateServiceGraph(
            suc.Nodes,
            suc.Transitions,
            validOutcomes,
            suc.SourceFile,
            diagnostics);
        var nodes = graph.Nodes;
        var transitions = graph.Transitions;

        foreach (var outcome in validOutcomes)
        {
            if (!endOutcomes.Contains(outcome))
            {
                Error(diagnostics, suc.SourceFile, "nodes",
                    $"詳細化先作業 '{task.Id}' の作業結果 '{outcome}' に対応する終了節点がありません。");
            }
        }
        if (!graph.HasDuplicateIds)
        {
            context.RegisterServiceGraph(suc, graph);
        }

        var scenarioIds = new HashSet<string>(suc.Scenarios.Count, StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string First, string Second)>();
        foreach (var scenario in suc.Scenarios)
        {
            if (!ValidateScenarioHeader(suc.SourceFile, scenario.Id, scenario.Name, scenarioIds, diagnostics)) continue;
            if (!validOutcomes.Contains(scenario.Outcome))
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{scenario.Id}",
                    $"シナリオの outcome '{scenario.Outcome}' が詳細化先作業 '{task.Id}' の作業結果に存在しません。");
            }

            var analysis = ScenarioFlowAnalyzer.AnalyzeService(
                graph,
                scenario,
                suppressDuplicateGraphError: graph.HasDuplicateIds);
            if (!graph.HasDuplicateIds) context.CacheSystemScenarioAnalysis(scenario, analysis);
            if (analysis.Errors.Count == 0)
            {
                foreach (var pair in analysis.CausalPairs)
                {
                    coveredPairs.Add(pair);
                }
            }
            foreach (var error in analysis.Errors)
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{scenario.Id}", error);
            }
            ValidateSystemScenarioRules(
                suc.SourceFile,
                scenario,
                task,
                analysis.Errors.Count == 0,
                confirmedDecisionRules,
                diagnostics);
        }

        // 重複した ID は作業の検証で報告済み。診断用の表示名を作るときも検証を続ける。
        var outcomeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var outcome in task.Outcomes) outcomeNames.TryAdd(outcome.Id, outcome.Name);
        string NodeLabel(string nodeId) =>
            nodes.TryGetValue(nodeId, out var node)
                ? node.FormatDisplayName(outcomeNames, includeEndOutcome: true)
                : nodeId;
        string TransitionLabel(string transitionId) =>
            transitions.TryGetValue(transitionId, out var transition)
                ? $"{NodeLabel(transition.From)}{(string.IsNullOrWhiteSpace(transition.Guard) ? "" : $"［{transition.Guard}］")} → {NodeLabel(transition.To)}"
                : transitionId;

        ValidateExcludedPairs(
            suc.SourceFile,
            suc.ExcludedPairs,
            id => transitions.TryGetValue(id, out var transition)
                ? (transition.From, transition.To)
                : null,
            coveredPairs,
            diagnostics,
            resolveTransitionLabel: TransitionLabel,
            targetRoute: $"/systems/{suc.SystemId}/use-cases/{suc.Id}",
            targetLabel: $"システムユースケース「{suc.Name}」",
            targetAnchor: "sec-coverage");
    }
}
