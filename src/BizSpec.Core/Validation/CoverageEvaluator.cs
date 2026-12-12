using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public static partial class CoverageEvaluator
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
            var scRoute = $"/business/use-cases/{buc.Id}/scenarios/{sc.Id}";
            foreach (var key in sim.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name, scRoute);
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

        var report = new UseCaseCoverageReport(coveredCount, buc.Transitions.Count, pairs, [])
        {
            UncoveredTransitions = buc.Transitions.Where(t => !coveredTids.Contains(t.Id))
                .ToDictionary(t => t.Id, TransitionLabel, StringComparer.Ordinal),
        };
        return (report, coveredTids);
    }

    internal static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateManualProcessCore(
        ModelAnalysisContext context, BusinessTask task)
    {
        var proc = task.Process;
        if (proc is null)
        {
            return (new UseCaseCoverageReport(0, 0, [], []), new HashSet<string>(StringComparer.Ordinal));
        }

        var coveredTids = new HashSet<string>(StringComparer.Ordinal);
        var coveredPairMap = new Dictionary<(string First, string Second), UniqueScenarioList>();
        var scenariosByOutcome = new Dictionary<string, UniqueScenarioList>(StringComparer.Ordinal);

        foreach (var sc in proc.Scenarios)
        {
            var analysis = context.AnalyzeManualScenario(task, sc);
            if (analysis.Errors.Count > 0) continue;

            foreach (var tid in analysis.ExecutedTransitions) coveredTids.Add(tid);
            var scRoute = $"/business/tasks/{task.Id}";
            foreach (var key in analysis.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name, scRoute);
            }
            if (!string.IsNullOrEmpty(analysis.Outcome))
            {
                if (!scenariosByOutcome.TryGetValue(analysis.Outcome, out var bucket))
                {
                    bucket = new UniqueScenarioList();
                    scenariosByOutcome[analysis.Outcome] = bucket;
                }
                bucket.Add(sc.Id, sc.Name, scRoute);
            }
        }

        var outcomeNames = new Dictionary<string, string>(task.Outcomes.Count, StringComparer.Ordinal);
        var outcomeEntries = new List<OutcomeCoverageEntry>(task.Outcomes.Count);
        foreach (var oc in task.Outcomes)
        {
            outcomeNames.TryAdd(oc.Id, oc.Name);
            IReadOnlyList<string> matched = scenariosByOutcome.TryGetValue(oc.Id, out var bucket) ? bucket.Names : [];
            IReadOnlyList<CoverageLinkRef> matchedLinks = bucket is not null ? bucket.Links : [];
            outcomeEntries.Add(new OutcomeCoverageEntry(oc.Id, oc.Name, matched.Count > 0, matched, matchedLinks));
        }

        var excludedMap = BuildExcludedMap(proc.ExcludedPairs);
        var graph = context.GetManualProcessGraph(task);
        string NodeName(string id) =>
            graph.Nodes.TryGetValue(id, out var n)
                ? n.FormatDisplayName(outcomeNames, includeEndOutcome: true)
                : id;
        string TrLabel(ServiceTransition tr)
        {
            var guard = string.IsNullOrWhiteSpace(tr.Guard) ? "" : $"［{tr.Guard}］";
            return $"{NodeName(tr.From)}{guard} → {NodeName(tr.To)}";
        }

        var pairs = BuildTransitionPairs(
            proc.Transitions,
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

        var report = new UseCaseCoverageReport(coveredCount, proc.Transitions.Count, pairs, outcomeEntries)
        {
            UncoveredTransitions = proc.Transitions.Where(t => !coveredTids.Contains(t.Id))
                .ToDictionary(t => t.Id, TrLabel, StringComparer.Ordinal),
        };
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
            var scRoute = $"/systems/{sys.Id}/use-cases/{suc.Id}/scenarios/{sc.Id}";
            foreach (var key in analysis.CausalPairs)
            {
                AddUniqueScenario(coveredPairMap, key, sc.Id, sc.Name, scRoute);
            }
            if (!string.IsNullOrEmpty(analysis.Outcome))
            {
                if (!scenariosByOutcome.TryGetValue(analysis.Outcome, out var bucket))
                {
                    bucket = new UniqueScenarioList();
                    scenariosByOutcome[analysis.Outcome] = bucket;
                }
                bucket.Add(sc.Id, sc.Name, scRoute);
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
                IReadOnlyList<CoverageLinkRef> matchedLinks = bucket is not null ? bucket.Links : [];
                outcomeEntries.Add(new OutcomeCoverageEntry(oc.Id, oc.Name, matched.Count > 0, matched, matchedLinks));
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

            var report = new UseCaseCoverageReport(coveredCount, suc.Transitions.Count, pairs, outcomeEntries)
            {
                UncoveredTransitions = suc.Transitions.Where(t => !coveredTids.Contains(t.Id))
                    .ToDictionary(t => t.Id, TrLabel, StringComparer.Ordinal),
            };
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

            var report = new UseCaseCoverageReport(coveredCount, scopeSet!.Count, pairs, outcomeEntries)
            {
                UncoveredTransitions = (ui?.Transitions ?? []).Where(t => scopeSet.Contains(t.Id) && !coveredTids.Contains(t.Id))
                    .ToDictionary(t => t.Id, t => t.Event, StringComparer.Ordinal),
            };
            return (report, coveredTids);
        }
    }

    /// <summary>
    /// プロダクト全体（ビジネスレイヤー・システムレイヤー統合）の網羅状況を集計する。
    /// ADR-24 に従い、共有される UI の画面遷移と連続2遷移ペアは UI ステートマシン全体（scope 外も含む）を分母として一度だけ数える。
    /// </summary>
    public static ProductCoverageSummary EvaluateProductCoverage(BizSpecModel model) =>
        EvaluateProductCoverage(new ModelAnalysisContext(model));

    internal static ProductCoverageSummary EvaluateProductCoverage(ModelAnalysisContext context)
    {
        var model = context.Model;

        int bizCovTr = 0, bizTotTr = 0, bizCovPair = 0, bizExPair = 0, bizUncovPair = 0;
        foreach (var buc in model.BusinessUseCases)
        {
            var (report, _) = context.GetBusinessCoverage(buc);
            bizCovTr += report.CoveredTransitions;
            bizTotTr += report.TotalTransitions;
            bizCovPair += report.CoveredPairs;
            bizExPair += report.ExcludedPairs;
            bizUncovPair += report.UncoveredPairs;
        }
        foreach (var task in model.Tasks)
        {
            if (task.Kind != "manual" || task.Process is null) continue;
            var (report, _) = context.GetManualProcessCoverage(task);
            bizCovTr += report.CoveredTransitions;
            bizTotTr += report.TotalTransitions;
            bizCovPair += report.CoveredPairs;
            bizExPair += report.ExcludedPairs;
            bizUncovPair += report.UncoveredPairs;
        }
        var bizSummary = new LayerCoverageSummary(bizCovTr, bizTotTr, bizCovPair, bizExPair, bizUncovPair);

        int sysCovTr = 0, sysTotTr = 0, sysCovPair = 0, sysExPair = 0, sysUncovPair = 0;
        foreach (var sys in model.Systems)
        {
            foreach (var ui in sys.UserInterfaces)
            {
                var (uiReport, _) = context.GetUiCoverage(sys, ui);
                var cov = uiReport.Coverage;
                sysCovTr += cov.CoveredTransitions;
                sysTotTr += cov.TotalTransitions;
                sysCovPair += cov.CoveredPairs;
                sysExPair += cov.ExcludedPairs;
                sysUncovPair += cov.UncoveredPairs;
            }
            foreach (var suc in sys.SystemUseCases)
            {
                if (suc.Kind != "service") continue;
                var (report, _) = context.GetSystemCoverage(sys, suc);
                sysCovTr += report.CoveredTransitions;
                sysTotTr += report.TotalTransitions;
                sysCovPair += report.CoveredPairs;
                sysExPair += report.ExcludedPairs;
                sysUncovPair += report.UncoveredPairs;
            }
        }
        var sysSummary = new LayerCoverageSummary(sysCovTr, sysTotTr, sysCovPair, sysExPair, sysUncovPair);

        return new ProductCoverageSummary(
            bizCovTr + sysCovTr,
            bizTotTr + sysTotTr,
            bizCovPair + sysCovPair,
            bizExPair + sysExPair,
            bizUncovPair + sysUncovPair,
            bizSummary,
            sysSummary);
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
                IReadOnlyList<CoverageLinkRef> coveredLinks = bucket is not null ? bucket.Links : [];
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
                    exIdx,
                    viaNodeId,
                    coveredLinks));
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
        string scenarioName,
        string scenarioRoute)
    {
        if (!map.TryGetValue(key, out var bucket))
        {
            bucket = new UniqueScenarioList();
            map[key] = bucket;
        }
        bucket.Add(scenarioId, scenarioName, scenarioRoute);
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
        public List<CoverageLinkRef> Links { get; } = [];

        public void Add(string id, string name, string route)
        {
            if (_ids.Add(id))
            {
                Names.Add(name);
                Links.Add(new CoverageLinkRef(name, route));
            }
        }
    }
}
