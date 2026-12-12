using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public enum PairCoverageStatus
{
    Covered,
    Excluded,
    Uncovered,
}

public sealed record CoverageLinkRef(string Name, string Route);

public sealed record TransitionPairEntry(
    string FirstId,
    string FirstLabel,
    string SecondId,
    string SecondLabel,
    string ViaNodeLabel,
    PairCoverageStatus Status,
    IReadOnlyList<string> CoveredByScenarios,
    string? ExclusionReason,
    int? ExclusionIndex,
    string? ViaNodeId = null,
    IReadOnlyList<CoverageLinkRef>? CoveredByLinks = null);

public sealed record OutcomeCoverageEntry(
    string OutcomeId,
    string OutcomeName,
    bool Covered,
    IReadOnlyList<string> CoveredByScenarios,
    IReadOnlyList<CoverageLinkRef>? CoveredByLinks = null);

public sealed record UseCaseCoverageReport
{
    public IReadOnlyDictionary<string, string> UncoveredTransitions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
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

/// <summary>
/// 作業の判断規則（決定表）のルール1件と、それを確かめるシナリオ（ADR-64）。
/// 確認シナリオがあれば確認済み、なくて理由付きで対象外にしていれば対象外、どちらでもなければ未確認とする。
/// </summary>
public sealed record DecisionRuleEntry(
    BusinessTask Task,
    DecisionTable Table,
    DecisionRule Rule,
    int RuleIndex,
    string OutcomeName,
    IReadOnlyList<CoverageLinkRef> ConfirmedBy)
{
    public PairCoverageStatus Status =>
        ConfirmedBy.Count > 0 ? PairCoverageStatus.Covered
        : !string.IsNullOrWhiteSpace(Rule.Excluded) ? PairCoverageStatus.Excluded
        : PairCoverageStatus.Uncovered;
}

public sealed record DecisionRuleCoverageReport
{
    public IReadOnlyList<DecisionRuleEntry> Entries { get; }
    public int Covered { get; }
    public int Excluded { get; }
    public int Uncovered => EffectiveTotal - Covered;
    public int EffectiveTotal => Entries.Count - Excluded;

    public DecisionRuleCoverageReport(IReadOnlyList<DecisionRuleEntry> Entries)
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

