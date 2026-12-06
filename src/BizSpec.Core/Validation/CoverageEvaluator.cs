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
    string OutcomeName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios);

public sealed record UseCaseCoverageReport
{
    public int CoveredTransitions { get; }
    public int TotalTransitions { get; }
    public IReadOnlyList<TransitionPairEntry> Pairs { get; }
    public IReadOnlyList<OutcomeCoverageEntry> Outcomes { get; }

    public int CoveredPairs { get; }
    public int ExcludedPairs { get; }
    public int UncoveredPairs { get; }
    public int EffectiveTotalPairs => CoveredPairs + UncoveredPairs;

    public int CoveredOutcomes { get; }
    public int TotalOutcomes => Outcomes.Count;

    public UseCaseCoverageReport(
        int CoveredTransitions,
        int TotalTransitions,
        IReadOnlyList<TransitionPairEntry> Pairs,
        IReadOnlyList<OutcomeCoverageEntry> Outcomes)
    {
        this.CoveredTransitions = CoveredTransitions;
        this.TotalTransitions = TotalTransitions;
        this.Pairs = Pairs;
        this.Outcomes = Outcomes;

        int cov = 0, ex = 0, uncov = 0;
        foreach (var p in Pairs)
        {
            switch (p.Status)
            {
                case PairCoverageStatus.Covered: cov++; break;
                case PairCoverageStatus.Excluded: ex++; break;
                default: uncov++; break;
            }
        }
        CoveredPairs = cov;
        ExcludedPairs = ex;
        UncoveredPairs = uncov;

        var covOut = 0;
        foreach (var o in Outcomes)
        {
            if (o.Covered) covOut++;
        }
        CoveredOutcomes = covOut;
    }
}

public sealed record ObjectDefUseEntry(
    string ObjectId,
    string ObjectName,
    string WriterTaskId,
    string WriterTaskName,
    string ReaderTaskId,
    string ReaderTaskName,
    string BusinessUseCaseName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios);

public sealed record ObjectStateReachEntry(
    string ObjectName,
    string AxisName,
    string StateName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios);

public sealed record BusinessCrossCoverageReport
{
    public IReadOnlyList<ObjectDefUseEntry> DefUsePairs { get; }
    public IReadOnlyList<ObjectStateReachEntry> ObjectStates { get; }

    public int CoveredDefUse { get; }
    public int TotalDefUse => DefUsePairs.Count;
    public int CoveredStates { get; }
    public int TotalStates => ObjectStates.Count;

    public BusinessCrossCoverageReport(
        IReadOnlyList<ObjectDefUseEntry> DefUsePairs,
        IReadOnlyList<ObjectStateReachEntry> ObjectStates)
    {
        this.DefUsePairs = DefUsePairs;
        this.ObjectStates = ObjectStates;

        var covDefUse = 0;
        foreach (var p in DefUsePairs)
        {
            if (p.Covered) covDefUse++;
        }
        CoveredDefUse = covDefUse;

        var covStates = 0;
        foreach (var s in ObjectStates)
        {
            if (s.Covered) covStates++;
        }
        CoveredStates = covStates;
    }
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

public sealed record InputValidationCoverageReport
{
    public IReadOnlyList<InputValidationEntry> Entries { get; }
    public int Covered { get; }
    public int Excluded { get; }
    public int EffectiveTotal => Entries.Count - Excluded;

    public InputValidationCoverageReport(IReadOnlyList<InputValidationEntry> Entries)
    {
        this.Entries = Entries;
        int cov = 0, ex = 0;
        foreach (var e in Entries)
        {
            if (e.Status == PairCoverageStatus.Covered) cov++;
            else if (e.Status == PairCoverageStatus.Excluded) ex++;
        }
        Covered = cov;
        Excluded = ex;
    }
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
        EvaluateBusinessUseCaseCore(new ModelAnalysisContext(model), buc).Report;

