using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private sealed record UiChecks(
        Dictionary<string, UserInterface> ById,
        Dictionary<string, Dictionary<string, ScreenTransition>> Transitions,
        Dictionary<(string UiId, string ScreenId, string ItemId, string ValidationId), (string ScenarioId, string ScenarioName)> ConfirmedValidations);

    private static UiChecks ValidateUserInterfaces(ModelAnalysisContext context, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var objectsById = context.ObjectsById;
        var systemIds = new HashSet<string>(model.Systems.Count, StringComparer.Ordinal);
        foreach (var sys in model.Systems)
        {
            if (string.IsNullOrWhiteSpace(sys.Id))
            {
                Error(diagnostics, sys.SourceFile, "id", "システム ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(sys.Name))
            {
                Error(diagnostics, sys.SourceFile, "name", "システム名（name）が空です。");
            }
            if (!systemIds.Add(sys.Id))
            {
                Error(diagnostics, sys.SourceFile, $"system:{sys.Id}", $"システム ID '{sys.Id}' が重複しています。");
            }
        }

        var uis = new Dictionary<string, UserInterface>(StringComparer.Ordinal);
        var uiTransitions = new Dictionary<string, Dictionary<string, ScreenTransition>>(StringComparer.Ordinal);
        var attrNamesCache = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var ui in model.UserInterfaces)
        {
            if (string.IsNullOrWhiteSpace(ui.Id))
            {
                Error(diagnostics, ui.SourceFile, "id", "ユーザーインターフェース ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(ui.Name))
            {
                Error(diagnostics, ui.SourceFile, "name", "ユーザーインターフェース名（name）が空です。");
            }
            if (!uis.TryAdd(ui.Id, ui))
            {
                Error(diagnostics, ui.SourceFile, $"ui:{ui.Id}", $"ユーザーインターフェース ID '{ui.Id}' が重複しています。");
                continue;
            }
            var screenIds = new HashSet<string>(ui.Screens.Count, StringComparer.Ordinal);
            var screensById = new Dictionary<string, Screen>(ui.Screens.Count, StringComparer.Ordinal);
            foreach (var screen in ui.Screens)
            {
                if (string.IsNullOrWhiteSpace(screen.Id))
                {
                    Error(diagnostics, ui.SourceFile, "screens", "画面 ID が空です。");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(screen.Name))
                {
                    Error(diagnostics, ui.SourceFile, $"screen:{screen.Id}", "画面名（name）が空です。");
                }
                if (!screenIds.Add(screen.Id))
                {
                    Error(diagnostics, ui.SourceFile, $"screen:{screen.Id}", $"画面 ID '{screen.Id}' が重複しています。");
                }
                else
                {
                    screensById[screen.Id] = screen;
                }
            }
            if (!screenIds.Contains(ui.InitialScreen))
            {
                Error(diagnostics, ui.SourceFile, "initial_screen", $"未定義の初期画面 '{ui.InitialScreen}' を参照しています。");
            }
            var transMap = new Dictionary<string, ScreenTransition>(ui.Transitions.Count, StringComparer.Ordinal);
            var transitionsByFrom = new Dictionary<string, List<ScreenTransition>>(StringComparer.Ordinal);
            foreach (var tr in ui.Transitions)
            {
                if (string.IsNullOrWhiteSpace(tr.Id))
                {
                    Error(diagnostics, ui.SourceFile, "transitions", "画面遷移 ID が空です。");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(tr.Event))
                {
                    Error(diagnostics, ui.SourceFile, $"transition:{tr.Id}", "画面遷移の event が空です。");
                }
                if (!transMap.TryAdd(tr.Id, tr))
                {
                    Error(diagnostics, ui.SourceFile, $"transition:{tr.Id}", $"画面遷移 ID '{tr.Id}' が重複しています。");
                }
                if (!transitionsByFrom.TryGetValue(tr.From, out var fromList))
                {
                    fromList = [];
                    transitionsByFrom[tr.From] = fromList;
                }
                fromList.Add(tr);

                if (tr.From != "*" && !screenIds.Contains(tr.From))
                {
                    Error(diagnostics, ui.SourceFile, $"transition:{tr.Id}", $"未定義の遷移元画面 '{tr.From}' を参照しています。");
                }
                if (tr.To == "*")
                {
                    if (tr.From != "*")
                    {
                        Error(diagnostics, ui.SourceFile, $"transition:{tr.Id}", "遷移先画面 '*' は遷移元画面 '*' の全画面共通内部遷移でのみ指定できます。");
                    }
                }
                else if (!screenIds.Contains(tr.To))
                {
                    Error(diagnostics, ui.SourceFile, $"transition:{tr.Id}", $"未定義の遷移先画面 '{tr.To}' を参照しています。");
                }
            }
            uiTransitions[ui.Id] = transMap;
            ValidateScreenSpecs(ui, screenIds, screensById, transMap, transitionsByFrom, objectsById, attrNamesCache, diagnostics);
        }
        return new(uis, uiTransitions, []);
    }

    private static void ValidateUiExclusions(ModelAnalysisContext context, UiChecks checks, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        foreach (var sys in model.Systems)
        {
            foreach (var ui in sys.UserInterfaces)
            {
                if (ui.ExcludedPairs.Count == 0 || !checks.Transitions.TryGetValue(ui.Id, out var uiTransMap)) continue;
                var (uiCov, _) = context.GetUiCoverage(sys, ui);
                var uiCoveredPairs = uiCov.Coverage.Pairs
                    .Where(p => p.Status == PairCoverageStatus.Covered)
                    .Select(p => (p.FirstId, p.SecondId))
                    .ToHashSet();
                var uiScreensById = ui.Screens.ToFirstById(s => s.Id);
                string UiTrLabel(string tid) => uiTransMap.TryGetValue(tid, out var tr)
                    ? $"{(uiScreensById.TryGetValue(tr.From, out var f) ? f.Name : tr.From)} → {(uiScreensById.TryGetValue(tr.To, out var t) ? t.Name : tr.To)}（{tr.Event}）"
                    : tid;
                ValidateExcludedPairs(
                    ui.SourceFile,
                    ui.ExcludedPairs,
                    id => uiTransMap.TryGetValue(id, out var t) && t.IsConcreteInterScreen ? (t.From, t.To) : null,
                    uiCoveredPairs,
                    diagnostics,
                    resolveTransitionLabel: UiTrLabel,
                    targetRoute: $"/systems/{sys.Id}/ui/{ui.Id}",
                    targetLabel: $"画面遷移「{ui.Name}」",
                    targetAnchor: "sec-ui-coverage");
            }
        }
    }

    private static void ReportUnusedTransitions(ModelAnalysisContext context, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        foreach (var sys in model.Systems)
        {
            foreach (var ui in sys.UserInterfaces)
            {
                var (uiCov, _) = context.GetUiCoverage(sys, ui);
                foreach (var tr in uiCov.UnscopedTransitions)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Info,
                        ui.SourceFile,
                        $"transition:{tr.Id}",
                        $"画面遷移 '{tr.Id}' はどのユーザーユースケースの scope にも含まれていません。",
                        UiMessage: $"画面遷移「{tr.Event}」はどのユーザーユースケースの範囲にも含まれていません。",
                        TargetRoute: $"/systems/{sys.Id}/ui/{ui.Id}",
                        TargetLabel: $"画面遷移「{ui.Name}」",
                        TargetAnchor: "sec-ui-coverage"));
                }
                foreach (var screen in uiCov.UnscopedScreens)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Info,
                        ui.SourceFile,
                        $"screen:{screen.Id}",
                        $"画面 '{screen.Id}' はどのユーザーユースケースの scope からも参照されていません。",
                        UiMessage: $"画面「{screen.Name}」はどのユーザーユースケースの範囲からも参照されていません。",
                        TargetRoute: $"/systems/{sys.Id}/ui/{ui.Id}/screens/{screen.Id}",
                        TargetLabel: $"画面仕様「{screen.Name}」"));
                }
            }
        }
    }

    private static void ReportRedundantInputExclusions(BizSpecModel model, UiChecks checks, List<Diagnostic> diagnostics)
    {
        foreach (var ui in model.UserInterfaces)
        {
            var screensById = ui.Screens.ToFirstById(s => s.Id);
            foreach (var spec in ui.ScreenSpecs)
            {
                var screenName = screensById.TryGetValue(spec.Id, out var sc) ? sc.Name : spec.Id;
                foreach (var item in FlattenItems(spec.Items))
                {
                    foreach (var v in item.Validations)
                    {
                        if (v.Excluded is not null
                            && checks.ConfirmedValidations.TryGetValue((ui.Id, spec.Id, item.Id, v.Id), out var firstScenario))
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticSeverity.Warning,
                                spec.SourceFile,
                                $"item:{item.Id}",
                                $"対象外とした入力チェック '{v.Id}' はシナリオ '{firstScenario.ScenarioId}' で確かめているため、excluded を削除できます。",
                                UiMessage: $"画面項目「{item.Name}」の入力チェック「{v.Rule}」はシナリオ「{firstScenario.ScenarioName}」で確認済みのため、対象外の理由は不要です。",
                                TargetRoute: $"/systems/{ui.SystemId}/ui/{ui.Id}/screens/{spec.Id}",
                                TargetLabel: $"画面仕様「{screenName}」",
                                TargetAnchor: $"item-{item.Id}"));
                        }
                    }
                }
            }
        }
    }
}