    public DecisionRuleCoverageReport ForTask(string taskId) =>
        new(Entries.Where(e => string.Equals(e.Task.Id, taskId, StringComparison.Ordinal)).ToList());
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

public sealed record LayerCoverageSummary(
    int CoveredTransitions,
    int TotalTransitions,
    int CoveredPairs,
    int ExcludedPairs,
    int UncoveredPairs)
{
    public int EffectiveTotalPairs => CoveredPairs + UncoveredPairs;
}

public sealed record UiCoverageReport(
    UseCaseCoverageReport Coverage,
    IReadOnlyList<ScreenTransition> UnscopedTransitions,
    IReadOnlyList<Screen> UnscopedScreens);

public sealed record ProductCoverageSummary(
    int CoveredTransitions,
    int TotalTransitions,
    int CoveredPairs,
    int ExcludedPairs,
    int UncoveredPairs,
    LayerCoverageSummary? Business = null,
    LayerCoverageSummary? System = null)
{
    public int EffectiveTotalPairs => CoveredPairs + UncoveredPairs;
    [global::System.Text.Json.Serialization.JsonIgnore]
    public LayerCoverageSummary BusinessLayer => Business ?? new(0, 0, 0, 0, 0);
    [global::System.Text.Json.Serialization.JsonIgnore]
    public LayerCoverageSummary SystemLayer => System ?? new(0, 0, 0, 0, 0);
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
    /// 作業の判断規則（決定表）のルール行ごとに、確認シナリオ（システムシナリオ・ビジネスシナリオ）を集計する（ADR-64）。
    /// </summary>
    public static DecisionRuleCoverageReport EvaluateDecisionRuleCoverage(BizSpecModel model) =>
        EvaluateDecisionRuleCoverage(new ModelAnalysisContext(model));

    internal static DecisionRuleCoverageReport EvaluateDecisionRuleCoverage(ModelAnalysisContext context)
    {
        var model = context.Model;
        var confirmedByRule = new Dictionary<(string TaskId, string RuleId), UniqueScenarioList>();

        void Record(string taskId, string ruleId, string key, string name, string route)
        {
            var mapKey = (taskId, ruleId);
            if (!confirmedByRule.TryGetValue(mapKey, out var bucket))
            {
                bucket = new UniqueScenarioList();
                confirmedByRule[mapKey] = bucket;
            }
            bucket.Add(key, name, route);
        }

        // マニュアル作業の内部手順シナリオによる確認
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.Kind != "manual" || task.Process is null || task.DecisionTable is null) continue;
            var rulesById = task.DecisionTable.Rules.ToFirstById(r => r.Id);
            foreach (var sc in task.Process.Scenarios)
            {
                if (sc.Rules.Count == 0) continue;
                var analysis = context.AnalyzeManualScenario(task, sc);
                if (analysis.Errors.Count > 0) continue;
                var scRoute = $"/business/tasks/{task.Id}";
                foreach (var ruleId in sc.Rules)
                {
                    if (!rulesById.TryGetValue(ruleId, out var rule)) continue;
                    if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal)) continue;
                    Record(task.Id, ruleId, $"manual:{task.Id}/{sc.Id}", sc.Name, scRoute);
                }
            }
        }

        // システムシナリオによる確認
        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                if (!context.TasksById.TryGetValue(suc.Refines, out var task) || task.DecisionTable is null) continue;
                var rulesById = task.DecisionTable.Rules.ToFirstById(r => r.Id);
                var targetUi = context.ResolveUi(sys, suc);
                var scopeSet = targetUi is not null ? suc.Scope.ToHashSet(StringComparer.Ordinal) : null;
                foreach (var sc in suc.Scenarios)
                {
                    if (sc.Rules.Count == 0) continue;
                    var analysis = context.AnalyzeSystemScenario(sys, suc, sc, targetUi, scopeSet);
                    if (analysis.Errors.Count > 0) continue;
                    var scRoute = $"/systems/{sys.Id}/use-cases/{suc.Id}/scenarios/{sc.Id}";
                    foreach (var ruleId in sc.Rules)
                    {
                        if (!rulesById.TryGetValue(ruleId, out var rule)) continue;
                        if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal)) continue;
                        Record(task.Id, ruleId, $"sys:{sys.Id}/{suc.Id}/{sc.Id}", sc.Name, scRoute);
                    }
                }
            }
        }

        // ビジネスシナリオによる確認
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            var graph = context.GetBusinessGraph(buc);
            foreach (var sc in buc.Scenarios)
            {
                if (sc.Rules.Count == 0) continue;
                var analysis = context.AnalyzeBusinessScenario(buc, sc);
                if (analysis.Errors.Count > 0) continue;
                var executedOutcomes = new HashSet<(string TaskId, string OutcomeId)>();
                foreach (var tid in analysis.ExecutedTransitions)
                {
                    if (!graph.Transitions.TryGetValue(tid, out var tr)) continue;
                    if (!string.IsNullOrEmpty(tr.Outcome)
                        && graph.Nodes.TryGetValue(tr.From, out var fromNode)
                        && fromNode.Kind == "task"
                        && !string.IsNullOrEmpty(fromNode.Task))
                    {
                        executedOutcomes.Add((fromNode.Task, tr.Outcome));
                    }
                }
                var scRoute = $"/business/use-cases/{buc.Id}/scenarios/{sc.Id}";
                foreach (var ruleRef in sc.Rules)
                {
                    if (!context.TasksById.TryGetValue(ruleRef.Task, out var task) || task.DecisionTable is null) continue;
                    var rule = task.DecisionTable.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleRef.Rule, StringComparison.Ordinal));
                    if (rule is null) continue;
                    if (!executedOutcomes.Contains((task.Id, rule.Outcome))) continue;
                    Record(task.Id, rule.Id, $"biz:{buc.Id}/{sc.Id}", sc.Name, scRoute);
                }
            }
        }

        var entries = new List<DecisionRuleEntry>();
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.DecisionTable is null) continue;
            var outcomeNames = task.Outcomes.ToFirstById(o => o.Id);
            for (var i = 0; i < task.DecisionTable.Rules.Count; i++)
            {
                var rule = task.DecisionTable.Rules[i];
                var ocName = outcomeNames.TryGetValue(rule.Outcome, out var oc) ? oc.Name : rule.Outcome;
                IReadOnlyList<CoverageLinkRef> links = confirmedByRule.TryGetValue((task.Id, rule.Id), out var bucket)
                    ? bucket.Links
                    : [];
                entries.Add(new DecisionRuleEntry(task, task.DecisionTable, rule, i, ocName, links));
            }
        }
        return new DecisionRuleCoverageReport(entries);
    }

    /// <summary>
    /// ユーザーインターフェース（ステートマシン全体）の網羅状況を評価する。
    /// どのユーザーユースケースの scope にも属さない画面遷移・画面も分母に含めて集計する。
    /// </summary>
    public static UiCoverageReport EvaluateUserInterface(BizSpecModel model, SystemDefinition sys, UserInterface ui) =>
        EvaluateUserInterfaceCore(new ModelAnalysisContext(model), sys, ui).Report;

    internal static (UiCoverageReport Report, HashSet<string> CoveredTransitionIds) EvaluateUserInterfaceCore(
        ModelAnalysisContext context, SystemDefinition sys, UserInterface ui)
    {
        var uiGraph = context.GetUiGraph(ui);
        var userUseCases = sys.SystemUseCases
            .Where(u => u.Kind == "user" && string.Equals(u.Ui, ui.Id, StringComparison.Ordinal))
            .OrderBy(u => u.Id, StringComparer.Ordinal)
            .ToList();

        var scopedTids = new HashSet<string>(StringComparer.Ordinal);
        var coveredTids = new HashSet<string>(StringComparer.Ordinal);
        var coveredPairMap = new Dictionary<(string First, string Second), UniqueScenarioList>();
        var excludedReasonMap = new Dictionary<(string First, string Second), string>();
        var uncoveredInSomeUc = new HashSet<(string First, string Second)>();

        foreach (var suc in userUseCases)
        {
            var scopeSet = suc.Scope.ToHashSet(StringComparer.Ordinal);
            foreach (var tid in scopeSet) scopedTids.Add(tid);

            var sucCoveredPairs = new HashSet<(string First, string Second)>();
            foreach (var sc in suc.Scenarios)
            {
                var analysis = context.AnalyzeSystemScenario(sys, suc, sc, ui, scopeSet);
                if (analysis.Errors.Count > 0) continue;
                foreach (var tid in analysis.ExecutedTransitions) coveredTids.Add(tid);
                var scRoute = $"/systems/{sys.Id}/use-cases/{suc.Id}/scenarios/{sc.Id}";
                foreach (var p in analysis.CausalPairs)
                {
                    sucCoveredPairs.Add(p);
                    AddUniqueScenario(coveredPairMap, p, $"{suc.Id}/{sc.Id}", sc.Name, scRoute);
                }
            }

            var sucExcluded = BuildExcludedMap(suc.ExcludedPairs);
            foreach (var (key, ex) in sucExcluded)
            {
                excludedReasonMap.TryAdd(key, ex.Reason);
            }

            // このユースケースの scope 内で構成される 1-switch ペアのうち、未通過かつ対象外宣言もないペアを記録
            var concreteScope = new List<ScreenTransition>();
            foreach (var t in ui.Transitions)
            {
                if (scopeSet.Contains(t.Id) && t.IsConcreteInterScreen)
                    concreteScope.Add(t);
            }
            var byFrom = GroupByFrom(concreteScope, t => t.From);
            foreach (var first in concreteScope)
            {
                if (!byFrom.TryGetValue(first.To, out var seconds)) continue;
                foreach (var second in seconds)
                {
                    var key = (first.Id, second.Id);
                    if (!sucCoveredPairs.Contains(key) && !sucExcluded.ContainsKey(key))
                    {
                        uncoveredInSomeUc.Add(key);
                    }
                }
            }
        }

        // UI 全体の 1-switch ペア: UI 自身の excluded_pairs に加え、いずれかの UC で未確認扱いでない UC 対象外も引き継ぐ
        var effectiveExcludedMap = new Dictionary<(string First, string Second), (string Reason, int Index)>();
        var uiExcluded = BuildExcludedMap(ui.ExcludedPairs);
        foreach (var (key, ex) in uiExcluded)
        {
            effectiveExcludedMap[key] = ex;
        }
        foreach (var (key, reason) in excludedReasonMap)
        {
            if (!uncoveredInSomeUc.Contains(key))
            {
                effectiveExcludedMap.TryAdd(key, (reason, -1));
            }
        }

        var concreteAll = new List<ScreenTransition>();
        foreach (var t in ui.Transitions)
        {
            if (t.IsConcreteInterScreen) concreteAll.Add(t);
        }

        string ScreenName(string id) => uiGraph.ScreensById.TryGetValue(id, out var sc) ? sc.Name : id;
        string TrLabel(ScreenTransition tr) => $"{ScreenName(tr.From)} → {ScreenName(tr.To)}（{tr.Event}）";

        var pairs = BuildTransitionPairs(
            concreteAll,
            t => t.Id,
            t => t.From,
            t => t.To,
            TrLabel,
            ScreenName,
            coveredPairMap,
            effectiveExcludedMap)
            .Select(p => p.ExclusionIndex == -1 ? p with { ExclusionIndex = null } : p)
            .ToList();

        var coveredCount = 0;
        foreach (var t in ui.Transitions)
        {
            if (coveredTids.Contains(t.Id)) coveredCount++;
        }

        var unscopedTransitions = ui.Transitions.Where(t => !scopedTids.Contains(t.Id)).ToList();
        var referencedScreens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in ui.Transitions)
        {
            if (!scopedTids.Contains(t.Id)) continue;
            if (t.From != "*") referencedScreens.Add(t.From);
            if (t.To != "*") referencedScreens.Add(t.To);
            if (t.From == "*" && t.To == "*" && !string.IsNullOrEmpty(ui.InitialScreen))
            {
                referencedScreens.Add(ui.InitialScreen);
            }
        }
        var unscopedScreens = ui.Screens.Where(s => !referencedScreens.Contains(s.Id)).ToList();

        var report = new UiCoverageReport(
            new UseCaseCoverageReport(coveredCount, ui.Transitions.Count, pairs, [])
            {
                UncoveredTransitions = ui.Transitions.Where(t => !coveredTids.Contains(t.Id))
                    .ToDictionary(t => t.Id,
                        t => t.From == "*" ? $"共通操作「{t.Event}」" : TrLabel(t), StringComparer.Ordinal),
            },
            unscopedTransitions,
            unscopedScreens);
        return (report, coveredTids);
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
