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

/// <summary>
/// 画面仕様の入力チェック1件と、違反する入力値でそれを確かめるシナリオ（ADR-47）。
/// 確認シナリオがあれば確認済み、なくて理由付きで対象外にしていれば対象外（ADR-49）、どちらでもなければ未確認とする。
/// </summary>
public sealed record InputValidationEntry(
    SystemDefinition System,
    UserInterface Ui,
    Screen Screen,
    ScreenItem Item,
    ItemValidation Validation,
    IReadOnlyList<(SystemUseCase UseCase, SystemScenario Scenario)> ConfirmedBy)
{
    public PairCoverageStatus Status =>
        ConfirmedBy.Count > 0 ? PairCoverageStatus.Covered
        : Validation.Excluded is not null ? PairCoverageStatus.Excluded
        : PairCoverageStatus.Uncovered;
}

public sealed record InputValidationCoverageReport(IReadOnlyList<InputValidationEntry> Entries)
{
    public int Covered => Entries.Count(e => e.Status == PairCoverageStatus.Covered);
    public int Excluded => Entries.Count(e => e.Status == PairCoverageStatus.Excluded);
    public int EffectiveTotal => Entries.Count(e => e.Status != PairCoverageStatus.Excluded);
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
    public static UseCaseCoverageReport EvaluateBusinessUseCase(BizSpecModel model, BusinessUseCase buc) =>
        EvaluateBusinessUseCaseCore(model, buc).Report;

    private static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateBusinessUseCaseCore(
        BizSpecModel model, BusinessUseCase buc)
    {
        var tasksById = ToSafeDictionary(model.Tasks, t => t.Id);
        var nodesById = ToSafeDictionary(buc.Nodes, n => n.Id);
        var transitionsById = ToSafeDictionary(buc.Transitions, t => t.Id);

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
        var coveredPairMap = new Dictionary<(string First, string Second), List<(string Id, string Name)>>();
        foreach (var (sc, sim) in analyses)
        {
            if (sim.Errors.Count > 0) continue;
            foreach (var key in sim.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name);
            }
        }

