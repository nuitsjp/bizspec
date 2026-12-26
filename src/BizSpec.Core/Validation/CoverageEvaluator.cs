using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public static partial class CoverageEvaluator
{
    public static UseCaseCoverageReport EvaluateBusinessUseCase(BizSpecModel model, BusinessUseCase buc) =>
        EvaluateBusinessUseCaseCore(new ModelAnalysisContext(model), buc).Report;

    internal static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateBusinessUseCaseCore(
        ModelAnalysisContext context, BusinessUseCase buc)
    {
        var graph = context.GetBusinessGraph(buc);
        var coverage = new ScenarioCoverage();
        foreach (var scenario in buc.Scenarios)
            coverage.Add(scenario, context.AnalyzeBusinessScenario(buc, scenario),
                $"/business/use-cases/{buc.Id}/scenarios/{scenario.Id}");

        return coverage.Flow(buc.Transitions, buc.ExcludedPairs, graph.Labels(context.TasksById));
    }

    internal static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateManualProcessCore(
        ModelAnalysisContext context, BusinessTask task)
    {
        var proc = task.Process;
        if (proc is null)
        {
            return (new UseCaseCoverageReport(0, 0, [], []), new HashSet<string>(StringComparer.Ordinal));
        }

        var coverage = new ScenarioCoverage();
        foreach (var scenario in proc.Scenarios)
            coverage.Add(scenario, context.AnalyzeManualScenario(task, scenario), $"/business/tasks/{task.Id}");

        return coverage.Flow(proc.Transitions, proc.ExcludedPairs, context.GetManualProcessGraph(task).Labels(task), task);
    }

    public static UseCaseCoverageReport EvaluateSystemUseCase(BizSpecModel model, SystemDefinition sys, SystemUseCase suc) =>
        EvaluateSystemUseCaseCore(new ModelAnalysisContext(model), sys, suc).Report;

    internal static (UseCaseCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateSystemUseCaseCore(
        ModelAnalysisContext context, SystemDefinition sys, SystemUseCase suc)
    {
        var ui = context.ResolveUi(sys, suc);
        var scope = suc.Kind == "user" ? context.GetScope(suc) : null;
        var coverage = new ScenarioCoverage();
        foreach (var scenario in suc.Scenarios)
            coverage.Add(scenario, context.AnalyzeSystemScenario(sys, suc, scenario, ui, scope),
                $"/systems/{sys.Id}/use-cases/{suc.Id}/scenarios/{scenario.Id}");

        var task = context.TasksById.GetValueOrDefault(suc.Refines);
        if (suc.Kind == "service")
            return coverage.Flow(suc.Transitions, suc.ExcludedPairs, context.GetServiceGraph(suc).Labels(task), task);

        return coverage.UserInterface(ui is null ? null : context.GetUiGraph(ui), scope!, suc.ExcludedPairs, task);
    }

    // シナリオで通った遷移とその組を数え、作業結果がある場合は結果ごとに確認シナリオを集める。
    private sealed class ScenarioCoverage
    {
        private readonly HashSet<string> _transitions = new(StringComparer.Ordinal);
        private readonly Dictionary<(string First, string Second), UniqueScenarioList> _pairs = [];
        private readonly Dictionary<string, UniqueScenarioList> _outcomes = new(StringComparer.Ordinal);

        public void Add(Scenario scenario, ScenarioFlowAnalysis analysis, string route)
        {
            if (analysis.Errors.Count > 0) return;
            _transitions.UnionWith(analysis.ExecutedTransitions);
            foreach (var pair in analysis.CausalPairs)
                AddUniqueScenario(_pairs, pair, scenario.Id, scenario.Name, route);

            if (string.IsNullOrEmpty(analysis.Outcome)) return;
            if (!_outcomes.TryGetValue(analysis.Outcome, out var bucket))
                _outcomes[analysis.Outcome] = bucket = new UniqueScenarioList();
            bucket.Add(scenario.Id, scenario.Name, route);
        }

        private List<OutcomeCoverageEntry> Outcomes(BusinessTask? task)
        {
            var entries = new List<OutcomeCoverageEntry>();
            foreach (var outcome in task?.Outcomes ?? [])
            {
                var bucket = _outcomes.GetValueOrDefault(outcome.Id);
                entries.Add(new(outcome.Id, outcome.Name, bucket is not null, bucket?.Names ?? [], bucket?.Links ?? []));
            }
            return entries;
        }

        public (UseCaseCoverageReport, HashSet<string>) Flow<T>(
            IReadOnlyList<T> transitions, IReadOnlyList<ExcludedTransitionPair> exclusions,
            (Func<string, string> Node, Func<T, string> Transition) labels, BusinessTask? task = null)
            where T : ITransition
        {
            var pairs = BuildTransitionPairs(transitions, labels.Transition, labels.Node, _pairs, BuildExcludedMap(exclusions));
            var uncovered = transitions.Where(t => !_transitions.Contains(t.Id))
                .ToDictionary(t => t.Id, labels.Transition, StringComparer.Ordinal);
            var report = new UseCaseCoverageReport(transitions.Count - uncovered.Count, transitions.Count, pairs, Outcomes(task))
            {
                UncoveredTransitions = uncovered,
            };
            return (report, _transitions);
        }

        public (UseCaseCoverageReport, HashSet<string>) UserInterface(UiFlowGraph? graph, HashSet<string> scope,
            IReadOnlyList<ExcludedTransitionPair> exclusions, BusinessTask? task)
        {
            // 画面間の連続2遷移には、全画面共通の遷移と同じ画面にとどまる遷移を含めない。
            var transitions = graph?.Ui.Transitions.Where(t => scope.Contains(t.Id)).ToList() ?? [];
            List<TransitionPairEntry> pairs = graph is null ? [] : BuildTransitionPairs(
                transitions.Where(t => t.IsConcreteInterScreen).ToList(),
                graph.TransitionLabel, graph.ScreenName, _pairs, BuildExcludedMap(exclusions));
            var report = new UseCaseCoverageReport(_transitions.Count(scope.Contains), scope.Count, pairs, Outcomes(task))
            {
                UncoveredTransitions = transitions.Where(t => !_transitions.Contains(t.Id))
                    .ToDictionary(t => t.Id, t => t.Event, StringComparer.Ordinal),
            };
            return (report, _transitions);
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

        var business = Summarize(context.Tests.Suites
            .Where(suite => suite is BusinessTests or ManualTests).Select(suite => suite.Coverage));
        var system = Summarize(model.Systems.SelectMany(sys =>
            sys.UserInterfaces.Select(ui => context.GetUiCoverage(sys, ui).Report.Coverage)
                .Concat(sys.SystemUseCases.Where(suc => suc.Kind == "service")
                    .Select(suc => context.GetSystemCoverage(sys, suc).Report))));

        return new ProductCoverageSummary(
            business.CoveredTransitions + system.CoveredTransitions,
            business.TotalTransitions + system.TotalTransitions,
            business.CoveredPairs + system.CoveredPairs,
            business.ExcludedPairs + system.ExcludedPairs,
            business.UncoveredPairs + system.UncoveredPairs,
            business, system);

        static LayerCoverageSummary Summarize(IEnumerable<UseCaseCoverageReport> reports)
        {
            int covered = 0, total = 0, pairs = 0, excluded = 0, uncovered = 0;
            foreach (var report in reports)
            {
                covered += report.CoveredTransitions;
                total += report.TotalTransitions;
                pairs += report.CoveredPairs;
                excluded += report.ExcludedPairs;
                uncovered += report.UncoveredPairs;
            }
            return new(covered, total, pairs, excluded, uncovered);
        }
    }

    private static List<TransitionPairEntry> BuildTransitionPairs<TTransition>(
        IReadOnlyList<TTransition> transitions,
        Func<TTransition, string> formatLabel,
        Func<string, string> formatNodeName,
        Dictionary<(string First, string Second), UniqueScenarioList> coveredPairMap,
        Dictionary<(string First, string Second), (string Reason, int Index)> excludedMap) where TTransition : ITransition
    {
        var byFrom = transitions.ToLookup(t => t.From, StringComparer.Ordinal);
        var labelCache = new Dictionary<string, string>(transitions.Count, StringComparer.Ordinal);
        foreach (var tr in transitions)
        {
            labelCache.TryAdd(tr.Id, formatLabel(tr));
        }

        var pairs = new List<TransitionPairEntry>();
        foreach (var first in transitions)
        {
            var viaNodeId = first.To;
            if (!byFrom.Contains(viaNodeId)) continue;
            var firstId = first.Id;
            var firstLabel = labelCache[firstId];
            var viaLabel = formatNodeName(viaNodeId);
            foreach (var second in byFrom[viaNodeId])
            {
                var secondId = second.Id;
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
