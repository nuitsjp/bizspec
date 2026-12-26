using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed record ReviewItem(string Kind, string Target, string Route, string Item,
    string Id, string? Reason = null);

/// <summary>プロダクト全体の集計と同じ範囲で未確認項目と理由を列挙する。</summary>
internal sealed class CoverageReview
{
    public int BusinessUseCases { get; }
    public int Tasks { get; }
    public int SystemUseCases { get; }
    public int Scenarios { get; }
    public ProductCoverageSummary Product { get; }
    public int TotalOutcomes { get; }
    public int CoveredOutcomes { get; }
    public int TotalChecks { get; }
    public int CoveredChecks { get; }
    public int ExcludedChecks { get; }
    public int TotalRules { get; }
    public int CoveredRules { get; }
    public int ExcludedRules { get; }
    public List<ReviewItem> Uncovered { get; } = [];
    public List<ReviewItem> Excluded { get; } = [];
    public List<ReviewItem> LocalExclusions { get; } = [];
    public List<ReviewItem> Omissions { get; } = [];
    public bool Complete => Scenarios > 0 && Product.TotalTransitions > 0 && Uncovered.Count == 0;

    public CoverageReview(ModelAnalysisContext context)
    {
        var model = context.Model;
        BusinessUseCases = model.BusinessUseCases.Count;
        Tasks = model.Tasks.Count;
        SystemUseCases = model.SystemUseCases.Count;
        Scenarios = context.Tests.Suites.Sum(s => s.Cases.Count);
        Product = context.GetProductCoverage();

        foreach (var suite in context.Tests.Suites)
        {
            var report = suite.Coverage;
            // 複数のユーザーユースケースが共有する遷移は、下の UI 全体で一度だけ数える。
            if (suite is not SystemTests { UseCase.Kind: "user" })
                AddFlow(report, suite.Name, suite.SpecRoute);
            else
                foreach (var pair in report.Pairs.Where(p => p.Status == PairCoverageStatus.Excluded))
                    LocalExclusions.Add(new("連続2遷移", suite.Name, suite.SpecRoute,
                        $"{pair.FirstLabel} ／ {pair.SecondLabel}", $"{pair.FirstId}/{pair.SecondId}", pair.ExclusionReason));
            TotalOutcomes += report.TotalOutcomes;
            CoveredOutcomes += report.CoveredOutcomes;
            foreach (var outcome in report.Outcomes.Where(o => !o.Covered))
                Uncovered.Add(new("作業結果", suite.Name, suite.SpecRoute, outcome.OutcomeName, outcome.OutcomeId));
            if (suite is SystemTests system && context.ResolveUi(system.System, system.UseCase) is { } ui)
            {
                foreach (var scenario in system.UseCase.Scenarios)
                    foreach (var step in context.GetScreenSteps(scenario, ui) ?? [])
                        foreach (var item in step.MissingRequiredInputs)
                            Uncovered.Add(new("必須入力", scenario.Name, $"{suite.SpecRoute}/scenarios/{scenario.Id}",
                                $"手順 {step.Step + 1} の「{item.Name}」に入力例がありません。", $"{step.Step + 1}/{item.Id}"));
            }
        }

        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
            foreach (var ui in sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                var route = $"/systems/{sys.Id}/ui/{ui.Id}";
                AddFlow(context.GetUiCoverage(sys, ui).Report.Coverage, ui.Name, route);
                var graph = context.GetUiGraph(ui);
                var screens = graph.ScreensById;
                foreach (var tr in ui.Transitions.Where(t => !string.IsNullOrWhiteSpace(t.NoOperationItem)))
                {
                    var screen = screens.GetValueOrDefault(tr.From);
                    Omissions.Add(new("操作項目なし", screen?.Name ?? ui.Name,
                        screen is null ? route : $"{route}/screens/{screen.Id}", tr.Event, tr.Id, tr.NoOperationItem));
                }
                foreach (var spec in ui.ScreenSpecs)
                    foreach (var item in graph.SpecIndexByScreenId[spec.Id].ItemsById.Values)
                        if (!string.IsNullOrWhiteSpace(item.NoTransition))
                            Omissions.Add(new("画面遷移なし", screens[spec.Id].Name, $"{route}/screens/{spec.Id}",
                                item.Name, item.Id, item.NoTransition));
            }

        var checks = context.GetInputValidationCoverage();
        TotalChecks = checks.EffectiveTotal;
        CoveredChecks = checks.Covered;
        ExcludedChecks = checks.Excluded;
        foreach (var e in checks.Entries.Where(e => e.Status != PairCoverageStatus.Covered))
        {
            var route = $"/systems/{e.System.Id}/ui/{e.Ui.Id}/screens/{e.Screen.Id}";
            Add(e.Status, new("入力チェック", e.Screen.Name, route, $"{e.Item.Name}：{e.Validation.Rule}",
                $"{e.Item.Id}/{e.Validation.Id}", e.Validation.Excluded));
        }

        var rules = context.GetDecisionRuleCoverage();
        TotalRules = rules.EffectiveTotal;
        CoveredRules = rules.Covered;
        ExcludedRules = rules.Excluded;
        foreach (var e in rules.Entries.Where(e => e.Status != PairCoverageStatus.Covered))
        {
            var route = context.Tests.SystemByTaskId.TryGetValue(e.Task.Id, out var suc)
                ? suc.SpecRoute
                : e.Task.Process is null ? "/business" : $"/business/tasks/{e.Task.Id}";
            Add(e.Status, new("判断規則", e.Task.Name, route, e.Table.Describe(e.Rule, e.OutcomeName),
                $"{e.Task.Id}/{e.Rule.Id}", e.Rule.Excluded));
        }
    }

    private void AddFlow(UseCaseCoverageReport report, string target, string route)
    {
        foreach (var (id, label) in report.UncoveredTransitions)
            Uncovered.Add(new("単一遷移", target, route, label, id));
        foreach (var pair in report.Pairs.Where(p => p.Status != PairCoverageStatus.Covered))
            Add(pair.Status, new("連続2遷移", target, route, $"{pair.FirstLabel} ／ {pair.SecondLabel}",
                $"{pair.FirstId}/{pair.SecondId}", pair.ExclusionReason));
    }

    private void Add(PairCoverageStatus status, ReviewItem item) =>
        (status == PairCoverageStatus.Excluded ? Excluded : Uncovered).Add(item);
}
