using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateBusinessUseCases(ModelAnalysisContext context, TaskChecks checks, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var (tasks, taskOutcomeIds, confirmedDecisionRules) = checks;
        var bucIds = new HashSet<string>(model.BusinessUseCases.Count, StringComparer.Ordinal);
        foreach (var buc in model.BusinessUseCases)
        {
            if (string.IsNullOrWhiteSpace(buc.Id))
            {
                Error(diagnostics, buc.SourceFile, "id", "ビジネスユースケース ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(buc.Name))
            {
                Error(diagnostics, buc.SourceFile, "name", "ビジネスユースケース名（name）が空です。");
            }
            if (!bucIds.Add(buc.Id))
            {
                Error(diagnostics, buc.SourceFile, $"buc:{buc.Id}", $"ビジネスユースケース ID '{buc.Id}' が重複しています。");
                continue;
            }
            ValidateBusinessUseCase(buc, tasks, taskOutcomeIds, confirmedDecisionRules, context, diagnostics);
        }
    }

    private static void ValidateBusinessUseCase(
        BusinessUseCase buc,
        Dictionary<string, BusinessTask> tasks,
        Dictionary<string, HashSet<string>> taskOutcomeIds,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        var nodes = new Dictionary<string, BusinessNode>(buc.Nodes.Count, StringComparer.Ordinal);
        var seenTasks = new HashSet<string>(StringComparer.Ordinal);
        var startCount = 0;
        var endCount = 0;
        var hasDuplicateGraphIds = false;

        foreach (var node in buc.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                Error(diagnostics, buc.SourceFile, "nodes", "節点 ID が空です。");
                continue;
            }
            if (!nodes.TryAdd(node.Id, node))
            {
                hasDuplicateGraphIds = true;
                Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"節点 ID '{node.Id}' が重複しています。");
                continue;
            }
            ValidatePostconditions(node.Postconditions, buc.SourceFile, $"node:{node.Id}", diagnostics);
            if (!ValidBucNodeKinds.Contains(node.Kind))
            {
                Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"節点種別 '{node.Kind}' は無効です。");
                continue;
            }
            if (node.Kind == "start") startCount++;
            if (node.Kind == "end")
            {
                endCount++;
                if (string.IsNullOrWhiteSpace(node.Name))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", "終点には name が必要です。");
                }
            }
            else if (node.Terminate)
            {
                Error(diagnostics, buc.SourceFile, $"node:{node.Id}", "terminate は終点（kind: end）でのみ指定できます。");
            }
            if (node.Kind == "task")
            {
                if (string.IsNullOrWhiteSpace(node.Task) || !tasks.ContainsKey(node.Task))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"未定義の作業 '{node.Task}' を参照しています。");
                }
                else if (!seenTasks.Add(node.Task))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"作業 '{node.Task}' が同一ビジネスユースケース内に複数回現れています（ADR-09違反）。");
                }
            }
        }

        if (startCount == 0) Error(diagnostics, buc.SourceFile, "nodes", "始点（kind: start）が存在しません。");
        else if (startCount > 1) Error(diagnostics, buc.SourceFile, "nodes", "始点（kind: start）は 1 つだけ指定してください。");
        if (endCount == 0) Error(diagnostics, buc.SourceFile, "nodes", "終点（kind: end）が存在しません。");

        var transitions = new Dictionary<string, BusinessTransition>(buc.Transitions.Count, StringComparer.Ordinal);
        var inCounts = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        var outCounts = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        var outcomeCounts = new Dictionary<(string NodeId, string OutcomeId), int>();

        foreach (var tr in buc.Transitions)
        {
            if (string.IsNullOrWhiteSpace(tr.Id))
            {
                Error(diagnostics, buc.SourceFile, "transitions", "遷移 ID が空です。");
                continue;
            }
            if (!transitions.TryAdd(tr.Id, tr))
            {
                hasDuplicateGraphIds = true;
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"遷移 ID '{tr.Id}' が重複しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.From, out var fromNode))
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"未定義の遷移元節点 '{tr.From}' を参照しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.To, out var toNode))
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"未定義の遷移先節点 '{tr.To}' を参照しています。");
                continue;
            }
            inCounts[tr.To] = inCounts.GetValueOrDefault(tr.To) + 1;
            outCounts[tr.From] = outCounts.GetValueOrDefault(tr.From) + 1;

            if (toNode.Kind == "start")
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", "始点へ入る遷移は禁止されています。");
            }
            if (fromNode.Kind == "end")
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", "終点から出る遷移は禁止されています。");
            }
            if (fromNode.Kind == "task")
            {
                if (fromNode.Task is not null && tasks.TryGetValue(fromNode.Task, out var task))
                {
                    var validOutcomes = taskOutcomeIds[task.Id];
                    if (string.IsNullOrWhiteSpace(tr.Outcome) || !validOutcomes.Contains(tr.Outcome))
                    {
                        Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"作業 '{task.Id}' に存在しない作業結果 '{tr.Outcome}' を指定しています。");
                    }
                    else
                    {
                        var key = (fromNode.Id, tr.Outcome);
                        outcomeCounts[key] = outcomeCounts.GetValueOrDefault(key) + 1;
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(tr.Outcome))
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"作業以外の節点 '{fromNode.Id}' から出る遷移に outcome は指定できません。");
            }
        }

        // Exactly 1 outgoing transition per outcome of each task node (ADR-11)
        foreach (var node in nodes.Values)
        {
            if (node.Kind == "task" && node.Task is not null && tasks.TryGetValue(node.Task, out var task))
            {
                foreach (var oc in task.Outcomes)
                {
                    var count = outcomeCounts.GetValueOrDefault((node.Id, oc.Id));
                    if (count != 1)
                    {
                        Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"作業 '{task.Id}' の作業結果 '{oc.Id}' から出る遷移が {count} 本あります（ちょうど 1 本必要です）。");
                    }
                }
            }
        }

        // Node arity checks using deduplicated valid transitions
        string? singleStartId = null;
        foreach (var node in nodes.Values)
        {
            if (node.Kind == "start")
            {
                if (startCount == 1) singleStartId = node.Id;
                var startOut = outCounts.GetValueOrDefault(node.Id);
                if (startOut < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"始点 '{node.Id}' から出る遷移がありません。");
                else if (startOut > 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"始点 '{node.Id}' から出る遷移はちょうど 1 本必要です（分岐には作業結果または並行分岐を使用してください）。");
            }
            else if (node.Kind == "end")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"終点 '{node.Id}' に入る遷移がありません。");
            }
            else if (node.Kind == "task")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"作業節点 '{node.Id}' に入る遷移がありません（到達不能です）。");
            }
            else if (node.Kind == "fork")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行分岐 '{node.Id}' に入る遷移がありません。");
                if (outCounts.GetValueOrDefault(node.Id) < 2)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行分岐 '{node.Id}' から出る遷移は 2 本以上必要です。");
            }
            else if (node.Kind == "join")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 2)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行合流 '{node.Id}' に入る遷移は 2 本以上必要です。");
                if (outCounts.GetValueOrDefault(node.Id) != 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行合流 '{node.Id}' から出る遷移はちょうど 1 本必要です。");
            }
        }

        // Reachability check from start node (catches disconnected cycles)
        if (singleStartId is not null)
        {
            var reachable = ComputeReachableNodes(singleStartId, transitions.Values.Select(t => (t.From, t.To)));
            foreach (var node in nodes.Values)
            {
                if (node.Kind != "start" && inCounts.GetValueOrDefault(node.Id) > 0 && !reachable.Contains(node.Id))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"節点 '{node.Id}' は始点から到達できません。");
                }
            }
        }

        var graph = BusinessFlowGraph.BuildFromMaps(nodes, transitions, hasDuplicateGraphIds);
        if (!hasDuplicateGraphIds) context.RegisterBusinessGraph(buc, graph);

        // Scenarios (validated with BPMN token semantics supporting fork/join parallelism)
        var scenarioIds = new HashSet<string>(buc.Scenarios.Count, StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string First, string Second)>();
        foreach (var sc in buc.Scenarios)
        {
            if (!ValidateScenarioHeader(buc.SourceFile, sc.Id, sc.Name, scenarioIds, diagnostics)) continue;

            var sim = ScenarioFlowAnalyzer.AnalyzeBusiness(
                graph, sc, suppressDuplicateGraphError: hasDuplicateGraphIds);
            if (!hasDuplicateGraphIds) context.CacheBusinessScenarioAnalysis(sc, sim);

            if (sim.Errors.Count == 0)
            {
                foreach (var pair in sim.CausalPairs) coveredPairs.Add(pair);
                // A check must be on a branch that actually leads to the specified end.
                var causes = sc.Evidence.Count == 0 ? null : sim.Causes.ToLookup(pair => pair.To, pair => pair.From);
                bool LeadsToEnd(ConditionEvidence link)
                {
                    var index = Enumerable.Range(0, sc.Path.Count).Where(i => sc.Path[i] == link.Transition)
                        .Skip(link.Occurrence - 1).FirstOrDefault(-1);
                    if (index < 0) return false;
                    var pending = new Stack<int>(Enumerable.Range(index, sc.Path.Count - index)
                        .Where(i => transitions[sc.Path[i]].To == link.End));
                    var seen = new HashSet<int>();
                    while (pending.TryPop(out var i))
                    {
                        if (!seen.Add(i)) continue;
                        if (i == index) return true;
                        foreach (var previous in causes![i])
                            if (previous >= index) pending.Push(previous);
                    }
                    return false;
                }
                foreach (var link in sc.Evidence)
                {
                    if (!sim.EndNodes.Contains(link.End) || !nodes.TryGetValue(link.End, out var end)
                        || !end.Postconditions.Any(p => p.Id == link.Condition)
                        || link.Occurrence < 1 || !LeadsToEnd(link)
                        || !transitions.TryGetValue(link.Transition, out var edge)
                        || !nodes.TryGetValue(edge.From, out var source) || source.Task is null
                        || !tasks.TryGetValue(source.Task, out var task)
                        || !(link.Check.StartsWith("end/", StringComparison.Ordinal)
                            ? end.Terminate && edge.To == link.End && link.Check == "end/" + link.Condition
                            : task.Outcomes.Any(o => o.Id == edge.Outcome && o.Postconditions.Any(p => p.Id == link.Check))))
                        Error(diagnostics, buc.SourceFile, $"scenario:{sc.Id}",
                            $"事後条件 {link.End}/{link.Condition} の確認先 {link.Transition}（{link.Occurrence}回目）/{link.Check} が経路と一致しません。");
                }
            }
            foreach (var err in sim.Errors)
            {
                Error(diagnostics, buc.SourceFile, $"scenario:{sc.Id}", err);
            }
            ValidateBusinessScenarioRules(buc.SourceFile, sc, graph, sim, tasks, confirmedDecisionRules, diagnostics);
        }

        string BucNodeLabel(string nid)
        {
            if (!nodes.TryGetValue(nid, out var n)) return nid;
            if (n.Kind == "task" && n.Task is not null && tasks.TryGetValue(n.Task, out var t)) return t.Name;
            return n.Kind switch { "start" => "開始", "end" => n.Name ?? "終了", "fork" => "並行分岐", "join" => "並行合流", _ => n.Name ?? nid };
        }
        string BucTrLabel(string tid)
        {
            if (!transitions.TryGetValue(tid, out var tr)) return tid;
            if (!string.IsNullOrWhiteSpace(tr.Outcome) && nodes.TryGetValue(tr.From, out var fn) && fn.Kind == "task"
                && fn.Task is not null && tasks.TryGetValue(fn.Task, out var task))
            {
                var oc = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, tr.Outcome, StringComparison.Ordinal));
                if (oc is not null) return $"{task.Name}［{oc.Name}］→ {BucNodeLabel(tr.To)}";
            }
            return $"{BucNodeLabel(tr.From)} → {BucNodeLabel(tr.To)}";
        }
        ValidateExcludedPairs(
            buc.SourceFile,
            buc.ExcludedPairs,
            id => transitions.TryGetValue(id, out var t) ? (t.From, t.To) : null,
            coveredPairs,
            diagnostics,
            resolveTransitionLabel: BucTrLabel,
            targetRoute: $"/business/use-cases/{buc.Id}",
            targetLabel: $"ビジネスユースケース「{buc.Name}」",
            targetAnchor: "sec-coverage");
    }
}