        var excludedMap = BuildExcludedMap(buc.ExcludedPairs);
        var byFrom = buc.Transitions
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // All structural 1-switch pairs: first.To == second.From
        // (For fork/join nodes, each incoming/outgoing branch pair is counted independently without interleaving branches.)
        var pairs = new List<TransitionPairEntry>();
        foreach (var first in buc.Transitions)
        {
            if (!byFrom.TryGetValue(first.To, out var seconds)) continue;
            foreach (var second in seconds)
            {
                var key = (first.Id, second.Id);
                var coveredBy = coveredPairMap.TryGetValue(key, out var list)
                    ? list.Select(x => x.Name).ToList()
                    : (IReadOnlyList<string>)[];
                var (status, reason, exIdx) = ResolvePairStatus(coveredBy, excludedMap, key);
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

        var report = new UseCaseCoverageReport(
            coveredTids.Count(id => transitionsById.ContainsKey(id)),
            buc.Transitions.Count,
            pairs,
            []);
        return (report, coveredTids);
    }

    public static UseCaseCoverageReport EvaluateSystemUseCase(BizSpecModel model, SystemDefinition sys, SystemUseCase suc) =>
        EvaluateSystemUseCaseCore(model, sys, suc).Report;

    private static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateSystemUseCaseCore(
        BizSpecModel model, SystemDefinition sys, SystemUseCase suc)
    {
        var ui = suc.Kind == "user"
            ? sys.UserInterfaces.FirstOrDefault(u => string.Equals(u.Id, suc.Ui, StringComparison.Ordinal))
            : null;
        var analyses = suc.Scenarios
            .Select(sc => (Scenario: sc, Analysis: ScenarioFlowAnalyzer.AnalyzeSystem(suc, sc, ui)))
            .ToList();
        var task = model.Tasks.FirstOrDefault(t => string.Equals(t.Id, suc.Refines, StringComparison.Ordinal));
        var outcomeEntries = new List<OutcomeCoverageEntry>();
        if (task is not null)
        {
            foreach (var oc in task.Outcomes)
            {
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                var matched = new List<string>();
                foreach (var (sc, analysis) in analyses)
                {
                    if (analysis.Errors.Count == 0
                        && string.Equals(analysis.Outcome, oc.Id, StringComparison.Ordinal)
                        && seenIds.Add(sc.Id))
                    {
                        matched.Add(sc.Name);
                    }
                }
                outcomeEntries.Add(new OutcomeCoverageEntry(oc.Id, oc.Name, matched.Count > 0, matched));
            }
        }

        var coveredPairMap = new Dictionary<(string First, string Second), List<(string Id, string Name)>>();
        foreach (var (sc, analysis) in analyses)
        {
            if (analysis.Errors.Count > 0) continue;
            foreach (var key in analysis.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name);
            }
        }

        var excludedMap = BuildExcludedMap(suc.ExcludedPairs);
        var coveredTids = analyses.SelectMany(a => a.Analysis.ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
        var pairs = new List<TransitionPairEntry>();

        if (suc.Kind == "service")
        {
            var nodesById = ToSafeDictionary(suc.Nodes, n => n.Id);
            var transitionsById = ToSafeDictionary(suc.Transitions, t => t.Id);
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

            var byFrom = suc.Transitions
                .GroupBy(t => t.From, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            foreach (var first in suc.Transitions)
            {
                if (!byFrom.TryGetValue(first.To, out var seconds)) continue;
                foreach (var second in seconds)
                {
                    var key = (first.Id, second.Id);
                    var coveredBy = coveredPairMap.TryGetValue(key, out var list)
                        ? list.Select(x => x.Name).ToList()
                        : (IReadOnlyList<string>)[];
                    var (status, reason, exIdx) = ResolvePairStatus(coveredBy, excludedMap, key);
                    pairs.Add(new TransitionPairEntry(
                        first.Id, TrLabel(first),
                        second.Id, TrLabel(second),
                        NodeName(first.To),
                        status, coveredBy, reason, exIdx));
                }
            }

            var report = new UseCaseCoverageReport(
                coveredTids.Count(id => transitionsById.ContainsKey(id)),
                suc.Transitions.Count,
                pairs,
                outcomeEntries);
            return (report, coveredTids);
        }
        else
        {
            var scopeSet = suc.Scope.ToHashSet(StringComparer.Ordinal);
            if (ui is not null)
            {
                var screensById = ToSafeDictionary(ui.Screens, s => s.Id);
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

                var byFrom = concreteScope
                    .GroupBy(t => t.From, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                foreach (var first in concreteScope)
                {
                    if (!byFrom.TryGetValue(first.To, out var seconds)) continue;
                    foreach (var second in seconds)
                    {
                        var key = (first.Id, second.Id);
                        var coveredBy = coveredPairMap.TryGetValue(key, out var list)
                            ? list.Select(x => x.Name).ToList()
                            : (IReadOnlyList<string>)[];
                        var (status, reason, exIdx) = ResolvePairStatus(coveredBy, excludedMap, key);
                        pairs.Add(new TransitionPairEntry(
                            first.Id, TrLabel(first),
                            second.Id, TrLabel(second),
                            ScreenName(first.To),
                            status, coveredBy, reason, exIdx));
                    }
                }
            }

            var report = new UseCaseCoverageReport(
                coveredTids.Count(id => scopeSet.Contains(id)),
                scopeSet.Count,
                pairs,
                outcomeEntries);
            return (report, coveredTids);
        }
    }

    public static BusinessCrossCoverageReport EvaluateBusinessCrossCoverage(BizSpecModel model)
    {
        var tasksById = ToSafeDictionary(model.Tasks, t => t.Id);
        var objectsById = ToSafeDictionary(model.Objects, o => o.Id);
        var orderedBucs = model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal).ToList();

        // Analyze every business scenario once and reuse for both Def-Use and state reachability.
        var bucAnalyses = new List<(
            BusinessUseCase Buc,
            Dictionary<string, BusinessNode> NodesById,
            Dictionary<string, BusinessTransition> TransitionsById,
            HashSet<string> TaskIds,
            List<(BusinessScenario Scenario, ScenarioFlowAnalysis Analysis)> Scenarios)>();

        foreach (var buc in orderedBucs)
        {
            var nodesById = ToSafeDictionary(buc.Nodes, n => n.Id);
            var transitionsById = ToSafeDictionary(buc.Transitions, t => t.Id);
            var taskIds = buc.Nodes
                .Where(n => n.Kind == "task" && !string.IsNullOrEmpty(n.Task))
                .Select(n => n.Task!)
                .ToHashSet(StringComparer.Ordinal);
            var scenarioAnalyses = buc.Scenarios
                .Select(sc => (sc, ScenarioFlowAnalyzer.AnalyzeBusiness(buc, sc)))
                .ToList();
            bucAnalyses.Add((buc, nodesById, transitionsById, taskIds, scenarioAnalyses));
        }

        var duplicateScenarioNames = bucAnalyses
            .SelectMany(b => b.Scenarios.Select(s => (b.Buc.Id, s.Scenario.Name)))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Where(g => g.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        string FormatScenarioLabel(BusinessUseCase buc, BusinessScenario sc) =>
            duplicateScenarioNames.Contains(sc.Name) ? $"{buc.Name}: {sc.Name}" : sc.Name;

        // 1. Object Def-Use pairs across the entire business layer (ADR-16, ADR-17, ADR-40, ADR-41):
        //    For each business object, every (writerTask [create/update], readerTask [read]) pair with writer != reader
        //    is covered if any valid business scenario executes writer -> ... -> reader causally (token order).
        var coveredByTaskPair = new Dictionary<(string Writer, string Reader), (List<BusinessUseCase> Bucs, List<(string Key, string Label)> Scenarios)>();
        foreach (var entry in bucAnalyses)
        {
            foreach (var (sc, analysis) in entry.Scenarios)
            {
                if (analysis.Errors.Count > 0 || analysis.CausalTaskPairs is null) continue;
                var scKey = $"{entry.Buc.Id}:{sc.Id}";
                var scLabel = FormatScenarioLabel(entry.Buc, sc);
                foreach (var pair in analysis.CausalTaskPairs)
                {
                    if (!coveredByTaskPair.TryGetValue(pair, out var bucket))
                    {
                        bucket = ([], []);
                        coveredByTaskPair[pair] = bucket;
                    }
                    if (!bucket.Bucs.Any(b => string.Equals(b.Id, entry.Buc.Id, StringComparison.Ordinal)))
                    {
                        bucket.Bucs.Add(entry.Buc);
                    }
                    if (!bucket.Scenarios.Any(s => string.Equals(s.Key, scKey, StringComparison.Ordinal)))
                    {
                        bucket.Scenarios.Add((scKey, scLabel));
                    }
                }
            }
        }

        var writersByObject = new Dictionary<string, List<BusinessTask>>(StringComparer.Ordinal);
        var readersByObject = new Dictionary<string, List<BusinessTask>>(StringComparer.Ordinal);
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            foreach (var objRef in task.Objects)
            {
                var isWrite = objRef.Access.Contains("create", StringComparer.Ordinal)
                    || objRef.Access.Contains("update", StringComparer.Ordinal);
                var isRead = objRef.Access.Contains("read", StringComparer.Ordinal);
                if (isWrite)
                {
                    if (!writersByObject.TryGetValue(objRef.Object, out var list))
                    {
                        list = [];
                        writersByObject[objRef.Object] = list;
                    }
                    if (!list.Any(t => string.Equals(t.Id, task.Id, StringComparison.Ordinal))) list.Add(task);
                }
                if (isRead)
                {
                    if (!readersByObject.TryGetValue(objRef.Object, out var list))
                    {
                        list = [];
                        readersByObject[objRef.Object] = list;
                    }
                    if (!list.Any(t => string.Equals(t.Id, task.Id, StringComparison.Ordinal))) list.Add(task);
                }
            }
        }

        var defUseEntries = new List<ObjectDefUseEntry>();
        var objectOrder = model.Objects.Select(o => o.Id)
            .Concat(writersByObject.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var objId in objectOrder)
        {
            if (!writersByObject.TryGetValue(objId, out var writers) || !readersByObject.TryGetValue(objId, out var readers))
                continue;
            var objName = objectsById.TryGetValue(objId, out var bo) ? bo.Name : objId;
            foreach (var wTask in writers)
            {
                foreach (var rTask in readers)
                {
                    if (string.Equals(wTask.Id, rTask.Id, StringComparison.Ordinal)) continue;
                    var taskPair = (wTask.Id, rTask.Id);
                    if (coveredByTaskPair.TryGetValue(taskPair, out var hit))
                    {
                        var bucId = hit.Bucs[0].Id;
                        var bucName = string.Join("、", hit.Bucs.Select(b => b.Name));
                        defUseEntries.Add(new ObjectDefUseEntry(
                            objId, objName,
                            wTask.Id, wTask.Name,
                            rTask.Id, rTask.Name,
                            bucId, bucName,
                            true,
                            hit.Scenarios.Select(s => s.Label).ToList()));
                    }
                    else
                    {
                        var sharedBucs = bucAnalyses
                            .Where(b => b.TaskIds.Contains(wTask.Id) && b.TaskIds.Contains(rTask.Id))
                            .Select(b => b.Buc)
                            .ToList();
                        var bucId = sharedBucs.Count > 0 ? sharedBucs[0].Id : "";
                        var bucName = sharedBucs.Count > 0
                            ? string.Join("、", sharedBucs.Select(b => b.Name))
                            : "（BUC未統合）";
                        defUseEntries.Add(new ObjectDefUseEntry(
                            objId, objName,
                            wTask.Id, wTask.Name,
                            rTask.Id, rTask.Name,
                            bucId, bucName,
                            false,
                            []));
                    }
                }
            }
        }

        // 2. Object state reachability: every (object, axis, state) reached via state_changes on traversed outcomes/end nodes
        var reachedMap = new Dictionary<(string Obj, string Axis, string State), List<(string Key, string Label)>>();
        void RecordState(string obj, string axis, string state, string key, string label)
        {
            var mapKey = (obj, axis, state);
            if (!reachedMap.TryGetValue(mapKey, out var list))
            {
                list = [];
                reachedMap[mapKey] = list;
            }
            if (!list.Any(x => string.Equals(x.Key, key, StringComparison.Ordinal)))
            {
                list.Add((key, label));
            }
        }

        foreach (var entry in bucAnalyses)
        {
            foreach (var (sc, analysis) in entry.Scenarios)
            {
                if (analysis.Errors.Count > 0) continue;
                var scKey = $"{entry.Buc.Id}:{sc.Id}";
                var scLabel = FormatScenarioLabel(entry.Buc, sc);
                foreach (var tid in analysis.ExecutedTransitions)
                {
                    if (!entry.TransitionsById.TryGetValue(tid, out var tr)) continue;
                    if (entry.NodesById.TryGetValue(tr.From, out var fn)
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
                                RecordState(ch.Object, ch.Axis, ch.State, scKey, scLabel);
                            }
                        }
                    }
                    if (entry.NodesById.TryGetValue(tr.To, out var tn) && tn.Kind == "end")
                    {
                        foreach (var ch in tn.StateChanges)
                        {
                            RecordState(ch.Object, ch.Axis, ch.State, scKey, scLabel);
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
                    var coveredBy = reachedMap.TryGetValue(key, out var list)
                        ? list.Select(x => x.Label).ToList()
                        : (IReadOnlyList<string>)[];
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
            var (report, coveredTids) = EvaluateBusinessUseCaseCore(model, buc);
            foreach (var tr in buc.Transitions)
            {
                RecordTransition($"buc:{buc.Id}:{tr.Id}", coveredTids.Contains(tr.Id));
            }
            foreach (var p in report.Pairs)
            {
                RecordPair($"buc:{buc.Id}:{p.FirstId}->{p.SecondId}", p.Status);
            }
        }

        foreach (var sys in model.Systems)
        {
            foreach (var suc in sys.SystemUseCases)
            {
                var (report, coveredTids) = EvaluateSystemUseCaseCore(model, sys, suc);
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

    /// <summary>
    /// 画面仕様の入力チェックごとに、違反する入力値（violates）でそれを確かめるシナリオを集める（ADR-47）。
    /// 並びはシステム、ユーザーインターフェースの画面、画面項目の記述順とする。
    /// </summary>
    public static InputValidationCoverageReport EvaluateInputValidationCoverage(BizSpecModel model)
    {
        var entries = new List<InputValidationEntry>();
        foreach (var sys in model.Systems)
        {
            foreach (var ui in sys.UserInterfaces)
            {
                var confirmations = new Dictionary<(string Screen, string Item, string Validation), List<(SystemUseCase, SystemScenario)>>();
                foreach (var suc in sys.SystemUseCases.Where(u => u.Kind == "user" && string.Equals(u.Ui, ui.Id, StringComparison.Ordinal)).OrderBy(u => u.Id, StringComparer.Ordinal))
                {
                    foreach (var sc in suc.Scenarios)
                    {
                        foreach (var input in ScenarioInputAnalyzer.Analyze(sc, ui).Inputs)
                        {
                            if (input.Violates is null) continue;
                            var key = (input.ScreenId, input.Item.Id, input.Violates.Id);
                            if (!confirmations.TryGetValue(key, out var list)) confirmations[key] = list = [];
                            if (!list.Any(x => ReferenceEquals(x.Item2, sc))) list.Add((suc, sc));
                        }
                    }
                }
                var specs = ToSafeDictionary(ui.ScreenSpecs, s => s.Id);
                foreach (var screen in ui.Screens)
                {
                    if (!specs.TryGetValue(screen.Id, out var spec)) continue;
                    foreach (var item in ModelValidator.FlattenItems(spec.Items))
                    {
                        foreach (var v in item.Validations)
                        {
                            entries.Add(new(sys, ui, screen, item, v,
                                confirmations.TryGetValue((screen.Id, item.Id, v.Id), out var by) ? by : []));
                        }
                    }
                }
            }
        }
        return new(entries);
    }

    private static Dictionary<string, T> ToSafeDictionary<T>(IEnumerable<T> items, Func<T, string> keySelector) =>
        items.GroupBy(keySelector, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    private static void AddUniqueScenario(
        Dictionary<(string First, string Second), List<(string Id, string Name)>> map,
        (string First, string Second) key,
        string scenarioId,
        string scenarioName)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        if (!list.Any(x => string.Equals(x.Id, scenarioId, StringComparison.Ordinal)))
        {
            list.Add((scenarioId, scenarioName));
        }
    }

    private static Dictionary<(string First, string Second), (string Reason, int Index)> BuildExcludedMap(
        IReadOnlyList<ExcludedTransitionPair> excludedPairs)
    {
        var map = new Dictionary<(string First, string Second), (string Reason, int Index)>();
        for (var i = 0; i < excludedPairs.Count; i++)
        {
            var ex = excludedPairs[i];
            map.TryAdd((ex.First, ex.Second), (ex.Reason, i));
        }
        return map;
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
