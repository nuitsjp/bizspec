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
