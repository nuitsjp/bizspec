using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public enum PairCoverageStatus
{
    Covered,
    Excluded,
    Uncovered,
}

public sealed record TransitionPairEntry(
    string FirstId,
    string FirstLabel,
    string SecondId,
    string SecondLabel,
    string ViaNodeLabel,
    PairCoverageStatus Status,
    IReadOnlyList<string> CoveredByScenarios,
    string? ExclusionReason,
    int? ExclusionIndex);

public sealed record OutcomeCoverageEntry(
    string OutcomeId,
    string OutcomeName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios);

public sealed record UseCaseCoverageReport(
    int CoveredTransitions,
    int TotalTransitions,
    IReadOnlyList<TransitionPairEntry> Pairs,
    IReadOnlyList<OutcomeCoverageEntry> Outcomes)
{
    public int CoveredPairs => Pairs.Count(p => p.Status == PairCoverageStatus.Covered);
    public int ExcludedPairs => Pairs.Count(p => p.Status == PairCoverageStatus.Excluded);
    public int UncoveredPairs => Pairs.Count(p => p.Status == PairCoverageStatus.Uncovered);
    public int EffectiveTotalPairs => CoveredPairs + UncoveredPairs;

    public int CoveredOutcomes => Outcomes.Count(o => o.Covered);
    public int TotalOutcomes => Outcomes.Count;
}

public sealed record ObjectDefUseEntry(
    string ObjectId,
    string ObjectName,
    string WriterTaskId,
    string WriterTaskName,
    string ReaderTaskId,
    string ReaderTaskName,
    string BusinessUseCaseId,
    string BusinessUseCaseName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios);

public sealed record ObjectStateReachEntry(
    string ObjectId,
    string ObjectName,
    string AxisId,
    string AxisName,
    string StateId,
    string StateName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios);

public sealed record BusinessCrossCoverageReport(
    IReadOnlyList<ObjectDefUseEntry> DefUsePairs,
    IReadOnlyList<ObjectStateReachEntry> ObjectStates)
{
    public int CoveredDefUse => DefUsePairs.Count(p => p.Covered);
    public int TotalDefUse => DefUsePairs.Count;
    public int CoveredStates => ObjectStates.Count(s => s.Covered);
    public int TotalStates => ObjectStates.Count;
}

public sealed record ProductCoverageSummary(
    int CoveredTransitions,
    int TotalTransitions,
    int CoveredPairs,
    int ExcludedPairs,
    int UncoveredPairs)
{
    public int EffectiveTotalPairs => CoveredPairs + UncoveredPairs;
}

