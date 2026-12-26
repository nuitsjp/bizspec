using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static void ValidateSystemUseCases(ModelAnalysisContext context, TaskChecks taskChecks,
        HashSet<string> objects, List<Diagnostic> diagnostics)
    {
        var model = context.Model;
        var (tasks, taskOutcomeIds, confirmedDecisionRules) = taskChecks;
        var sucIds = new HashSet<string>(StringComparer.Ordinal);
        var refinedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var suite in context.Tests.Suites.OfType<SystemTests>())
        {
            var suc = suite.UseCase;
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
                ValidateProcess(task, suite, validOutcomes, confirmedDecisionRules, context, diagnostics);
            }
            else if (suc.Kind == "user")
            {
                ValidateUserUseCase(suite, task, validOutcomes, context, confirmedDecisionRules, diagnostics);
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
        SystemTests suite,
        BusinessTask task,
        HashSet<string> validOutcomes,
        ModelAnalysisContext context,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        List<Diagnostic> diagnostics)
    {
        var suc = suite.UseCase;
        if (string.IsNullOrWhiteSpace(suc.Ui) || !context.UserInterfacesById.TryGetValue(suc.Ui, out var entry))
        {
            Error(diagnostics, suc.SourceFile, "ui", $"未定義のユーザーインターフェース '{suc.Ui}' を参照しています。");
            return;
        }
        if (entry.System != suite.System)
        {
            Error(diagnostics, suc.SourceFile, "ui", $"ユーザーインターフェース '{suc.Ui}' は別システム '{entry.System.Id}' に属しています（同一システム内の UI を指定してください）。");
            return;
        }
        var ui = entry.Ui;
        var uiGraph = context.GetUiGraph(ui);
        var transMap = uiGraph.TransitionsById;
        var scopeSet = context.GetScope(suc);
        foreach (var tid in suc.Scope)
        {
            if (!transMap.ContainsKey(tid))
            {
                Error(diagnostics, suc.SourceFile, "scope", $"UI '{suc.Ui}' に存在しない画面遷移 '{tid}' が scope に含まれています。");
            }
        }
        if (string.IsNullOrWhiteSpace(suc.Entry) || !scopeSet.Contains(suc.Entry))
        {
            Error(diagnostics, suc.SourceFile, "entry", $"始点画面遷移 '{suc.Entry}' が scope に含まれていません。");
        }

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
                var (inputAnalysis, screenSteps) = context.AnalyzeScreenSteps(sc, ui);
                foreach (var error in inputAnalysis.Errors)
                {
                    Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", error);
                }
                if (inputAnalysis.Errors.Count == 0 && screenSteps is not null)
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
            foreach (var error in analysis.Errors)
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", error);
            }
            ValidateSystemScenarioRules(suc.SourceFile, sc, task, analysis.Errors.Count == 0, confirmedDecisionRules, diagnostics);
        }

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
            resolveTransitionLabel: uiGraph.TransitionLabel,
            targetRoute: suite.SpecRoute,
            targetLabel: $"システムユースケース「{suc.Name}」",
            targetAnchor: "sec-coverage");
    }
}