    internal static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateBusinessUseCaseCore(
        ModelAnalysisContext context, BusinessUseCase buc)
    {
        var tasksById = context.TasksById;
        var graph = context.GetBusinessGraph(buc);
        var nodesById = graph.Nodes;
        var transitionsById = graph.Transitions;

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

        var coveredTids = new HashSet<string>(StringComparer.Ordinal);
        var coveredPairMap = new Dictionary<(string First, string Second), UniqueScenarioList>();
        foreach (var sc in buc.Scenarios)
        {
            var sim = context.AnalyzeBusinessScenario(buc, sc);
            if (sim.Errors.Count > 0) continue;
            foreach (var tid in sim.ExecutedTransitions) coveredTids.Add(tid);
            foreach (var key in sim.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name);
            }
        }

        var excludedMap = BuildExcludedMap(buc.ExcludedPairs);
        var pairs = BuildTransitionPairs(
            buc.Transitions,
            t => t.Id,
            t => t.From,
            t => t.To,
            TransitionLabel,
            NodeName,
            coveredPairMap,
            excludedMap);

        var coveredCount = 0;
        foreach (var id in coveredTids)
        {
            if (transitionsById.ContainsKey(id)) coveredCount++;
        }

        var report = new UseCaseCoverageReport(coveredCount, buc.Transitions.Count, pairs, []);
        return (report, coveredTids);
    }

    public static UseCaseCoverageReport EvaluateSystemUseCase(BizSpecModel model, SystemDefinition sys, SystemUseCase suc) =>
        EvaluateSystemUseCaseCore(new ModelAnalysisContext(model), sys, suc).Report;

    internal static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateSystemUseCaseCore(
        ModelAnalysisContext context, SystemDefinition sys, SystemUseCase suc)
    {
        var ui = context.ResolveUi(sys, suc);
        var scopeSet = suc.Kind == "user" ? suc.Scope.ToHashSet(StringComparer.Ordinal) : null;

        var coveredTids = new HashSet<string>(StringComparer.Ordinal);
        var coveredPairMap = new Dictionary<(string First, string Second), UniqueScenarioList>();
        var scenariosByOutcome = new Dictionary<string, UniqueScenarioList>(StringComparer.Ordinal);

        foreach (var sc in suc.Scenarios)
        {
            var analysis = context.AnalyzeSystemScenario(sys, suc, sc, ui, scopeSet);
            if (analysis.Errors.Count > 0) continue;

            foreach (var tid in analysis.ExecutedTransitions) coveredTids.Add(tid);
            foreach (var key in analysis.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name);
            }
            if (!string.IsNullOrEmpty(analysis.Outcome))
            {
                if (!scenariosByOutcome.TryGetValue(analysis.Outcome, out var bucket))
                {
                    bucket = new UniqueScenarioList();
                    scenariosByOutcome[analysis.Outcome] = bucket;
                }
                bucket.Add(sc.Id, sc.Name);
            }
        }

        var outcomeEntries = new List<OutcomeCoverageEntry>();
        Dictionary<string, string>? outcomeNames = null;
        if (context.TasksById.TryGetValue(suc.Refines, out var task))
        {
            outcomeNames = new Dictionary<string, string>(task.Outcomes.Count, StringComparer.Ordinal);
            foreach (var oc in task.Outcomes)
            {
                outcomeNames.TryAdd(oc.Id, oc.Name);
                IReadOnlyList<string> matched = scenariosByOutcome.TryGetValue(oc.Id, out var bucket)
                    ? bucket.Names
                    : [];
                outcomeEntries.Add(new OutcomeCoverageEntry(oc.Name, matched.Count > 0, matched));
            }
        }

        var excludedMap = BuildExcludedMap(suc.ExcludedPairs);
        List<TransitionPairEntry> pairs;

