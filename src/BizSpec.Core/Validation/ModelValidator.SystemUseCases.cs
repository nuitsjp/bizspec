using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateSystemUseCases(ModelAnalysisContext context, TaskChecks taskChecks,
        UiChecks uiChecks, HashSet<string> objects, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var (tasks, taskOutcomeIds, confirmedDecisionRules) = taskChecks;
        var (uis, uiTransitions, confirmedValidations) = uiChecks;
        var sucIds = new HashSet<string>(StringComparer.Ordinal);
        var refinedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sys in model.Systems)
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(suc.Id))
                {
                    Error(diagnostics, suc.SourceFile, "id", "システムユースケース ID が空です。");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(suc.Name))
                {
                    Error(diagnostics, suc.SourceFile, "name", "システムユースケース名（name）が空です。");
                }
                if (!sucIds.Add(suc.Id))
                {
                    Error(diagnostics, suc.SourceFile, $"suc:{suc.Id}", $"システムユースケース ID '{suc.Id}' が重複しています。");
                    continue;
                }
                if (!ValidSucKinds.Contains(suc.Kind))
                {
                    Error(diagnostics, suc.SourceFile, "kind", $"システムユースケース種別 '{suc.Kind}' は無効です（service / user）。");
                    continue;
                }
                if (!tasks.TryGetValue(suc.Refines, out var task))
                {
                    Error(diagnostics, suc.SourceFile, "refines", $"未定義の作業 '{suc.Refines}' を詳細化対象に指定しています。");
                    continue;
                }
                if (!string.Equals(task.Kind, suc.Kind, StringComparison.Ordinal))
                {
                    Error(diagnostics, suc.SourceFile, "refines", $"作業 '{task.Id}' の種別 '{task.Kind}' とシステムユースケース種別 '{suc.Kind}' が一致しません。");
                }
                else if (!refinedBy.TryAdd(task.Id, suc.Id))
                {
                    Error(diagnostics, suc.SourceFile, "refines", $"作業 '{task.Id}' は既に '{refinedBy[task.Id]}' によって詳細化されています（1対1規則違反）。");
                }
                var seenSucObjects = new HashSet<string>(StringComparer.Ordinal);
                foreach (var objUsage in suc.Objects)
                {
                    if (!seenSucObjects.Add(objUsage.Object))
                    {
                        Error(diagnostics, suc.SourceFile, $"objects:{objUsage.Object}", $"ビジネスオブジェクト '{objUsage.Object}' が objects 内で重複しています。");
                    }
                    if (!objects.Contains(objUsage.Object))
                    {
                        Error(diagnostics, suc.SourceFile, $"objects:{objUsage.Object}", $"未定義のビジネスオブジェクト '{objUsage.Object}' を参照しています。");
                    }
                }

                var validOutcomes = taskOutcomeIds[task.Id];
                if (suc.Kind == "service")
                {
                    ValidateServiceUseCase(suc, task, validOutcomes, confirmedDecisionRules, context, diagnostics);
                }
                else if (suc.Kind == "user")
                {
                    ValidateUserUseCase(suc, task, validOutcomes, uis, uiTransitions, context, confirmedValidations, confirmedDecisionRules, diagnostics);
                }
            }
        }

        foreach (var task in model.Tasks)
        {
            if ((task.Kind == "user" || task.Kind == "service") && !refinedBy.ContainsKey(task.Id))
            {
                var kindLabel = task.Kind == "service" ? "サービス作業" : "ユーザー作業";
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Info,
                    task.SourceFile,
                    $"task:{task.Id}",
                    $"対応するシステムユースケースが未定義の{kindLabel}です。",
                    UiMessage: $"{kindLabel}「{task.Name}」に対応するシステムユースケースが未定義です。",
                    TargetRoute: "/business",
                    TargetLabel: "ビジネス（作業一覧）",
                    TargetAnchor: $"task-{task.Id}"));
            }
        }
    }

    private static void ValidateUserUseCase(
        SystemUseCase suc,
        BusinessTask task,
        HashSet<string> validOutcomes,
        Dictionary<string, UserInterface> uis,
        Dictionary<string, Dictionary<string, ScreenTransition>> uiTransitions,
        ModelAnalysisContext context,
        Dictionary<(string UiId, string ScreenId, string ItemId, string ValidationId), (string ScenarioId, string ScenarioName)> confirmedValidations,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        List<Diagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(suc.Ui) || !uis.TryGetValue(suc.Ui, out var ui))
        {
            Error(diagnostics, suc.SourceFile, "ui", $"未定義のユーザーインターフェース '{suc.Ui}' を参照しています。");
            return;
        }
        if (!string.Equals(ui.SystemId, suc.SystemId, StringComparison.Ordinal))
        {
            Error(diagnostics, suc.SourceFile, "ui", $"ユーザーインターフェース '{suc.Ui}' は別システム '{ui.SystemId}' に属しています（同一システム内の UI を指定してください）。");
            return;
        }
        var transMap = uiTransitions[suc.Ui];
        var scopeSet = new HashSet<string>(suc.Scope.Count, StringComparer.Ordinal);
        foreach (var tid in suc.Scope)
        {
            if (!transMap.ContainsKey(tid))
            {
                Error(diagnostics, suc.SourceFile, "scope", $"UI '{suc.Ui}' に存在しない画面遷移 '{tid}' が scope に含まれています。");
            }
            scopeSet.Add(tid);
        }
        if (string.IsNullOrWhiteSpace(suc.Entry) || !scopeSet.Contains(suc.Entry))
        {
            Error(diagnostics, suc.SourceFile, "entry", $"始点画面遷移 '{suc.Entry}' が scope に含まれていません。");
        }

        var uiGraph = context.GetUiGraph(ui);
        var scenarioIds = new HashSet<string>(suc.Scenarios.Count, StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string First, string Second)>();
        foreach (var sc in suc.Scenarios)
        {
            if (!ValidateScenarioHeader(suc.SourceFile, sc.Id, sc.Name, scenarioIds, diagnostics)) continue;
            if (!validOutcomes.Contains(sc.Outcome))
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", $"シナリオの outcome '{sc.Outcome}' が詳細化先作業 '{task.Id}' の作業結果に存在しません。");
            }
            var analysis = ScenarioFlowAnalyzer.AnalyzeUser(suc, uiGraph, scopeSet, sc, suppressDuplicateGraphError: uiGraph.HasDuplicateTransitionIds);
            if (!uiGraph.HasDuplicateTransitionIds) context.CacheSystemScenarioAnalysis(sc, analysis);

            if (analysis.Errors.Count == 0)
            {
                foreach (var pair in analysis.CausalPairs) coveredPairs.Add(pair);
                var inputAnalysis = context.AnalyzeScenarioInputs(sc, ui);
                foreach (var error in inputAnalysis.Errors)
                {
                    Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", error);
                }
                if (inputAnalysis.Errors.Count == 0)
                {
                    foreach (var inp in inputAnalysis.Inputs)
                    {
                        if (inp.Violates is not null)
                        {
                            confirmedValidations.TryAdd((ui.Id, inp.ScreenId, inp.Item.Id, inp.Violates.Id), (sc.Id, sc.Name));
                        }
                    }

                    var screenSteps = context.GetScreenSteps(sc, ui);
                    if (screenSteps is not null)
                    {
                        foreach (var step in screenSteps)
                        {
                            if (step.StaysOnScreen) continue;
                            foreach (var inp in step.Inputs)
                            {
                                if (inp.Violates is null) continue;
                                diagnostics.Add(new Diagnostic(
                                    DiagnosticSeverity.Warning,
                                    suc.SourceFile,
                                    $"scenario:{sc.Id}",
                                    $"シナリオ '{sc.Id}' の入力項目 '{inp.Item.Id}' は violates '{inp.Violates.Id}' を指定していますが、遷移 '{step.Transition.Id}' で別画面へ進みます。"));
                            }
                        }
                    }
                }
            }
            foreach (var error in analysis.Errors)
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", error);
            }
            ValidateSystemScenarioRules(suc.SourceFile, sc, task, analysis.Errors.Count == 0, confirmedDecisionRules, diagnostics);
        }

        string UserTrLabel(string tid) => transMap.TryGetValue(tid, out var tr)
            ? $"{(uiGraph.ScreensById.TryGetValue(tr.From, out var f) ? f.Name : tr.From)} → {(uiGraph.ScreensById.TryGetValue(tr.To, out var t) ? t.Name : tr.To)}（{tr.Event}）"
            : tid;
        ValidateExcludedPairs(
            suc.SourceFile,
            suc.ExcludedPairs,
            id => scopeSet.Contains(id)
                && transMap.TryGetValue(id, out var t)
                && t.IsConcreteInterScreen
                    ? (t.From, t.To)
                    : null,
            coveredPairs,
            diagnostics,
            resolveTransitionLabel: UserTrLabel,
            targetRoute: $"/systems/{suc.SystemId}/use-cases/{suc.Id}",
            targetLabel: $"システムユースケース「{suc.Name}」",
            targetAnchor: "sec-coverage");
    }
}