public static class CoverageEvaluator
{
    public static UseCaseCoverageReport EvaluateBusinessUseCase(BizSpecModel model, BusinessUseCase buc)
    {
        var tasksById = model.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var nodesById = buc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var transitionsById = buc.Transitions.ToDictionary(t => t.Id, StringComparer.Ordinal);

        string NodeName(string nodeId)
        {
            if (!nodesById.TryGetValue(nodeId, out var n)) return nodeId;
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
                && nodesById.TryGetValue(tr.From, out var fn)
                && fn.Kind == "task"
                && fn.Task is not null
                && tasksById.TryGetValue(fn.Task, out var task))
            {
                var oc = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, tr.Outcome, StringComparison.Ordinal));
                if (oc is not null)
                {
                    return $"{task.Name}［{oc.Name}］→ {NodeName(tr.To)}";
                }
            }
            return $"{NodeName(tr.From)} → {NodeName(tr.To)}";
        }

        var analyses = buc.Scenarios
            .Select(sc => (Scenario: sc, Analysis: ScenarioFlowAnalyzer.AnalyzeBusiness(buc, sc)))
            .ToList();
        var coveredTids = analyses.SelectMany(a => a.Analysis.ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
        var coveredPairMap = new Dictionary<(string First, string Second), List<string>>();
        foreach (var (sc, sim) in analyses)
        {
            if (sim.Errors.Count > 0) continue;
            foreach (var key in sim.CausalPairs)
            {
                if (!coveredPairMap.TryGetValue(key, out var list))
                {
                    list = [];
                    coveredPairMap[key] = list;
                }
                if (!list.Contains(sc.Name, StringComparer.Ordinal)) list.Add(sc.Name);
            }
        }

        var excludedMap = new Dictionary<(string First, string Second), (string Reason, int Index)>();
        for (var i = 0; i < buc.ExcludedPairs.Count; i++)
        {
            var ex = buc.ExcludedPairs[i];
            excludedMap.TryAdd((ex.First, ex.Second), (ex.Reason, i));
        }

        // All structural 1-switch pairs: first.To == second.From
        // (For fork/join nodes, each incoming/outgoing branch pair is counted independently without interleaving branches.)
        var pairs = new List<TransitionPairEntry>();
        foreach (var first in buc.Transitions)
        {
            foreach (var second in buc.Transitions)
            {
                if (!string.Equals(first.To, second.From, StringComparison.Ordinal)) continue;
                var key = (first.Id, second.Id);
                var coveredBy = coveredPairMap.TryGetValue(key, out var list) ? list : (IReadOnlyList<string>)[];
                PairCoverageStatus status;
                string? reason = null;
                int? exIdx = null;
                if (coveredBy.Count > 0)
                {
                    status = PairCoverageStatus.Covered;
                }
                else if (excludedMap.TryGetValue(key, out var ex))
                {
                    status = PairCoverageStatus.Excluded;
                    reason = ex.Reason;
                    exIdx = ex.Index;
                }
                else
                {
                    status = PairCoverageStatus.Uncovered;
                }

                pairs.Add(new TransitionPairEntry(
                    first.Id,
                    TransitionLabel(first),
                    second.Id,
                    TransitionLabel(second),
                    NodeName(first.To),
                    status,
                    coveredBy,
                    reason,
                    exIdx));
            }
        }

        return new UseCaseCoverageReport(
            coveredTids.Count(id => transitionsById.ContainsKey(id)),
            buc.Transitions.Count,
            pairs,
            []);
    }

    public static UseCaseCoverageReport EvaluateSystemUseCase(BizSpecModel model, SystemDefinition sys, SystemUseCase suc)
    {
        var uiForAnalysis = sys.UserInterfaces.FirstOrDefault(u => u.Id == suc.Ui);
        var analyses = suc.Scenarios.Select(sc => (Scenario: sc, Analysis: ScenarioFlowAnalyzer.AnalyzeSystem(suc, sc, uiForAnalysis))).ToList();
        var task = model.Tasks.FirstOrDefault(t => string.Equals(t.Id, suc.Refines, StringComparison.Ordinal));
        var outcomeEntries = new List<OutcomeCoverageEntry>();
        if (task is not null)
        {
            foreach (var oc in task.Outcomes)
            {
                var matched = analyses
                    .Where(a => a.Analysis.Errors.Count == 0 && string.Equals(a.Analysis.Outcome, oc.Id, StringComparison.Ordinal))
                    .Select(a => a.Scenario.Name)
                    .ToList();
                outcomeEntries.Add(new OutcomeCoverageEntry(oc.Id, oc.Name, matched.Count > 0, matched));
            }
        }

        var coveredPairMap = new Dictionary<(string First, string Second), List<string>>();
        foreach (var (sc, analysis) in analyses)
        {
            if (analysis.Errors.Count > 0) continue;
            foreach (var key in analysis.CausalPairs)
            {
                if (!coveredPairMap.TryGetValue(key, out var list))
                {
                    list = [];
                    coveredPairMap[key] = list;
                }
                if (!list.Contains(sc.Name, StringComparer.Ordinal)) list.Add(sc.Name);
            }
        }

        var excludedMap = new Dictionary<(string First, string Second), (string Reason, int Index)>();
        for (var i = 0; i < suc.ExcludedPairs.Count; i++)
        {
            var ex = suc.ExcludedPairs[i];
            excludedMap.TryAdd((ex.First, ex.Second), (ex.Reason, i));
        }

        var coveredTids = analyses.SelectMany(a => a.Analysis.ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
        var pairs = new List<TransitionPairEntry>();

        if (suc.Kind == "service")
        {
            var nodesById = suc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            var transitionsById = suc.Transitions.ToDictionary(t => t.Id, StringComparer.Ordinal);
            string NodeName(string id)
            {
                if (!nodesById.TryGetValue(id, out var n)) return id;
                return n.Kind switch
                {
                    "start" => "開始",
                    "end" => string.IsNullOrWhiteSpace(n.Outcome) ? "終了" : $"終了({n.Outcome})",
                    "decision" => string.IsNullOrWhiteSpace(n.Name) ? "分岐" : n.Name!,
                    "merge" => "合流",
                    _ => n.Name ?? n.Id,
                };
            }
            string TrLabel(ServiceTransition tr)
            {
                var guard = string.IsNullOrWhiteSpace(tr.Guard) ? "" : $"［{tr.Guard}］";
                return $"{NodeName(tr.From)}{guard} → {NodeName(tr.To)}";
            }

            foreach (var first in suc.Transitions)
            {
                foreach (var second in suc.Transitions)
                {
                    if (!string.Equals(first.To, second.From, StringComparison.Ordinal)) continue;
                    var key = (first.Id, second.Id);
                    var coveredBy = coveredPairMap.TryGetValue(key, out var list) ? list : (IReadOnlyList<string>)[];
                    var (status, reason, exIdx) = ResolvePairStatus(coveredBy, excludedMap, key);
                    pairs.Add(new TransitionPairEntry(
                        first.Id, TrLabel(first),
                        second.Id, TrLabel(second),
                        NodeName(first.To),
                        status, coveredBy, reason, exIdx));
                }
            }

            return new UseCaseCoverageReport(
                coveredTids.Count(id => transitionsById.ContainsKey(id)),
                suc.Transitions.Count,
                pairs,
                outcomeEntries);
        }
        else
        {
            var ui = sys.UserInterfaces.FirstOrDefault(u => string.Equals(u.Id, suc.Ui, StringComparison.Ordinal));
            var scopeSet = suc.Scope.ToHashSet(StringComparer.Ordinal);
            if (ui is not null)
            {
                var screensById = ui.Screens.ToDictionary(s => s.Id, StringComparer.Ordinal);
                // 1-switch for state machines applies to concrete inter-screen transitions (from != "*" && to != "*" && from != to)
                // to avoid combinatorial explosion with global "*" internal/local transitions.
                var concreteScope = ui.Transitions
                    .Where(t => scopeSet.Contains(t.Id)
                        && t.From != "*"
                        && t.To != "*"
                        && !string.Equals(t.From, t.To, StringComparison.Ordinal))
                    .ToList();

                string ScreenName(string id) => screensById.TryGetValue(id, out var sc) ? sc.Name : id;
                string TrLabel(ScreenTransition tr) => $"{ScreenName(tr.From)} → {ScreenName(tr.To)}（{tr.Event}）";

                foreach (var first in concreteScope)
                {
                    foreach (var second in concreteScope)
                    {
                        if (!string.Equals(first.To, second.From, StringComparison.Ordinal)) continue;
                        var key = (first.Id, second.Id);
                        var coveredBy = coveredPairMap.TryGetValue(key, out var list) ? list : (IReadOnlyList<string>)[];
                        var (status, reason, exIdx) = ResolvePairStatus(coveredBy, excludedMap, key);
                        pairs.Add(new TransitionPairEntry(
                            first.Id, TrLabel(first),
                            second.Id, TrLabel(second),
                            ScreenName(first.To),
                            status, coveredBy, reason, exIdx));
                    }
                }
            }

            return new UseCaseCoverageReport(
                coveredTids.Count(id => scopeSet.Contains(id)),
                scopeSet.Count,
                pairs,
                outcomeEntries);
        }
    }

    public static BusinessCrossCoverageReport EvaluateBusinessCrossCoverage(BizSpecModel model)
    {
        var tasksById = model.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var objectsById = model.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);

        // 1. Object Def-Use pairs: writer task (create/update) -> reachable reader task (read) within a BUC
        var defUseEntries = new List<ObjectDefUseEntry>();
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            var nodesById = buc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            var adj = buc.Transitions
                .GroupBy(t => t.From, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(t => t.To).ToList(), StringComparer.Ordinal);

            // Compute node reachability within BUC
            HashSet<string> ReachableFrom(string startNodeId)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                var q = new Queue<string>();
                if (adj.TryGetValue(startNodeId, out var firsts))
                {
                    foreach (var next in firsts)
                    {
                        if (visited.Add(next)) q.Enqueue(next);
                    }
                }
                while (q.Count > 0)
                {
                    var u = q.Dequeue();
                    if (!adj.TryGetValue(u, out var nexts)) continue;
                    foreach (var v in nexts)
                    {
                        if (visited.Add(v)) q.Enqueue(v);
                    }
                }
                return visited;
            }

            // Build ordered task-id sequences per scenario
            var transitionsById = buc.Transitions.ToDictionary(t => t.Id, StringComparer.Ordinal);
            var scenarioTaskSeqs = new List<(string ScenarioName, List<string> TaskIds)>();
            foreach (var sc in buc.Scenarios)
            {
                var seq = new List<string>();
                foreach (var tid in ScenarioFlowAnalyzer.AnalyzeBusiness(buc, sc).ExecutedTransitions)
                {
                    if (!transitionsById.TryGetValue(tid, out var tr)) continue;
                    if (nodesById.TryGetValue(tr.To, out var tn) && tn.Kind == "task" && tn.Task is not null)
                    {
                        seq.Add(tn.Task);
                    }
                }
                scenarioTaskSeqs.Add((sc.Name, seq));
            }

            var taskNodes = buc.Nodes.Where(n => n.Kind == "task" && n.Task is not null && tasksById.ContainsKey(n.Task)).ToList();
            foreach (var wNode in taskNodes)
            {
                var wTask = tasksById[wNode.Task!];
                var writtenObjs = wTask.Objects
                    .Where(o => o.Access.Contains("create", StringComparer.Ordinal) || o.Access.Contains("update", StringComparer.Ordinal))
                    .Select(o => o.Object)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (writtenObjs.Count == 0) continue;

                var reachable = ReachableFrom(wNode.Id);
                foreach (var rNode in taskNodes)
                {
                    if (string.Equals(wNode.Id, rNode.Id, StringComparison.Ordinal)) continue;
                    if (!reachable.Contains(rNode.Id)) continue;
                    var rTask = tasksById[rNode.Task!];
                    var readObjs = rTask.Objects
                        .Where(o => o.Access.Contains("read", StringComparer.Ordinal))
                        .Select(o => o.Object)
                        .ToHashSet(StringComparer.Ordinal);

                    foreach (var objId in writtenObjs.Where(readObjs.Contains))
                    {
                        var objName = objectsById.TryGetValue(objId, out var bo) ? bo.Name : objId;
                        var matched = new List<string>();
                        foreach (var (scName, seq) in scenarioTaskSeqs)
                        {
                            var wIdx = seq.IndexOf(wTask.Id);
                            if (wIdx >= 0 && seq.IndexOf(rTask.Id, wIdx + 1) > wIdx)
                            {
                                matched.Add(scName);
                            }
                        }
                        defUseEntries.Add(new ObjectDefUseEntry(
                            objId, objName,
                            wTask.Id, wTask.Name,
                            rTask.Id, rTask.Name,
                            buc.Id, buc.Name,
                            matched.Count > 0,
                            matched));
                    }
                }
            }
        }

        // 2. Object state reachability: every (object, axis, state) reached via state_changes on traversed outcomes/end nodes
        var reachedMap = new Dictionary<(string Obj, string Axis, string State), List<string>>();
        void RecordState(string obj, string axis, string state, string label)
        {
            var key = (obj, axis, state);
            if (!reachedMap.TryGetValue(key, out var list))
            {
                list = [];
                reachedMap[key] = list;
            }
            if (!list.Contains(label, StringComparer.Ordinal)) list.Add(label);
        }

        foreach (var buc in model.BusinessUseCases)
        {
            var nodesById = buc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            var transitionsById = buc.Transitions.ToDictionary(t => t.Id, StringComparer.Ordinal);

            foreach (var sc in buc.Scenarios)
            {
                foreach (var tid in ScenarioFlowAnalyzer.AnalyzeBusiness(buc, sc).ExecutedTransitions)
                {
                    if (!transitionsById.TryGetValue(tid, out var tr)) continue;
                    if (nodesById.TryGetValue(tr.From, out var fn)
                        && fn.Kind == "task"
                        && fn.Task is not null
                        && !string.IsNullOrWhiteSpace(tr.Outcome)
                        && tasksById.TryGetValue(fn.Task, out var task))
                    {
                        var oc = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, tr.Outcome, StringComparison.Ordinal));
                        if (oc is not null)
                        {
                            foreach (var ch in oc.StateChanges)
                            {
                                RecordState(ch.Object, ch.Axis, ch.State, sc.Name);
                            }
                        }
                    }
                    if (nodesById.TryGetValue(tr.To, out var tn) && tn.Kind == "end")
                    {
                        foreach (var ch in tn.StateChanges)
                        {
                            RecordState(ch.Object, ch.Axis, ch.State, sc.Name);
                        }
                    }
                }
            }
        }

        var stateEntries = new List<ObjectStateReachEntry>();
        foreach (var obj in model.Objects)
        {
            foreach (var axis in obj.StateAxes)
            {
                foreach (var st in axis.States)
                {
                    var key = (obj.Id, axis.Id, st.Id);
                    var coveredBy = reachedMap.TryGetValue(key, out var list) ? list : (IReadOnlyList<string>)[];
                    stateEntries.Add(new ObjectStateReachEntry(
                        obj.Id, obj.Name,
                        axis.Id, axis.Name,
                        st.Id, st.Name,
                        coveredBy.Count > 0,
                        coveredBy));
                }
            }
        }

        return new BusinessCrossCoverageReport(defUseEntries, stateEntries);
    }

    /// <summary>
    /// プロダクト全体の網羅状況を集計する。
    /// ADR-24 に従い、複数ユーザーユースケースで共有される画面遷移および連続2遷移ペアは
    /// 同一 (systemId, uiId, transitionId) 単位で一度だけ数える。
    /// </summary>
    public static ProductCoverageSummary EvaluateProductCoverage(BizSpecModel model)
    {
        var transitionCovered = new Dictionary<string, bool>(StringComparer.Ordinal);
        var pairStatus = new Dictionary<string, PairCoverageStatus>(StringComparer.Ordinal);

        void RecordTransition(string key, bool covered)
        {
            if (transitionCovered.TryGetValue(key, out var existing))
            {
                if (covered) transitionCovered[key] = true;
            }
            else
            {
                transitionCovered[key] = covered;
            }
        }

        void RecordPair(string key, PairCoverageStatus status)
        {
            if (!pairStatus.TryGetValue(key, out var existing))
            {
                pairStatus[key] = status;
                return;
            }
            // Covered > Uncovered > Excluded（いずれかで確認済みなら確認済み、未確認が残れば未確認を優先）
            if (existing == PairCoverageStatus.Covered || status == PairCoverageStatus.Covered)
            {
                pairStatus[key] = PairCoverageStatus.Covered;
            }
            else if (existing == PairCoverageStatus.Uncovered || status == PairCoverageStatus.Uncovered)
            {
                pairStatus[key] = PairCoverageStatus.Uncovered;
            }
            else
            {
                pairStatus[key] = PairCoverageStatus.Excluded;
            }
        }

        foreach (var buc in model.BusinessUseCases)
        {
            var coveredTids = buc.Scenarios.SelectMany(s => ScenarioFlowAnalyzer.AnalyzeBusiness(buc, s).ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
            foreach (var tr in buc.Transitions)
            {
                RecordTransition($"buc:{buc.Id}:{tr.Id}", coveredTids.Contains(tr.Id));
            }
            var report = EvaluateBusinessUseCase(model, buc);
            foreach (var p in report.Pairs)
            {
                RecordPair($"buc:{buc.Id}:{p.FirstId}->{p.SecondId}", p.Status);
            }
        }

        foreach (var sys in model.Systems)
        {
            foreach (var suc in sys.SystemUseCases)
            {
                var ui = sys.UserInterfaces.FirstOrDefault(u => u.Id == suc.Ui);
                var coveredTids = suc.Scenarios.SelectMany(sc => ScenarioFlowAnalyzer.AnalyzeSystem(suc, sc, ui).ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
                var report = EvaluateSystemUseCase(model, sys, suc);
                if (suc.Kind == "service")
                {
                    foreach (var tr in suc.Transitions)
                    {
                        RecordTransition($"svc:{sys.Id}:{suc.Id}:{tr.Id}", coveredTids.Contains(tr.Id));
                    }
                    foreach (var p in report.Pairs)
                    {
                        RecordPair($"svc:{sys.Id}:{suc.Id}:{p.FirstId}->{p.SecondId}", p.Status);
                    }
                }
                else
                {
                    var uiId = suc.Ui ?? "";
                    foreach (var tid in suc.Scope.Distinct(StringComparer.Ordinal))
                    {
                        RecordTransition($"ui:{sys.Id}:{uiId}:{tid}", coveredTids.Contains(tid));
                    }
                    foreach (var p in report.Pairs)
                    {
                        RecordPair($"ui:{sys.Id}:{uiId}:{p.FirstId}->{p.SecondId}", p.Status);
                    }
                }
            }
        }

        return new ProductCoverageSummary(
            transitionCovered.Values.Count(v => v),
            transitionCovered.Count,
            pairStatus.Values.Count(s => s == PairCoverageStatus.Covered),
            pairStatus.Values.Count(s => s == PairCoverageStatus.Excluded),
            pairStatus.Values.Count(s => s == PairCoverageStatus.Uncovered));
    }

    private static (PairCoverageStatus Status, string? Reason, int? ExIdx) ResolvePairStatus(
        IReadOnlyList<string> coveredBy,
        Dictionary<(string First, string Second), (string Reason, int Index)> excludedMap,
        (string First, string Second) key)
    {
        if (coveredBy.Count > 0) return (PairCoverageStatus.Covered, null, null);
        if (excludedMap.TryGetValue(key, out var ex)) return (PairCoverageStatus.Excluded, ex.Reason, ex.Index);
        return (PairCoverageStatus.Uncovered, null, null);
    }
}
