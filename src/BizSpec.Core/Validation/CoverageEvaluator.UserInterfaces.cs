using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public static partial class CoverageEvaluator
{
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
}