        if (suc.Kind == "service")
        {
            var graph = context.GetServiceGraph(suc);
            string NodeName(string id) =>
                graph.Nodes.TryGetValue(id, out var n)
                    ? n.FormatDisplayName(outcomeNames, includeEndOutcome: true)
                    : id;
            string TrLabel(ServiceTransition tr)
            {
                var guard = string.IsNullOrWhiteSpace(tr.Guard) ? "" : $"［{tr.Guard}］";
                return $"{NodeName(tr.From)}{guard} → {NodeName(tr.To)}";
            }

            pairs = BuildTransitionPairs(
                suc.Transitions,
                t => t.Id,
                t => t.From,
                t => t.To,
                TrLabel,
                NodeName,
                coveredPairMap,
                excludedMap);

            var coveredCount = 0;
            foreach (var id in coveredTids)
            {
                if (graph.Transitions.ContainsKey(id)) coveredCount++;
            }

            var report = new UseCaseCoverageReport(coveredCount, suc.Transitions.Count, pairs, outcomeEntries);
            return (report, coveredTids);
        }
        else
        {
            if (ui is not null)
            {
                var uiGraph = context.GetUiGraph(ui);
                // 1-switch for state machines applies to concrete inter-screen transitions (from != "*" && to != "*" && from != to)
                // to avoid combinatorial explosion with global "*" internal/local transitions.
                var concreteScope = new List<ScreenTransition>();
                foreach (var t in ui.Transitions)
                {
                    if (scopeSet!.Contains(t.Id) && t.IsConcreteInterScreen)
                        concreteScope.Add(t);
                }

                string ScreenName(string id) => uiGraph.ScreensById.TryGetValue(id, out var sc) ? sc.Name : id;
                string TrLabel(ScreenTransition tr) => $"{ScreenName(tr.From)} → {ScreenName(tr.To)}（{tr.Event}）";

                pairs = BuildTransitionPairs(
                    concreteScope,
                    t => t.Id,
                    t => t.From,
                    t => t.To,
                    TrLabel,
                    ScreenName,
                    coveredPairMap,
                    excludedMap);
            }
            else
            {
                pairs = [];
            }

            var coveredCount = 0;
            foreach (var id in coveredTids)
            {
                if (scopeSet!.Contains(id)) coveredCount++;
            }

            var report = new UseCaseCoverageReport(coveredCount, scopeSet!.Count, pairs, outcomeEntries);
            return (report, coveredTids);
        }
    }

    public static BusinessCrossCoverageReport EvaluateBusinessCrossCoverage(BizSpecModel model) =>
        EvaluateBusinessCrossCoverage(new ModelAnalysisContext(model));

    internal static BusinessCrossCoverageReport EvaluateBusinessCrossCoverage(ModelAnalysisContext context)
    {
        var model = context.Model;
        var tasksById = context.TasksById;
        var objectsById = context.ObjectsById;
        var orderedBucs = model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal).ToList();

        var bucAnalyses = new List<(
            BusinessUseCase Buc,
            BusinessFlowGraph Graph,
            HashSet<string> TaskIds,
            List<(BusinessScenario Scenario, ScenarioFlowAnalysis Analysis)> Scenarios)>(orderedBucs.Count);

        var bucsByTaskId = new Dictionary<string, List<BusinessUseCase>>(StringComparer.Ordinal);
        var scenarioNameBucs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var buc in orderedBucs)
        {
            var graph = context.GetBusinessGraph(buc);
            var taskIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in buc.Nodes)
            {
                if (n.Kind == "task" && !string.IsNullOrEmpty(n.Task) && taskIds.Add(n.Task))
                {
                    if (!bucsByTaskId.TryGetValue(n.Task, out var blist))
                    {
                        blist = [];
                        bucsByTaskId[n.Task] = blist;
                    }
                    blist.Add(buc);
                }
            }
            var scenarioAnalyses = new List<(BusinessScenario Scenario, ScenarioFlowAnalysis Analysis)>(buc.Scenarios.Count);
            foreach (var sc in buc.Scenarios)
            {
                scenarioAnalyses.Add((sc, context.AnalyzeBusinessScenario(buc, sc, computeCausalTaskPairs: true)));
                if (!scenarioNameBucs.TryGetValue(sc.Name, out var bucSet))
                {
                    bucSet = new HashSet<string>(StringComparer.Ordinal);
                    scenarioNameBucs[sc.Name] = bucSet;
                }
                bucSet.Add(buc.Id);
            }
            bucAnalyses.Add((buc, graph, taskIds, scenarioAnalyses));
        }

        string FormatScenarioLabel(BusinessUseCase buc, BusinessScenario sc) =>
            scenarioNameBucs.TryGetValue(sc.Name, out var set) && set.Count > 1
                ? $"{buc.Name}: {sc.Name}"
                : sc.Name;

        // Task outcome lookup for state reachability
        var outcomeLookup = new Dictionary<(string TaskId, string OutcomeId), TaskOutcome>();
        foreach (var task in model.Tasks)
        {
            foreach (var oc in task.Outcomes)
            {
                outcomeLookup.TryAdd((task.Id, oc.Id), oc);
            }
        }

        // Single pass over all valid business scenarios for both Def-Use and state reachability
        var coveredByTaskPair = new Dictionary<(string Writer, string Reader), (List<BusinessUseCase> Bucs, HashSet<string> BucIds, UniqueTupleScenarioList Scenarios)>();
        var reachedMap = new Dictionary<(string Obj, string Axis, string State), UniqueTupleScenarioList>();

        void RecordState(string obj, string axis, string state, (string BucId, string ScenarioId) key, string label)
        {
            var mapKey = (obj, axis, state);
            if (!reachedMap.TryGetValue(mapKey, out var bucket))
            {
                bucket = new UniqueTupleScenarioList();
                reachedMap[mapKey] = bucket;
            }
            bucket.Add(key, label);
        }

        foreach (var entry in bucAnalyses)
        {
            foreach (var (sc, analysis) in entry.Scenarios)
            {
                if (analysis.Errors.Count > 0) continue;
                var scKey = (entry.Buc.Id, sc.Id);
                var scLabel = FormatScenarioLabel(entry.Buc, sc);

                if (analysis.CausalTaskPairs is not null)
                {
                    foreach (var pair in analysis.CausalTaskPairs)
                    {
                        if (!coveredByTaskPair.TryGetValue(pair, out var bucket))
                        {
                            bucket = ([], new HashSet<string>(StringComparer.Ordinal), new UniqueTupleScenarioList());
                            coveredByTaskPair[pair] = bucket;
                        }
                        if (bucket.BucIds.Add(entry.Buc.Id)) bucket.Bucs.Add(entry.Buc);
                        bucket.Scenarios.Add(scKey, scLabel);
                    }
                }

                foreach (var tid in analysis.ExecutedTransitions)
                {
                    if (!entry.Graph.Transitions.TryGetValue(tid, out var tr)) continue;
                    if (entry.Graph.Nodes.TryGetValue(tr.From, out var fn)
                        && fn.Kind == "task"
                        && fn.Task is not null
                        && !string.IsNullOrWhiteSpace(tr.Outcome)
                        && outcomeLookup.TryGetValue((fn.Task, tr.Outcome), out var oc))
                    {
                        foreach (var ch in oc.StateChanges)
                        {
                            RecordState(ch.Object, ch.Axis, ch.State, scKey, scLabel);
                        }
                    }
                    if (entry.Graph.Nodes.TryGetValue(tr.To, out var tn) && tn.Kind == "end")
                    {
                        foreach (var ch in tn.StateChanges)
                        {
                            RecordState(ch.Object, ch.Axis, ch.State, scKey, scLabel);
                        }
                    }
                }
            }
        }

        var writersByObject = new Dictionary<string, (List<BusinessTask> List, HashSet<string> Ids)>(StringComparer.Ordinal);
        var readersByObject = new Dictionary<string, (List<BusinessTask> List, HashSet<string> Ids)>(StringComparer.Ordinal);
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            foreach (var objRef in task.Objects)
            {
                var isWrite = objRef.Access.Contains("create", StringComparer.Ordinal)
                    || objRef.Access.Contains("update", StringComparer.Ordinal);
                var isRead = objRef.Access.Contains("read", StringComparer.Ordinal);
                if (isWrite)
                {
                    if (!writersByObject.TryGetValue(objRef.Object, out var bucket))
                    {
                        bucket = ([], new HashSet<string>(StringComparer.Ordinal));
                        writersByObject[objRef.Object] = bucket;
                    }
                    if (bucket.Ids.Add(task.Id)) bucket.List.Add(task);
                }
                if (isRead)
                {
                    if (!readersByObject.TryGetValue(objRef.Object, out var bucket))
                    {
                        bucket = ([], new HashSet<string>(StringComparer.Ordinal));
                        readersByObject[objRef.Object] = bucket;
                    }
                    if (bucket.Ids.Add(task.Id)) bucket.List.Add(task);
                }
            }
        }

        var defUseEntries = new List<ObjectDefUseEntry>();
        var seenObjects = new HashSet<string>(StringComparer.Ordinal);
        var objectOrder = new List<string>(model.Objects.Count + writersByObject.Count);
        foreach (var o in model.Objects)
        {
            if (seenObjects.Add(o.Id)) objectOrder.Add(o.Id);
        }
        foreach (var k in writersByObject.Keys)
        {
            if (seenObjects.Add(k)) objectOrder.Add(k);
        }

        foreach (var objId in objectOrder)
        {
            if (!writersByObject.TryGetValue(objId, out var writers) || !readersByObject.TryGetValue(objId, out var readers))
                continue;
            var objName = objectsById.TryGetValue(objId, out var bo) ? bo.Name : objId;
            foreach (var wTask in writers.List)
            {
                foreach (var rTask in readers.List)
                {
                    if (string.Equals(wTask.Id, rTask.Id, StringComparison.Ordinal)) continue;
                    var taskPair = (wTask.Id, rTask.Id);
                    if (coveredByTaskPair.TryGetValue(taskPair, out var hit))
                    {
                        var bucName = string.Join("、", hit.Bucs.Select(b => b.Name));
                        defUseEntries.Add(new ObjectDefUseEntry(
                            objId, objName,
                            wTask.Id, wTask.Name,
                            rTask.Id, rTask.Name,
                            bucName,
                            true,
                            hit.Scenarios.Names));
                    }
                    else
                    {
                        var sharedNames = new List<string>();
                        if (bucsByTaskId.TryGetValue(wTask.Id, out var wBucs)
                            && bucsByTaskId.TryGetValue(rTask.Id, out var rBucs))
                        {
                            var rSet = new HashSet<BusinessUseCase>(rBucs, ReferenceEqualityComparer.Instance);
                            foreach (var b in wBucs)
                            {
                                if (rSet.Contains(b)) sharedNames.Add(b.Name);
                            }
                        }
                        var bucName = sharedNames.Count > 0
                            ? string.Join("、", sharedNames)
                            : "（BUC未統合）";
                        defUseEntries.Add(new ObjectDefUseEntry(
                            objId, objName,
                            wTask.Id, wTask.Name,
                            rTask.Id, rTask.Name,
                            bucName,
                            false,
                            []));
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
                    IReadOnlyList<string> coveredBy = reachedMap.TryGetValue(key, out var bucket)
                        ? bucket.Names
                        : [];
                    stateEntries.Add(new ObjectStateReachEntry(
                        obj.Name,
                        axis.Name,
                        st.Name,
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
    public static ProductCoverageSummary EvaluateProductCoverage(BizSpecModel model) =>
        EvaluateProductCoverage(new ModelAnalysisContext(model));

    internal static ProductCoverageSummary EvaluateProductCoverage(ModelAnalysisContext context)
    {
        var model = context.Model;
        var transitionCovered = new Dictionary<(int Kind, string ScopeA, string ScopeB, string Tid), bool>();
        var pairStatus = new Dictionary<(int Kind, string ScopeA, string ScopeB, string First, string Second), PairCoverageStatus>();

        void RecordTransition((int Kind, string ScopeA, string ScopeB, string Tid) key, bool covered)
        {
            if (transitionCovered.TryGetValue(key, out var existing))
            {
                if (covered && !existing) transitionCovered[key] = true;
            }
            else
            {
                transitionCovered[key] = covered;
            }
        }

        void RecordPair((int Kind, string ScopeA, string ScopeB, string First, string Second) key, PairCoverageStatus status)
        {
            if (!pairStatus.TryGetValue(key, out var existing))
            {
                pairStatus[key] = status;
                return;
            }
            if (existing == PairCoverageStatus.Covered || status == PairCoverageStatus.Covered)
                pairStatus[key] = PairCoverageStatus.Covered;
            else if (existing == PairCoverageStatus.Uncovered || status == PairCoverageStatus.Uncovered)
                pairStatus[key] = PairCoverageStatus.Uncovered;
            else
                pairStatus[key] = PairCoverageStatus.Excluded;
        }

        static void AggregatePairs<TTransition>(
            IReadOnlyList<TTransition> transitions,
            Func<TTransition, string> getId,
            Func<TTransition, string> getFrom,
            Func<TTransition, string> getTo,
            HashSet<(string First, string Second)> coveredPairs,
            HashSet<(string First, string Second)> excludedPairs,
            int kind,
            string scopeA,
            string scopeB,
            Action<(int, string, string, string, string), PairCoverageStatus> recordPair)
        {
            var byFrom = GroupByFrom(transitions, getFrom);
            foreach (var first in transitions)
            {
                if (!byFrom.TryGetValue(getTo(first), out var seconds)) continue;
                var firstId = getId(first);
                foreach (var second in seconds)
                {
                    var secondId = getId(second);
                    var pkey = (firstId, secondId);
                    var status = coveredPairs.Contains(pkey) ? PairCoverageStatus.Covered
                        : excludedPairs.Contains(pkey) ? PairCoverageStatus.Excluded
                        : PairCoverageStatus.Uncovered;
                    recordPair((kind, scopeA, scopeB, firstId, secondId), status);
                }
            }
        }

        foreach (var buc in model.BusinessUseCases)
        {
            var coveredTids = new HashSet<string>(StringComparer.Ordinal);
            var coveredPairs = new HashSet<(string First, string Second)>();
            foreach (var sc in buc.Scenarios)
            {
                var sim = context.AnalyzeBusinessScenario(buc, sc);
                if (sim.Errors.Count > 0) continue;
                foreach (var tid in sim.ExecutedTransitions) coveredTids.Add(tid);
                foreach (var p in sim.CausalPairs) coveredPairs.Add(p);
            }
            var excludedPairs = BuildExcludedSet(buc.ExcludedPairs);
            foreach (var tr in buc.Transitions)
            {
                RecordTransition((0, buc.Id, "", tr.Id), coveredTids.Contains(tr.Id));
            }
            AggregatePairs(buc.Transitions, t => t.Id, t => t.From, t => t.To, coveredPairs, excludedPairs, 0, buc.Id, "", RecordPair);
        }

        foreach (var sys in model.Systems)
        {
            foreach (var suc in sys.SystemUseCases)
            {
                var ui = context.ResolveUi(sys, suc);
                var scopeSet = suc.Kind == "user" ? suc.Scope.ToHashSet(StringComparer.Ordinal) : null;
                var coveredTids = new HashSet<string>(StringComparer.Ordinal);
                var coveredPairs = new HashSet<(string First, string Second)>();
                foreach (var sc in suc.Scenarios)
                {
                    var analysis = context.AnalyzeSystemScenario(sys, suc, sc, ui, scopeSet);
                    if (analysis.Errors.Count > 0) continue;
                    foreach (var tid in analysis.ExecutedTransitions) coveredTids.Add(tid);
                    foreach (var p in analysis.CausalPairs) coveredPairs.Add(p);
                }
                var excludedPairs = BuildExcludedSet(suc.ExcludedPairs);

                if (suc.Kind == "service")
                {
                    foreach (var tr in suc.Transitions)
                    {
                        RecordTransition((1, sys.Id, suc.Id, tr.Id), coveredTids.Contains(tr.Id));
                    }
                    AggregatePairs(suc.Transitions, t => t.Id, t => t.From, t => t.To, coveredPairs, excludedPairs, 1, sys.Id, suc.Id, RecordPair);
                }
                else
                {
                    var uiId = suc.Ui ?? "";
                    foreach (var tid in scopeSet!)
                    {
                        RecordTransition((2, sys.Id, uiId, tid), coveredTids.Contains(tid));
                    }
                    if (ui is not null)
                    {
                        var concreteScope = new List<ScreenTransition>();
                        foreach (var t in ui.Transitions)
                        {
                            if (scopeSet.Contains(t.Id) && t.IsConcreteInterScreen)
                                concreteScope.Add(t);
                        }
                        AggregatePairs(concreteScope, t => t.Id, t => t.From, t => t.To, coveredPairs, excludedPairs, 2, sys.Id, uiId, RecordPair);
                    }
                }
            }
        }

        var covTr = 0;
        foreach (var v in transitionCovered.Values) if (v) covTr++;
        int covPair = 0, exPair = 0, uncovPair = 0;
        foreach (var s in pairStatus.Values)
        {
            switch (s)
            {
                case PairCoverageStatus.Covered: covPair++; break;
                case PairCoverageStatus.Excluded: exPair++; break;
                default: uncovPair++; break;
            }
        }
        return new ProductCoverageSummary(covTr, transitionCovered.Count, covPair, exPair, uncovPair);
    }

    /// <summary>
    /// 画面仕様の入力チェックごとに、違反する入力値（violates）でそれを確かめるシナリオを集める（ADR-47）。
    /// 並びはシステム、ユーザーインターフェースの画面、画面項目の記述順とする。
    /// </summary>
    public static InputValidationCoverageReport EvaluateInputValidationCoverage(BizSpecModel model) =>
        EvaluateInputValidationCoverage(new ModelAnalysisContext(model));

    internal static InputValidationCoverageReport EvaluateInputValidationCoverage(ModelAnalysisContext context)
    {
        var entries = new List<InputValidationEntry>();
        foreach (var sys in context.Model.Systems)
        {
            var sucsByUi = new Dictionary<string, List<SystemUseCase>>(StringComparer.Ordinal);
            foreach (var suc in sys.SystemUseCases)
            {
                if (suc.Kind == "user" && !string.IsNullOrEmpty(suc.Ui))
                {
                    if (!sucsByUi.TryGetValue(suc.Ui, out var list))
                    {
                        list = [];
                        sucsByUi[suc.Ui] = list;
                    }
                    list.Add(suc);
                }
            }
            foreach (var list in sucsByUi.Values)
            {
                list.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            }

            foreach (var ui in sys.UserInterfaces)
            {
                var confirmations = new Dictionary<(string Screen, string Item, string Validation), List<(SystemUseCase, SystemScenario)>>();
                if (sucsByUi.TryGetValue(ui.Id, out var userSucs))
                {
                    foreach (var suc in userSucs)
                    {
                        var scopeSet = suc.Scope.ToHashSet(StringComparer.Ordinal);
                        foreach (var sc in suc.Scenarios)
                        {
                            if (context.AnalyzeSystemScenario(sys, suc, sc, ui, scopeSet).Errors.Count > 0) continue;
                            var inputAnalysis = context.AnalyzeScenarioInputs(sc, ui);
                            if (inputAnalysis.Errors.Count > 0) continue;
                            foreach (var input in inputAnalysis.Inputs)
                            {
                                if (input.Violates is null) continue;
                                var key = (input.ScreenId, input.Item.Id, input.Violates.Id);
                                if (!confirmations.TryGetValue(key, out var list))
                                {
                                    list = [];
                                    confirmations[key] = list;
                                }
                                if (list.Count == 0 || !ReferenceEquals(list[^1].Item2, sc))
                                {
                                    list.Add((suc, sc));
                                }
                            }
                        }
                    }
                }
                var uiGraph = context.GetUiGraph(ui);
                foreach (var screen in ui.Screens)
                {
                    if (!uiGraph.SpecIndexByScreenId.TryGetValue(screen.Id, out var specIndex)) continue;
                    foreach (var item in ModelValidator.FlattenItems(specIndex.Spec.Items))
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

    private static List<TransitionPairEntry> BuildTransitionPairs<TTransition>(
        IReadOnlyList<TTransition> transitions,
        Func<TTransition, string> getId,
        Func<TTransition, string> getFrom,
        Func<TTransition, string> getTo,
        Func<TTransition, string> formatLabel,
        Func<string, string> formatNodeName,
        Dictionary<(string First, string Second), UniqueScenarioList> coveredPairMap,
        Dictionary<(string First, string Second), (string Reason, int Index)> excludedMap)
    {
        var byFrom = GroupByFrom(transitions, getFrom);
        var labelCache = new Dictionary<string, string>(transitions.Count, StringComparer.Ordinal);
        foreach (var tr in transitions)
        {
            labelCache.TryAdd(getId(tr), formatLabel(tr));
        }

        var pairs = new List<TransitionPairEntry>();
        foreach (var first in transitions)
        {
            var viaNodeId = getTo(first);
            if (!byFrom.TryGetValue(viaNodeId, out var seconds)) continue;
            var firstId = getId(first);
            var firstLabel = labelCache[firstId];
            var viaLabel = formatNodeName(viaNodeId);
            foreach (var second in seconds)
            {
                var secondId = getId(second);
                var key = (firstId, secondId);
                IReadOnlyList<string> coveredBy = coveredPairMap.TryGetValue(key, out var bucket)
                    ? bucket.Names
                    : [];
                var (status, reason, exIdx) = ResolvePairStatus(coveredBy, excludedMap, key);
                pairs.Add(new TransitionPairEntry(
                    firstId,
                    firstLabel,
                    secondId,
                    labelCache[secondId],
                    viaLabel,
                    status,
                    coveredBy,
                    reason,
                    exIdx));
            }
        }
        return pairs;
    }

    private static Dictionary<string, List<TTransition>> GroupByFrom<TTransition>(
        IReadOnlyList<TTransition> transitions,
        Func<TTransition, string> getFrom)
    {
        var byFrom = new Dictionary<string, List<TTransition>>(StringComparer.Ordinal);
        foreach (var tr in transitions)
        {
            var from = getFrom(tr);
            if (!byFrom.TryGetValue(from, out var list))
            {
                list = [];
                byFrom[from] = list;
            }
            list.Add(tr);
        }
        return byFrom;
    }

    private static void AddUniqueScenario(
        Dictionary<(string First, string Second), UniqueScenarioList> map,
        (string First, string Second) key,
        string scenarioId,
        string scenarioName)
    {
        if (!map.TryGetValue(key, out var bucket))
        {
            bucket = new UniqueScenarioList();
            map[key] = bucket;
        }
        bucket.Add(scenarioId, scenarioName);
    }

    private static Dictionary<(string First, string Second), (string Reason, int Index)> BuildExcludedMap(
        IReadOnlyList<ExcludedTransitionPair> excludedPairs)
    {
        var map = new Dictionary<(string First, string Second), (string Reason, int Index)>(excludedPairs.Count);
        for (var i = 0; i < excludedPairs.Count; i++)
        {
            var ex = excludedPairs[i];
            map.TryAdd((ex.First, ex.Second), (ex.Reason, i));
        }
        return map;
    }

    private static HashSet<(string First, string Second)> BuildExcludedSet(
        IReadOnlyList<ExcludedTransitionPair> excludedPairs)
    {
        var set = new HashSet<(string First, string Second)>(excludedPairs.Count);
        foreach (var ex in excludedPairs) set.Add((ex.First, ex.Second));
        return set;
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

    private sealed class UniqueScenarioList
    {
        private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
        public List<string> Names { get; } = [];

        public void Add(string id, string name)
        {
            if (_ids.Add(id)) Names.Add(name);
        }
    }

    private sealed class UniqueTupleScenarioList
    {
        private readonly HashSet<(string, string)> _keys = [];
        public List<string> Names { get; } = [];

        public void Add((string, string) key, string name)
        {
            if (_keys.Add(key)) Names.Add(name);
        }
    }
}
