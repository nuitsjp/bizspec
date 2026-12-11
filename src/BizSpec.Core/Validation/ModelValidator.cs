using BizSpec.Core.Loading;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed class ModelValidator
{
    private static readonly HashSet<string> ValidTaskKinds = ["user", "service", "manual"];
    private static readonly HashSet<string> ValidAccessKinds = ["create", "read", "update"];
    private static readonly HashSet<string> ValidRelationKinds = ["association", "composition", "aggregation", "dependency"];
    private static readonly HashSet<string> ValidBucNodeKinds = ["start", "end", "fork", "join", "task"];
    private static readonly HashSet<string> ValidServiceNodeKinds = ["start", "end", "action", "decision", "merge"];
    private static readonly HashSet<string> ValidSucKinds = ["service", "user"];

    private readonly ModelLoader _loader = new();

    public ValidationResult LoadAndValidate(
        string rootDir,
        IReadOnlyDictionary<string, string>? overrides = null,
        bool rethrowIoErrors = false,
        bool loadImages = true)
    {
        var (model, diagnostics) = _loader.Load(rootDir, overrides, rethrowIoErrors, loadImages);
        if (model is null)
        {
            return new ValidationResult(null, diagnostics);
        }

        var context = ValidateModel(model, diagnostics, out var hasErrors);
        return new ValidationResult(hasErrors ? null : model, diagnostics, hasErrors ? null : context);
    }

    public ValidationResult Validate(BizSpecModel model)
    {
        var diagnostics = new List<Diagnostic>();
        var context = ValidateModel(model, diagnostics, out var hasErrors);
        return new ValidationResult(hasErrors ? null : model, diagnostics, hasErrors ? null : context);
    }

    private static ModelAnalysisContext ValidateModel(BizSpecModel model, List<Diagnostic> diagnostics, out bool hasErrors)
    {
        var context = new ModelAnalysisContext(model);

        // 0. Manifest
        var manifestFile = string.IsNullOrWhiteSpace(model.Manifest.SourceFile) ? "bizspec.yaml" : model.Manifest.SourceFile;
        if (string.IsNullOrWhiteSpace(model.Manifest.SchemaVersion))
        {
            Error(diagnostics, manifestFile, "schema_version", "schema_version が空です。");
        }
        if (string.IsNullOrWhiteSpace(model.Manifest.Name))
        {
            Error(diagnostics, manifestFile, "name", "プロダクト名（name）が空です。");
        }

        // 1. Actors
        var actors = new Dictionary<string, Actor>(model.Actors.Count, StringComparer.Ordinal);
        foreach (var actor in model.Actors)
        {
            if (string.IsNullOrWhiteSpace(actor.Id))
            {
                Error(diagnostics, actor.SourceFile, "actors", "アクター ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(actor.Name))
            {
                Error(diagnostics, actor.SourceFile, $"actor:{actor.Id}", "アクター名（name）が空です。");
            }
            if (!actors.TryAdd(actor.Id, actor))
            {
                Error(diagnostics, actor.SourceFile, $"actor:{actor.Id}", $"アクター ID '{actor.Id}' が重複しています。");
            }
        }

        // 2. Business objects
        var objects = new HashSet<string>(model.Objects.Count, StringComparer.Ordinal);
        var objectsById = new Dictionary<string, BusinessObject>(model.Objects.Count, StringComparer.Ordinal);
        foreach (var obj in model.Objects)
        {
            objectsById.TryAdd(obj.Id, obj);
            if (string.IsNullOrWhiteSpace(obj.Id))
            {
                Error(diagnostics, obj.SourceFile, "objects", "ビジネスオブジェクト ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(obj.Name))
            {
                Error(diagnostics, obj.SourceFile, $"object:{obj.Id}", "ビジネスオブジェクト名（name）が空です。");
            }
            if (!objects.Add(obj.Id))
            {
                Error(diagnostics, obj.SourceFile, $"object:{obj.Id}", $"ビジネスオブジェクト ID '{obj.Id}' が重複しています。");
                continue;
            }
        }

        // 2b. Business object attributes, inheritance & relations
        foreach (var obj in model.Objects)
        {
            var attrNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var attr in obj.Attributes)
            {
                if (string.IsNullOrWhiteSpace(attr.Name))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.attributes", "属性名が空です。");
                }
                else if (!attrNames.Add(attr.Name))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.attributes", $"属性名 '{attr.Name}' が重複しています。");
                }
            }

            if (!string.IsNullOrWhiteSpace(obj.Extends))
            {
                if (string.Equals(obj.Extends, obj.Id, StringComparison.Ordinal))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.extends", $"ビジネスオブジェクト '{obj.Id}' が自分自身を継承しています。");
                }
                else if (!objectsById.ContainsKey(obj.Extends))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.extends", $"未定義の親ビジネスオブジェクト '{obj.Extends}' を継承しています。");
                }
                else
                {
                    var visited = new HashSet<string>(StringComparer.Ordinal) { obj.Id };
                    var cur = obj.Extends;
                    while (!string.IsNullOrWhiteSpace(cur) && objectsById.TryGetValue(cur, out var parent))
                    {
                        if (!visited.Add(cur))
                        {
                            Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.extends", $"ビジネスオブジェクト '{obj.Id}' の継承関係が循環しています。");
                            break;
                        }
                        cur = parent.Extends;
                    }
                }
            }

            foreach (var rel in obj.Relations)
            {
                var kind = string.IsNullOrWhiteSpace(rel.Kind) ? "association" : rel.Kind;
                if (!ValidRelationKinds.Contains(kind))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.relations", $"関係種別 '{kind}' は無効です（association / composition / aggregation / dependency）。");
                }
                if (string.IsNullOrWhiteSpace(rel.To) || !objectsById.ContainsKey(rel.To))
                {
                    Error(diagnostics, obj.SourceFile, $"object:{obj.Id}.relations", $"未定義のビジネスオブジェクト '{rel.To}' への関係を指定しています。");
                }
            }
        }

        // 3. Business tasks
        var tasks = new Dictionary<string, BusinessTask>(model.Tasks.Count, StringComparer.Ordinal);
        var taskOutcomeIds = new Dictionary<string, HashSet<string>>(model.Tasks.Count, StringComparer.Ordinal);
        var confirmedDecisionRules = new Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)>();
        foreach (var task in model.Tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id))
            {
                Error(diagnostics, task.SourceFile, "id", "作業 ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(task.Name))
            {
                Error(diagnostics, task.SourceFile, "name", "作業名（name）が空です。");
            }
            if (!tasks.TryAdd(task.Id, task))
            {
                Error(diagnostics, task.SourceFile, $"task:{task.Id}", $"作業 ID '{task.Id}' が重複しています。");
                continue;
            }
            if (!ValidTaskKinds.Contains(task.Kind))
            {
                Error(diagnostics, task.SourceFile, "kind", $"作業種別 '{task.Kind}' は無効です（user / service / manual のいずれかを指定してください）。");
            }
            if (!actors.ContainsKey(task.Actor))
            {
                Error(diagnostics, task.SourceFile, "actor", $"未定義のアクター '{task.Actor}' を参照しています。");
            }
            var seenTaskObjects = new HashSet<string>(StringComparer.Ordinal);
            foreach (var objRef in task.Objects)
            {
                if (!seenTaskObjects.Add(objRef.Object))
                {
                    Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", $"ビジネスオブジェクト '{objRef.Object}' が objects 内で重複しています。");
                }
                if (!objects.Contains(objRef.Object))
                {
                    Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", $"未定義のビジネスオブジェクト '{objRef.Object}' を参照しています。");
                    continue;
                }
                if (objRef.Access.Count == 0)
                {
                    Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", "access には 1 件以上のアクセス種別が必要です。");
                }
                foreach (var acc in objRef.Access)
                {
                    if (!ValidAccessKinds.Contains(acc))
                    {
                        Error(diagnostics, task.SourceFile, $"objects:{objRef.Object}", $"アクセス種別 '{acc}' は無効です（create / read / update）。");
                    }
                }
            }
            if (task.Outcomes.Count == 0)
            {
                Error(diagnostics, task.SourceFile, "outcomes", "作業結果は 1 件以上必要です。");
            }
            var outcomeIds = new HashSet<string>(task.Outcomes.Count, StringComparer.Ordinal);
            foreach (var oc in task.Outcomes)
            {
                if (string.IsNullOrWhiteSpace(oc.Id) || !outcomeIds.Add(oc.Id))
                {
                    Error(diagnostics, task.SourceFile, $"outcomes:{oc.Id}", $"作業結果 ID '{oc.Id}' が空または重複しています。");
                }
                if (string.IsNullOrWhiteSpace(oc.Name))
                {
                    Error(diagnostics, task.SourceFile, $"outcomes:{oc.Id}", "作業結果名（name）が空です。");
                }
            }
            if (task.DecisionTable is { } table)
            {
                ValidateDecisionTable(task, table, outcomeIds, diagnostics);
            }
            if (task.Process is { } manualProcess)
            {
                ValidateManualProcess(task, manualProcess, outcomeIds, confirmedDecisionRules, context, diagnostics);
            }
            taskOutcomeIds[task.Id] = outcomeIds;
        }

        // 4. Business use cases
        var bucIds = new HashSet<string>(model.BusinessUseCases.Count, StringComparer.Ordinal);
        foreach (var buc in model.BusinessUseCases)
        {
            if (string.IsNullOrWhiteSpace(buc.Id))
            {
                Error(diagnostics, buc.SourceFile, "id", "ビジネスユースケース ID が空です。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(buc.Name))
            {
                Error(diagnostics, buc.SourceFile, "name", "ビジネスユースケース名（name）が空です。");
            }
            if (!bucIds.Add(buc.Id))
            {
                Error(diagnostics, buc.SourceFile, $"buc:{buc.Id}", $"ビジネスユースケース ID '{buc.Id}' が重複しています。");
                continue;
            }
            ValidateBusinessUseCase(buc, tasks, taskOutcomeIds, confirmedDecisionRules, context, diagnostics);
        }

        // 5. Systems & User interfaces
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

        // 6. System use cases
        var sucIds = new HashSet<string>(StringComparer.Ordinal);
        var refinedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        var confirmedValidations = new Dictionary<(string UiId, string ScreenId, string ItemId, string ValidationId), (string ScenarioId, string ScenarioName)>();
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

        // 7. Report unrefined user/service tasks as Info (concept-model rule #7)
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
                    TargetRoute: "/",
                    TargetLabel: "ビジネス（作業一覧）",
                    TargetAnchor: $"task-{task.Id}"));
            }
        }

        // 8. 任意レイアウト定義（layouts/class-diagram.yaml）の参照先検査（不正参照は警告として扱う）
        if (model.ClassDiagramLayout is not null)
        {
            ValidateClassDiagramLayout(model.ClassDiagramLayout, model.Objects, objectsById, diagnostics);
        }

        // 8b. ユーザーインターフェースの excluded_pairs 検証（エラーを含むため hasErrors 判定前に実行する）
        foreach (var sys in model.Systems)
        {
            foreach (var ui in sys.UserInterfaces)
            {
                if (ui.ExcludedPairs.Count == 0 || !uiTransitions.TryGetValue(ui.Id, out var uiTransMap)) continue;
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

        // 9. 対象外とした入力チェックの不要宣言（Warning）・未スコープ UI 遷移（Info）の通知
        hasErrors = diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
        if (hasErrors) return context;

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
                            && confirmedValidations.TryGetValue((ui.Id, spec.Id, item.Id, v.Id), out var firstScenario))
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

        // 9c. 対象外とした判断規則の不要宣言（Warning）と未使用ビジネスオブジェクト（Info）の通知（ADR-61、ADR-64）
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.DecisionTable is null) continue;
            var sucRoute = context.SystemUseCaseByTaskId.TryGetValue(task.Id, out var refinedSuc)
                ? $"/systems/{refinedSuc.SystemId}/use-cases/{refinedSuc.Id}"
                : "/";
            var sucLabel = refinedSuc is not null
                ? $"システムユースケース「{refinedSuc.Name}」"
                : $"作業「{task.Name}」";
            foreach (var rule in task.DecisionTable.Rules)
            {
                if (!string.IsNullOrWhiteSpace(rule.Excluded)
                    && confirmedDecisionRules.TryGetValue((task.Id, rule.Id), out var firstScenario))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        task.SourceFile,
                        $"decision_table.rules:{rule.Id}",
                        $"対象外とした判断規則 '{rule.Id}' はシナリオ '{firstScenario.ScenarioId}' で確かめているため、excluded を削除できます。",
                        UiMessage: $"作業「{task.Name}」の判断規則（{string.Join(" / ", rule.When)}）はシナリオ「{firstScenario.ScenarioName}」で確認済みのため、対象外の理由は不要です。",
                        TargetRoute: sucRoute,
                        TargetLabel: sucLabel,
                        TargetAnchor: "sec-decision-table"));
                }
            }
        }

        ReportUnusedBusinessObjects(model, objectsById, diagnostics);

        return context;
    }

    private static void ReportUnusedBusinessObjects(
        BizSpecModel model,
        Dictionary<string, BusinessObject> objectsById,
        List<Diagnostic> diagnostics)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        void MarkUsed(string? id)
        {
            if (!string.IsNullOrEmpty(id) && objectsById.ContainsKey(id) && used.Add(id))
            {
                queue.Enqueue(id);
            }
        }

        foreach (var task in model.Tasks)
        {
            foreach (var objRef in task.Objects) MarkUsed(objRef.Object);
        }
        foreach (var suc in model.SystemUseCases)
        {
            foreach (var objRef in suc.Objects) MarkUsed(objRef.Object);
        }
        foreach (var ui in model.UserInterfaces)
        {
            foreach (var spec in ui.ScreenSpecs)
            {
                foreach (var item in FlattenItems(spec.Items))
                {
                    MarkUsed(item.Object);
                }
            }
        }

        // 参照されているビジネスオブジェクトから composition（所有）と extends（継承）でつながる対象も使用中とみなす
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!objectsById.TryGetValue(cur, out var obj)) continue;
            MarkUsed(obj.Extends);
            foreach (var rel in obj.Relations)
            {
                if (string.Equals(rel.Kind, "composition", StringComparison.Ordinal))
                {
                    MarkUsed(rel.To);
                }
            }
            // 使用中オブジェクトの継承先（具象派生クラス）も抽象親が使われている場合は使用中とみなす
            foreach (var child in model.Objects)
            {
                if (string.Equals(child.Extends, cur, StringComparison.Ordinal))
                {
                    MarkUsed(child.Id);
                }
            }
        }

        foreach (var obj in model.Objects)
        {
            if (string.IsNullOrWhiteSpace(obj.Id)) continue;
            if (string.Equals(obj.Stereotype, "abstract", StringComparison.OrdinalIgnoreCase)) continue;
            if (used.Contains(obj.Id)) continue;

            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Info,
                obj.SourceFile,
                $"object:{obj.Id}",
                $"ビジネスオブジェクト '{obj.Id}' はどの作業・システムユースケース・画面項目からも参照されていません。",
                UiMessage: $"ビジネスオブジェクト「{obj.Name}」はどの作業・システムユースケース・画面項目からも参照されていません。",
                TargetRoute: $"/business/objects/{obj.Id}",
                TargetLabel: $"ビジネスオブジェクト「{obj.Name}」"));
        }
    }

    private static void ValidateManualProcess(
        BusinessTask task,
        ManualProcess process,
        HashSet<string> outcomeIds,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        if (task.Kind != "manual")
        {
            Error(diagnostics, task.SourceFile, "process", "内部手順（process）はマニュアル作業（kind: manual）にのみ定義できます。");
            return;
        }

        var nodes = new Dictionary<string, ServiceNode>(process.Nodes.Count, StringComparer.Ordinal);
        var startIds = new List<string>();
        var endIds = new List<string>();
        var endOutcomes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var n in process.Nodes)
        {
            if (string.IsNullOrWhiteSpace(n.Id))
            {
                Error(diagnostics, task.SourceFile, "process.nodes", "処理節点 ID が空です。");
                continue;
            }
            if (!nodes.TryAdd(n.Id, n))
            {
                Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", $"処理節点 ID '{n.Id}' が重複しています。");
                continue;
            }
            if (!ValidServiceNodeKinds.Contains(n.Kind))
            {
                Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", $"処理節点種別 '{n.Kind}' は無効です（start / end / action / decision / merge）。");
                continue;
            }
            if (n.Kind == "start") startIds.Add(n.Id);
            if (n.Kind == "end")
            {
                endIds.Add(n.Id);
                if (string.IsNullOrWhiteSpace(n.Outcome))
                {
                    Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", "終了節点（end）には outcome が必要です。");
                }
                else
                {
                    if (!outcomeIds.Contains(n.Outcome))
                    {
                        Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", $"未定義の作業結果 '{n.Outcome}' を指定しています。");
                    }
                    else if (!endOutcomes.Add(n.Outcome))
                    {
                        Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", $"作業結果 '{n.Outcome}' に対応する終了節点が重複しています（親の作業結果と 1 対 1 である必要があります）。");
                    }
                }
            }
            if (n.Kind == "action")
            {
                if (string.IsNullOrWhiteSpace(n.Name))
                    Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", "処理節点（action）には name が必要です。");
                if (string.IsNullOrWhiteSpace(n.Description))
                    Error(diagnostics, task.SourceFile, $"process.node:{n.Id}", "処理節点（action）には description が必要です。");
            }
        }

        if (startIds.Count != 1)
            Error(diagnostics, task.SourceFile, "process.nodes", $"始点（start）はちょうど 1 つ必要です（現在 {startIds.Count} 個）。");
        if (endIds.Count == 0)
            Error(diagnostics, task.SourceFile, "process.nodes", "終点（end）が 1 つ以上必要です。");

        // 親作業の作業結果と子プロセス終了節点の 1 対 1 対応を検査する（ADR-26、ADR-69）
        foreach (var oc in task.Outcomes)
        {
            if (!string.IsNullOrWhiteSpace(oc.Id) && !endOutcomes.Contains(oc.Id))
            {
                Error(diagnostics, task.SourceFile, $"process.nodes", $"作業結果 '{oc.Id}'（{oc.Name}）に対応する終了節点（end）が内部手順にありません。");
            }
        }

        var transitions = new Dictionary<string, ServiceTransition>(process.Transitions.Count, StringComparer.Ordinal);
        var outgoing = new Dictionary<string, List<ServiceTransition>>(StringComparer.Ordinal);
        var incoming = new Dictionary<string, List<ServiceTransition>>(StringComparer.Ordinal);
        foreach (var tr in process.Transitions)
        {
            if (string.IsNullOrWhiteSpace(tr.Id))
            {
                Error(diagnostics, task.SourceFile, "process.transitions", "処理遷移 ID が空です。");
                continue;
            }
            if (!transitions.TryAdd(tr.Id, tr))
            {
                Error(diagnostics, task.SourceFile, $"process.transition:{tr.Id}", $"処理遷移 ID '{tr.Id}' が重複しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.From, out var fromNode))
            {
                Error(diagnostics, task.SourceFile, $"process.transition:{tr.Id}", $"未定義の遷移元 '{tr.From}' を参照しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.To, out var toNode))
            {
                Error(diagnostics, task.SourceFile, $"process.transition:{tr.Id}", $"未定義の遷移先 '{tr.To}' を参照しています。");
                continue;
            }
            if (toNode.Kind == "start")
                Error(diagnostics, task.SourceFile, $"process.transition:{tr.Id}", "始点（start）へ入る遷移は禁止です。");
            if (fromNode.Kind == "end")
                Error(diagnostics, task.SourceFile, $"process.transition:{tr.Id}", "終点（end）から出る遷移は禁止です。");
            if (fromNode.Kind == "decision" && string.IsNullOrWhiteSpace(tr.Guard))
                Error(diagnostics, task.SourceFile, $"process.transition:{tr.Id}", "分岐節点（decision）から出る遷移には guard が必要です。");

            if (!outgoing.TryGetValue(tr.From, out var olist)) outgoing[tr.From] = olist = [];
            olist.Add(tr);
            if (!incoming.TryGetValue(tr.To, out var ilist)) incoming[tr.To] = ilist = [];
            ilist.Add(tr);
        }

        if (startIds.Count == 1)
        {
            var startOuts = outgoing.GetValueOrDefault(startIds[0])?.Count ?? 0;
            if (startOuts != 1)
                Error(diagnostics, task.SourceFile, $"process.node:{startIds[0]}", $"始点から出る遷移はちょうど 1 本必要です（現在 {startOuts} 本）。");

            var reachable = new HashSet<string>(StringComparer.Ordinal) { startIds[0] };
            var queue = new Queue<string>();
            queue.Enqueue(startIds[0]);
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (!outgoing.TryGetValue(cur, out var outs)) continue;
                foreach (var tr in outs)
                {
                    if (reachable.Add(tr.To)) queue.Enqueue(tr.To);
                }
            }
            foreach (var nId in nodes.Keys)
            {
                if (!reachable.Contains(nId))
                    Error(diagnostics, task.SourceFile, $"process.node:{nId}", $"処理節点 '{nId}' は始点から到達できません。");
            }
        }

        var hasDupGraphIds = nodes.Count != process.Nodes.Count || transitions.Count != process.Transitions.Count;
        var graph = new ServiceFlowGraph(nodes, transitions, hasDupGraphIds);
        context.RegisterManualProcessGraph(task, graph);

        var seenExPairs = new HashSet<(string, string)>();
        foreach (var ex in process.ExcludedPairs)
        {
            if (string.IsNullOrWhiteSpace(ex.Reason))
                Error(diagnostics, task.SourceFile, "process.excluded_pairs", "対象外ペアには除外理由（reason）が必要です。");
            if (!transitions.TryGetValue(ex.First, out var firstTr))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs", $"未定義の処理遷移 '{ex.First}' を指定しています。");
                continue;
            }
            if (!transitions.TryGetValue(ex.Second, out var secondTr))
            {
                Error(diagnostics, task.SourceFile, "process.excluded_pairs", $"未定義の処理遷移 '{ex.Second}' を指定しています。");
                continue;
            }
            if (!string.Equals(firstTr.To, secondTr.From, StringComparison.Ordinal))
                Error(diagnostics, task.SourceFile, "process.excluded_pairs", $"処理遷移 '{ex.First}' と '{ex.Second}' は連続していません。");
            if (!seenExPairs.Add((ex.First, ex.Second)))
                Error(diagnostics, task.SourceFile, "process.excluded_pairs", $"対象外ペア ({ex.First}, {ex.Second}) が重複しています。");
        }

        var scenarioIds = new HashSet<string>(StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string, string)>();
        var rulesById = task.DecisionTable?.Rules.ToFirstById(r => r.Id);

        foreach (var sc in process.Scenarios)
        {
            if (string.IsNullOrWhiteSpace(sc.Id) || !scenarioIds.Add(sc.Id))
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}", $"シナリオ ID '{sc.Id}' が空または重複しています。");
            }
            if (string.IsNullOrWhiteSpace(sc.Name))
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}", "シナリオ名（name）が空です。");
            }
            if (string.IsNullOrWhiteSpace(sc.Outcome) || !outcomeIds.Contains(sc.Outcome))
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}", $"未定義の作業結果 '{sc.Outcome}' を指定しています。");
            }

            var analysis = context.AnalyzeManualScenario(task, sc, suppressDuplicateGraphError: hasDupGraphIds);
            foreach (var err in analysis.Errors)
            {
                Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}", err);
            }
            if (analysis.Errors.Count == 0)
            {
                foreach (var pair in analysis.CausalPairs) coveredPairs.Add(pair);
            }

            if (sc.Rules.Count > 0)
            {
                if (rulesById is null)
                {
                    Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}.rules", "作業に決定表（decision_table）が定義されていません。");
                }
                else
                {
                    var seenRuleIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var ruleId in sc.Rules)
                    {
                        if (!seenRuleIds.Add(ruleId))
                        {
                            Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}.rules", $"判断規則 ID '{ruleId}' が重複しています。");
                            continue;
                        }
                        if (!rulesById.TryGetValue(ruleId, out var rule))
                        {
                            Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}.rules", $"未定義の判断規則 '{ruleId}' を参照しています。");
                            continue;
                        }
                        if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal))
                        {
                            Error(diagnostics, task.SourceFile, $"process.scenario:{sc.Id}.rules", $"判断規則 '{ruleId}' の作業結果（{rule.Outcome}）がシナリオの終わり方（{sc.Outcome}）と一致しません。");
                            continue;
                        }
                        if (analysis.Errors.Count == 0)
                        {
                            confirmedDecisionRules.TryAdd((task.Id, ruleId), (sc.Id, sc.Name));
                        }
                    }
                }
            }
        }

        foreach (var ex in process.ExcludedPairs)
        {
            if (coveredPairs.Contains((ex.First, ex.Second)))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    task.SourceFile,
                    "process.excluded_pairs",
                    $"対象外ペア ({ex.First}, {ex.Second}) はすでにシナリオで通過済みのため、対象外宣言を削除できます。"));
            }
        }
    }

    private static void ValidateDecisionTable(
        BusinessTask task,
        DecisionTable table,
        HashSet<string> outcomeIds,
        List<Diagnostic> diagnostics)
    {
        if (table.Conditions.Count == 0)
        {
            Error(diagnostics, task.SourceFile, "decision_table.conditions", "判断規則の条件列（conditions）には 1 件以上必要です。");
        }
        if (table.Rules.Count == 0)
        {
            Error(diagnostics, task.SourceFile, "decision_table.rules", "判断規則のルール（rules）には 1 件以上必要です。");
        }
        var ruleIds = new HashSet<string>(table.Rules.Count, StringComparer.Ordinal);
        foreach (var rule in table.Rules)
        {
            var loc = $"decision_table.rules:{rule.Id}";
            if (string.IsNullOrWhiteSpace(rule.Id) || !ruleIds.Add(rule.Id))
            {
                Error(diagnostics, task.SourceFile, loc, $"判断規則のルール ID '{rule.Id}' が空または重複しています。");
            }
            if (table.Conditions.Count > 0 && rule.When.Count != table.Conditions.Count)
            {
                Error(diagnostics, task.SourceFile, loc, $"判断規則 '{rule.Id}' の条件値（when）の件数（{rule.When.Count}）が条件列の件数（{table.Conditions.Count}）と一致しません。");
            }
            if (string.IsNullOrWhiteSpace(rule.Outcome) || !outcomeIds.Contains(rule.Outcome))
            {
                Error(diagnostics, task.SourceFile, loc, $"判断規則 '{rule.Id}' が作業 '{task.Id}' に存在しない作業結果 '{rule.Outcome}' を指定しています。");
            }
        }
    }

    private static void ValidateBusinessUseCase(
        BusinessUseCase buc,
        Dictionary<string, BusinessTask> tasks,
        Dictionary<string, HashSet<string>> taskOutcomeIds,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        var nodes = new Dictionary<string, BusinessNode>(buc.Nodes.Count, StringComparer.Ordinal);
        var seenTasks = new HashSet<string>(StringComparer.Ordinal);
        var startCount = 0;
        var endCount = 0;
        var hasDuplicateGraphIds = false;

        foreach (var node in buc.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                Error(diagnostics, buc.SourceFile, "nodes", "節点 ID が空です。");
                continue;
            }
            if (!nodes.TryAdd(node.Id, node))
            {
                hasDuplicateGraphIds = true;
                Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"節点 ID '{node.Id}' が重複しています。");
                continue;
            }
            if (!ValidBucNodeKinds.Contains(node.Kind))
            {
                Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"節点種別 '{node.Kind}' は無効です。");
                continue;
            }
            if (node.Kind == "start") startCount++;
            if (node.Kind == "end")
            {
                endCount++;
                if (string.IsNullOrWhiteSpace(node.Name))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", "終点には name が必要です。");
                }
            }
            else if (node.Terminate)
            {
                Error(diagnostics, buc.SourceFile, $"node:{node.Id}", "terminate は終点（kind: end）でのみ指定できます。");
            }
            if (node.Kind == "task")
            {
                if (string.IsNullOrWhiteSpace(node.Task) || !tasks.ContainsKey(node.Task))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"未定義の作業 '{node.Task}' を参照しています。");
                }
                else if (!seenTasks.Add(node.Task))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"作業 '{node.Task}' が同一ビジネスユースケース内に複数回現れています（ADR-09違反）。");
                }
            }
        }

        if (startCount == 0) Error(diagnostics, buc.SourceFile, "nodes", "始点（kind: start）が存在しません。");
        else if (startCount > 1) Error(diagnostics, buc.SourceFile, "nodes", "始点（kind: start）は 1 つだけ指定してください。");
        if (endCount == 0) Error(diagnostics, buc.SourceFile, "nodes", "終点（kind: end）が存在しません。");

        var transitions = new Dictionary<string, BusinessTransition>(buc.Transitions.Count, StringComparer.Ordinal);
        var inCounts = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        var outCounts = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        var outcomeCounts = new Dictionary<(string NodeId, string OutcomeId), int>();

        foreach (var tr in buc.Transitions)
        {
            if (string.IsNullOrWhiteSpace(tr.Id))
            {
                Error(diagnostics, buc.SourceFile, "transitions", "遷移 ID が空です。");
                continue;
            }
            if (!transitions.TryAdd(tr.Id, tr))
            {
                hasDuplicateGraphIds = true;
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"遷移 ID '{tr.Id}' が重複しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.From, out var fromNode))
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"未定義の遷移元節点 '{tr.From}' を参照しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.To, out var toNode))
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"未定義の遷移先節点 '{tr.To}' を参照しています。");
                continue;
            }
            inCounts[tr.To] = inCounts.GetValueOrDefault(tr.To) + 1;
            outCounts[tr.From] = outCounts.GetValueOrDefault(tr.From) + 1;

            if (toNode.Kind == "start")
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", "始点へ入る遷移は禁止されています。");
            }
            if (fromNode.Kind == "end")
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", "終点から出る遷移は禁止されています。");
            }
            if (fromNode.Kind == "task")
            {
                if (fromNode.Task is not null && tasks.TryGetValue(fromNode.Task, out var task))
                {
                    var validOutcomes = taskOutcomeIds[task.Id];
                    if (string.IsNullOrWhiteSpace(tr.Outcome) || !validOutcomes.Contains(tr.Outcome))
                    {
                        Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"作業 '{task.Id}' に存在しない作業結果 '{tr.Outcome}' を指定しています。");
                    }
                    else
                    {
                        var key = (fromNode.Id, tr.Outcome);
                        outcomeCounts[key] = outcomeCounts.GetValueOrDefault(key) + 1;
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(tr.Outcome))
            {
                Error(diagnostics, buc.SourceFile, $"transition:{tr.Id}", $"作業以外の節点 '{fromNode.Id}' から出る遷移に outcome は指定できません。");
            }
        }

        // Exactly 1 outgoing transition per outcome of each task node (ADR-11)
        foreach (var node in nodes.Values)
        {
            if (node.Kind == "task" && node.Task is not null && tasks.TryGetValue(node.Task, out var task))
            {
                foreach (var oc in task.Outcomes)
                {
                    var count = outcomeCounts.GetValueOrDefault((node.Id, oc.Id));
                    if (count != 1)
                    {
                        Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"作業 '{task.Id}' の作業結果 '{oc.Id}' から出る遷移が {count} 本あります（ちょうど 1 本必要です）。");
                    }
                }
            }
        }

        // Node arity checks using deduplicated valid transitions
        string? singleStartId = null;
        foreach (var node in nodes.Values)
        {
            if (node.Kind == "start")
            {
                if (startCount == 1) singleStartId = node.Id;
                var startOut = outCounts.GetValueOrDefault(node.Id);
                if (startOut < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"始点 '{node.Id}' から出る遷移がありません。");
                else if (startOut > 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"始点 '{node.Id}' から出る遷移はちょうど 1 本必要です（分岐には作業結果または並行分岐を使用してください）。");
            }
            else if (node.Kind == "end")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"終点 '{node.Id}' に入る遷移がありません。");
            }
            else if (node.Kind == "task")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"作業節点 '{node.Id}' に入る遷移がありません（到達不能です）。");
            }
            else if (node.Kind == "fork")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行分岐 '{node.Id}' に入る遷移がありません。");
                if (outCounts.GetValueOrDefault(node.Id) < 2)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行分岐 '{node.Id}' から出る遷移は 2 本以上必要です。");
            }
            else if (node.Kind == "join")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 2)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行合流 '{node.Id}' に入る遷移は 2 本以上必要です。");
                if (outCounts.GetValueOrDefault(node.Id) != 1)
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"並行合流 '{node.Id}' から出る遷移はちょうど 1 本必要です。");
            }
        }

        // Reachability check from start node (catches disconnected cycles)
        if (singleStartId is not null)
        {
            var reachable = ComputeReachableNodes(singleStartId, transitions.Values.Select(t => (t.From, t.To)));
            foreach (var node in nodes.Values)
            {
                if (node.Kind != "start" && inCounts.GetValueOrDefault(node.Id) > 0 && !reachable.Contains(node.Id))
                {
                    Error(diagnostics, buc.SourceFile, $"node:{node.Id}", $"節点 '{node.Id}' は始点から到達できません。");
                }
            }
        }

        var graph = BusinessFlowGraph.BuildFromMaps(nodes, transitions, hasDuplicateGraphIds);
        if (!hasDuplicateGraphIds) context.RegisterBusinessGraph(buc, graph);

        // Scenarios (validated with BPMN token semantics supporting fork/join parallelism)
        var scenarioIds = new HashSet<string>(buc.Scenarios.Count, StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string First, string Second)>();
        foreach (var sc in buc.Scenarios)
        {
            if (!ValidateScenarioHeader(buc.SourceFile, sc.Id, sc.Name, scenarioIds, diagnostics)) continue;

            var sim = ScenarioFlowAnalyzer.AnalyzeBusiness(
                graph, sc, suppressDuplicateGraphError: hasDuplicateGraphIds);
            if (!hasDuplicateGraphIds) context.CacheBusinessScenarioAnalysis(sc, sim);

            if (sim.Errors.Count == 0)
            {
                foreach (var pair in sim.CausalPairs) coveredPairs.Add(pair);
            }
            foreach (var err in sim.Errors)
            {
                Error(diagnostics, buc.SourceFile, $"scenario:{sc.Id}", err);
            }
            ValidateBusinessScenarioRules(buc.SourceFile, sc, graph, sim, tasks, confirmedDecisionRules, diagnostics);
        }

        string BucNodeLabel(string nid)
        {
            if (!nodes.TryGetValue(nid, out var n)) return nid;
            if (n.Kind == "task" && n.Task is not null && tasks.TryGetValue(n.Task, out var t)) return t.Name;
            return n.Kind switch { "start" => "開始", "end" => n.Name ?? "終了", "fork" => "並行分岐", "join" => "並行合流", _ => n.Name ?? nid };
        }
        string BucTrLabel(string tid)
        {
            if (!transitions.TryGetValue(tid, out var tr)) return tid;
            if (!string.IsNullOrWhiteSpace(tr.Outcome) && nodes.TryGetValue(tr.From, out var fn) && fn.Kind == "task"
                && fn.Task is not null && tasks.TryGetValue(fn.Task, out var task))
            {
                var oc = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, tr.Outcome, StringComparison.Ordinal));
                if (oc is not null) return $"{task.Name}［{oc.Name}］→ {BucNodeLabel(tr.To)}";
            }
            return $"{BucNodeLabel(tr.From)} → {BucNodeLabel(tr.To)}";
        }
        ValidateExcludedPairs(
            buc.SourceFile,
            buc.ExcludedPairs,
            id => transitions.TryGetValue(id, out var t) ? (t.From, t.To) : null,
            coveredPairs,
            diagnostics,
            resolveTransitionLabel: BucTrLabel,
            targetRoute: $"/business/use-cases/{buc.Id}",
            targetLabel: $"ビジネスユースケース「{buc.Name}」",
            targetAnchor: "sec-coverage");
    }

    private static void ValidateServiceUseCase(
        SystemUseCase suc,
        BusinessTask task,
        HashSet<string> validOutcomes,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        ModelAnalysisContext context,
        List<Diagnostic> diagnostics)
    {
        var nodes = new Dictionary<string, ServiceNode>(suc.Nodes.Count, StringComparer.Ordinal);
        var endOutcomes = new HashSet<string>(StringComparer.Ordinal);
        var startCount = 0;
        var hasDuplicateGraphIds = false;

        foreach (var node in suc.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id))
            {
                Error(diagnostics, suc.SourceFile, "nodes", "節点 ID が空です。");
                continue;
            }
            if (!nodes.TryAdd(node.Id, node))
            {
                hasDuplicateGraphIds = true;
                Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"節点 ID '{node.Id}' が重複しています。");
                continue;
            }
            if (!ValidServiceNodeKinds.Contains(node.Kind))
            {
                Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"処理節点種別 '{node.Kind}' は無効です。");
                continue;
            }
            if (node.Kind == "start") startCount++;
            if (node.Kind == "action" && string.IsNullOrWhiteSpace(node.Name))
            {
                Error(diagnostics, suc.SourceFile, $"node:{node.Id}", "処理（kind: action）には name が必要です。");
            }
            if (node.Kind == "end")
            {
                if (string.IsNullOrWhiteSpace(node.Outcome) || !validOutcomes.Contains(node.Outcome))
                {
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"終了節点の outcome '{node.Outcome}' が詳細化先作業 '{task.Id}' の作業結果に存在しません。");
                }
                else
                {
                    endOutcomes.Add(node.Outcome);
                }
            }
        }

        if (startCount == 0) Error(diagnostics, suc.SourceFile, "nodes", "開始節点（kind: start）が存在しません。");
        else if (startCount > 1) Error(diagnostics, suc.SourceFile, "nodes", "開始節点（kind: start）は 1 つだけ指定してください。");
        foreach (var oc in validOutcomes)
        {
            if (!endOutcomes.Contains(oc))
            {
                Error(diagnostics, suc.SourceFile, "nodes", $"詳細化先作業 '{task.Id}' の作業結果 '{oc}' に対応する終了節点がありません。");
            }
        }

        var transitions = new Dictionary<string, ServiceTransition>(suc.Transitions.Count, StringComparer.Ordinal);
        var inCounts = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        var outCounts = new Dictionary<string, int>(nodes.Count, StringComparer.Ordinal);
        foreach (var tr in suc.Transitions)
        {
            if (string.IsNullOrWhiteSpace(tr.Id))
            {
                Error(diagnostics, suc.SourceFile, "transitions", "処理遷移 ID が空です。");
                continue;
            }
            if (!transitions.TryAdd(tr.Id, tr))
            {
                hasDuplicateGraphIds = true;
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", $"処理遷移 ID '{tr.Id}' が重複しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.From, out var fromNode))
            {
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", $"未定義の遷移元節点 '{tr.From}' を参照しています。");
                continue;
            }
            if (!nodes.TryGetValue(tr.To, out var toNode))
            {
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", $"未定義の遷移先節点 '{tr.To}' を参照しています。");
                continue;
            }
            inCounts[tr.To] = inCounts.GetValueOrDefault(tr.To) + 1;
            outCounts[tr.From] = outCounts.GetValueOrDefault(tr.From) + 1;

            if (toNode.Kind == "start")
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", "開始節点へ入る遷移は禁止されています。");
            if (fromNode.Kind == "end")
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", "終了節点から出る遷移は禁止されています。");
            if (fromNode.Kind == "decision" && string.IsNullOrWhiteSpace(tr.Guard))
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", $"分岐節点 '{fromNode.Id}' から出る遷移には guard が必要です。");
            if (fromNode.Kind != "decision" && !string.IsNullOrWhiteSpace(tr.Guard))
                Error(diagnostics, suc.SourceFile, $"transition:{tr.Id}", $"分岐以外の節点 '{fromNode.Id}' から出る遷移に guard は指定できません。");
        }

        // Service node arity checks
        string? singleStartId = null;
        foreach (var node in nodes.Values)
        {
            if (node.Kind == "start")
            {
                if (startCount == 1) singleStartId = node.Id;
                var startOut = outCounts.GetValueOrDefault(node.Id);
                if (startOut < 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"開始節点 '{node.Id}' から出る遷移がありません。");
                else if (startOut > 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"開始節点 '{node.Id}' から出る遷移はちょうど 1 本必要です（分岐には decision 節点を使用してください）。");
            }
            else if (node.Kind == "end")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"終了節点 '{node.Id}' に入る遷移がありません。");
            }
            else if (node.Kind == "action")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"処理節点 '{node.Id}' に入る遷移がありません（到達不能です）。");
                if (outCounts.GetValueOrDefault(node.Id) != 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"処理節点 '{node.Id}' から出る遷移はちょうど 1 本必要です（分岐には decision 節点を使用してください）。");
            }
            else if (node.Kind == "decision")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"分岐節点 '{node.Id}' に入る遷移がありません。");
                if (outCounts.GetValueOrDefault(node.Id) < 2)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"分岐節点 '{node.Id}' から出る遷移は 2 本以上必要です。");
            }
            else if (node.Kind == "merge")
            {
                if (inCounts.GetValueOrDefault(node.Id) < 2)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"合流節点 '{node.Id}' に入る遷移は 2 本以上必要です。");
                if (outCounts.GetValueOrDefault(node.Id) != 1)
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"合流節点 '{node.Id}' から出る遷移はちょうど 1 本必要です。");
            }
        }

        if (singleStartId is not null)
        {
            var reachable = ComputeReachableNodes(singleStartId, transitions.Values.Select(t => (t.From, t.To)));
            foreach (var node in nodes.Values)
            {
                if (node.Kind != "start" && inCounts.GetValueOrDefault(node.Id) > 0 && !reachable.Contains(node.Id))
                {
                    Error(diagnostics, suc.SourceFile, $"node:{node.Id}", $"処理節点 '{node.Id}' は開始節点から到達できません。");
                }
            }
        }

        var graph = new ServiceFlowGraph(nodes, transitions, hasDuplicateGraphIds);
        if (!hasDuplicateGraphIds) context.RegisterServiceGraph(suc, graph);

        var scenarioIds = new HashSet<string>(suc.Scenarios.Count, StringComparer.Ordinal);
        var coveredPairs = new HashSet<(string First, string Second)>();
        foreach (var sc in suc.Scenarios)
        {
            if (!ValidateScenarioHeader(suc.SourceFile, sc.Id, sc.Name, scenarioIds, diagnostics)) continue;
            if (!validOutcomes.Contains(sc.Outcome))
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", $"シナリオの outcome '{sc.Outcome}' が詳細化先作業 '{task.Id}' の作業結果に存在しません。");
            }
            var analysis = ScenarioFlowAnalyzer.AnalyzeService(graph, sc, suppressDuplicateGraphError: hasDuplicateGraphIds);
            if (!hasDuplicateGraphIds) context.CacheSystemScenarioAnalysis(sc, analysis);

            if (analysis.Errors.Count == 0)
            {
                foreach (var pair in analysis.CausalPairs) coveredPairs.Add(pair);
            }
            foreach (var error in analysis.Errors)
            {
                Error(diagnostics, suc.SourceFile, $"scenario:{sc.Id}", error);
            }
            ValidateSystemScenarioRules(suc.SourceFile, sc, task, analysis.Errors.Count == 0, confirmedDecisionRules, diagnostics);
        }

        var svcOutcomeNames = task.Outcomes.ToDictionary(o => o.Id, o => o.Name, StringComparer.Ordinal);
        string SvcNodeLabel(string nid) =>
            nodes.TryGetValue(nid, out var n) ? n.FormatDisplayName(svcOutcomeNames, includeEndOutcome: true) : nid;
        string SvcTrLabel(string tid) =>
            transitions.TryGetValue(tid, out var tr)
                ? $"{SvcNodeLabel(tr.From)}{(string.IsNullOrWhiteSpace(tr.Guard) ? "" : $"［{tr.Guard}］")} → {SvcNodeLabel(tr.To)}"
                : tid;
        ValidateExcludedPairs(
            suc.SourceFile,
            suc.ExcludedPairs,
            id => transitions.TryGetValue(id, out var t) ? (t.From, t.To) : null,
            coveredPairs,
            diagnostics,
            resolveTransitionLabel: SvcTrLabel,
            targetRoute: $"/systems/{suc.SystemId}/use-cases/{suc.Id}",
            targetLabel: $"システムユースケース「{suc.Name}」",
            targetAnchor: "sec-coverage");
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

    private static bool ValidateScenarioHeader(
        string sourceFile,
        string id,
        string name,
        HashSet<string> scenarioIds,
        List<Diagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            Error(diagnostics, sourceFile, "scenarios", "シナリオ ID が空です。");
            return false;
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            Error(diagnostics, sourceFile, $"scenario:{id}", "シナリオ名（name）が空です。");
        }
        if (!scenarioIds.Add(id))
        {
            Error(diagnostics, sourceFile, $"scenario:{id}", $"シナリオ ID '{id}' が重複しています。");
            return false;
        }
        return true;
    }

    private static void ValidateExcludedPairs(
        string sourceFile,
        List<ExcludedTransitionPair> excludedPairs,
        Func<string, (string From, string To)?> resolveEndpoints,
        HashSet<(string First, string Second)> coveredPairs,
        List<Diagnostic> diagnostics,
        Func<string, string>? resolveTransitionLabel = null,
        string? targetRoute = null,
        string? targetLabel = null,
        string? targetAnchor = null)
    {
        var seen = new HashSet<(string First, string Second)>();
        for (var i = 0; i < excludedPairs.Count; i++)
        {
            var ex = excludedPairs[i];
            var loc = $"excluded_pairs[{i}]";
            if (string.IsNullOrWhiteSpace(ex.First) || string.IsNullOrWhiteSpace(ex.Second))
            {
                Error(diagnostics, sourceFile, loc, "excluded_pairs には first と second の両方を指定してください。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(ex.Reason))
            {
                Error(diagnostics, sourceFile, loc, $"対象外ペア '{ex.First} -> {ex.Second}' には reason（除外理由）が必要です。");
            }
            if (!seen.Add((ex.First, ex.Second)))
            {
                Error(diagnostics, sourceFile, loc, $"対象外ペア '{ex.First} -> {ex.Second}' が重複しています。");
                continue;
            }
            var firstEp = resolveEndpoints(ex.First);
            var secondEp = resolveEndpoints(ex.Second);
            if (firstEp is null)
            {
                Error(diagnostics, sourceFile, loc, $"excluded_pairs の first '{ex.First}' は対象となる遷移 ID ではありません。");
                continue;
            }
            if (secondEp is null)
            {
                Error(diagnostics, sourceFile, loc, $"excluded_pairs の second '{ex.Second}' は対象となる遷移 ID ではありません。");
                continue;
            }
            if (!string.Equals(firstEp.Value.To, secondEp.Value.From, StringComparison.Ordinal))
            {
                Error(diagnostics, sourceFile, loc, $"excluded_pairs の '{ex.First}' (→{firstEp.Value.To}) と '{ex.Second}' ({secondEp.Value.From}→) は連続する遷移ではありません。");
                continue;
            }
            if (coveredPairs.Contains((ex.First, ex.Second)))
            {
                var uiPair = resolveTransitionLabel is not null
                    ? $"「{resolveTransitionLabel(ex.First)}」→「{resolveTransitionLabel(ex.Second)}」"
                    : $"「{ex.First} → {ex.Second}」";
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    sourceFile,
                    loc,
                    $"対象外ペア '{ex.First} -> {ex.Second}' は既にシナリオで通過済みのため、excluded_pairs から削除できます。",
                    UiMessage: $"対象外の連続2遷移 {uiPair} は既にシナリオで通過済みのため、対象外宣言は不要です。",
                    TargetRoute: targetRoute,
                    TargetLabel: targetLabel,
                    TargetAnchor: targetAnchor));
            }
        }
    }

    private static void ValidateSystemScenarioRules(
        string sourceFile,
        SystemScenario sc,
        BusinessTask task,
        bool isPathValid,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        List<Diagnostic> diagnostics)
    {
        if (sc.Rules.Count == 0) return;
        if (task.DecisionTable is null)
        {
            Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"詳細化先作業 '{task.Id}' に判断規則（decision_table）が定義されていないため rules を指定できません。");
            return;
        }
        var rulesById = task.DecisionTable.Rules.ToFirstById(r => r.Id);
        var seen = new HashSet<string>(sc.Rules.Count, StringComparer.Ordinal);
        foreach (var ruleId in sc.Rules)
        {
            if (!seen.Add(ruleId))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{ruleId}' が rules 内で重複しています。");
                continue;
            }
            if (!rulesById.TryGetValue(ruleId, out var rule))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"作業 '{task.Id}' の判断規則に存在しないルール '{ruleId}' を指定しています。");
                continue;
            }
            if (!string.Equals(rule.Outcome, sc.Outcome, StringComparison.Ordinal))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{ruleId}' の作業結果 '{rule.Outcome}' とシナリオの終わり方 '{sc.Outcome}' が一致しません。");
                continue;
            }
            if (isPathValid)
            {
                confirmedDecisionRules.TryAdd((task.Id, ruleId), (sc.Id, sc.Name));
            }
        }
    }

    private static void ValidateBusinessScenarioRules(
        string sourceFile,
        BusinessScenario sc,
        BusinessFlowGraph graph,
        ScenarioFlowAnalysis sim,
        Dictionary<string, BusinessTask> tasks,
        Dictionary<(string TaskId, string RuleId), (string ScenarioId, string ScenarioName)> confirmedDecisionRules,
        List<Diagnostic> diagnostics)
    {
        if (sc.Rules.Count == 0) return;
        var executedOutcomes = new HashSet<(string TaskId, string OutcomeId)>();
        if (sim.Errors.Count == 0)
        {
            foreach (var tid in sim.ExecutedTransitions)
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
        }

        var seen = new HashSet<(string TaskId, string RuleId)>();
        foreach (var ruleRef in sc.Rules)
        {
            if (!seen.Add((ruleRef.Task, ruleRef.Rule)))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{ruleRef.Task}/{ruleRef.Rule}' が rules 内で重複しています。");
                continue;
            }
            if (!tasks.TryGetValue(ruleRef.Task, out var task))
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則で未定義の作業 '{ruleRef.Task}' を指定しています。");
                continue;
            }
            if (task.DecisionTable is null)
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"作業 '{task.Id}' に判断規則（decision_table）が定義されていません。");
                continue;
            }
            var rule = task.DecisionTable.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleRef.Rule, StringComparison.Ordinal));
            if (rule is null)
            {
                Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"作業 '{task.Id}' の判断規則に存在しないルール '{ruleRef.Rule}' を指定しています。");
                continue;
            }
            if (sim.Errors.Count == 0)
            {
                if (!executedOutcomes.Contains((task.Id, rule.Outcome)))
                {
                    Error(diagnostics, sourceFile, $"scenario:{sc.Id}", $"判断規則 '{task.Id}/{rule.Id}' の作業結果 '{rule.Outcome}' をシナリオの path が通っていません。");
                    continue;
                }
                confirmedDecisionRules.TryAdd((task.Id, rule.Id), (sc.Id, sc.Name));
            }
        }
    }

    private static void ValidateScreenSpecs(
        UserInterface ui,
        HashSet<string> screenIds,
        Dictionary<string, Screen> screensById,
        Dictionary<string, ScreenTransition> transitions,
        Dictionary<string, List<ScreenTransition>> transitionsByFrom,
        Dictionary<string, BusinessObject> objectsById,
        Dictionary<string, HashSet<string>> attrNamesCache,
        List<Diagnostic> diagnostics)
    {
        var specIds = new HashSet<string>(ui.ScreenSpecs.Count, StringComparer.Ordinal);
        var operatedCommon = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in ui.ScreenSpecs)
        {
            var file = spec.SourceFile;
            if (!specIds.Add(spec.Id))
            {
                Error(diagnostics, file, "id", $"画面 '{spec.Id}' の画面仕様が重複しています。");
                continue;
            }
            if (!screenIds.Contains(spec.Id))
            {
                Error(diagnostics, file, "id", $"画面仕様 '{spec.Id}' に対応する画面がユーザーインターフェース '{ui.Id}' にありません。");
            }

            var screenName = screensById.TryGetValue(spec.Id, out var screenObj) ? screenObj.Name : spec.Id;
            var screenRoute = $"/systems/{ui.SystemId}/ui/{ui.Id}/screens/{spec.Id}";
            var screenLabel = $"画面仕様「{screenName}」";

            var messageIds = new HashSet<string>(spec.Messages.Count, StringComparer.Ordinal);
            foreach (var message in spec.Messages)
            {
                if (!messageIds.Add(message.Id))
                {
                    Error(diagnostics, file, $"message:{message.Id}", $"メッセージ ID '{message.Id}' が重複しています。");
                }
            }

            var itemIds = new HashSet<string>(StringComparer.Ordinal);
            var operated = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in FlattenItems(spec.Items))
            {
                var element = $"item:{item.Id}";
                if (!itemIds.Add(item.Id))
                {
                    Error(diagnostics, file, element, $"画面項目 ID '{item.Id}' が重複しています。");
                }
                if (!string.IsNullOrEmpty(item.Object))
                {
                    if (!objectsById.TryGetValue(item.Object, out var obj))
                    {
                        Error(diagnostics, file, element, $"未定義のビジネスオブジェクト '{item.Object}' を参照しています。");
                    }
                    else if (!string.IsNullOrEmpty(item.Attribute) && !GetAttributeNames(obj, objectsById, attrNamesCache).Contains(item.Attribute))
                    {
                        Error(diagnostics, file, element, $"ビジネスオブジェクト '{item.Object}' に属性 '{item.Attribute}' がありません。");
                    }
                }
                var validationIds = new HashSet<string>(item.Validations.Count, StringComparer.Ordinal);
                foreach (var validation in item.Validations)
                {
                    if (!validationIds.Add(validation.Id))
                    {
                        Error(diagnostics, file, element, $"入力チェック ID '{validation.Id}' が重複しています。");
                    }
                    if (!string.IsNullOrEmpty(validation.Message) && !messageIds.Contains(validation.Message))
                    {
                        Error(diagnostics, file, element, $"未定義のメッセージ '{validation.Message}' を参照しています。");
                    }
                }
                foreach (var trId in item.Transitions)
                {
                    operated.Add(trId);
                    if (!transitions.TryGetValue(trId, out var tr))
                    {
                        Error(diagnostics, file, element, $"ユーザーインターフェース '{ui.Id}' に未定義の画面遷移 '{trId}' を参照しています。");
                    }
                    else if (tr.From != "*" && !string.Equals(tr.From, spec.Id, StringComparison.Ordinal))
                    {
                        Error(diagnostics, file, element, $"画面遷移 '{trId}' の遷移元は画面 '{spec.Id}' ではありません。");
                    }
                    else if (tr.From == "*")
                    {
                        operatedCommon.Add(trId);
                    }
                }
                if (item.Kind == "action")
                {
                    if (item.Transitions.Count == 0 && string.IsNullOrWhiteSpace(item.NoTransition))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            file,
                            element,
                            $"操作の画面項目 '{item.Id}' が画面遷移を指していません。画面遷移を指定するか、no_transition に理由を記述してください。",
                            UiMessage: $"操作項目「{item.Name}」に画面遷移が設定されていません。画面遷移を紐付けるか、画面遷移を起こさない理由を記述してください。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"item-{item.Id}"));
                    }
                    else if (item.Transitions.Count > 0 && !string.IsNullOrWhiteSpace(item.NoTransition))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            file,
                            element,
                            $"操作の画面項目 '{item.Id}' は画面遷移を指しているため、no_transition を削除できます。",
                            UiMessage: $"操作項目「{item.Name}」には画面遷移が設定されているため、画面遷移を起こさない理由の記述は不要です。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"item-{item.Id}"));
                    }
                }
            }

            // 画面から出る画面遷移ごとに、操作の画面項目との対応または対象外理由（no_operation_item）を決定論的に検査する（ADR-60）
            if (transitionsByFrom.TryGetValue(spec.Id, out var outgoing))
            {
                foreach (var tr in outgoing)
                {
                    var hasOp = operated.Contains(tr.Id);
                    var hasReason = !string.IsNullOrWhiteSpace(tr.NoOperationItem);
                    if (!hasOp && !hasReason)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            file,
                            $"transition:{tr.Id}",
                            $"画面 '{spec.Id}' から出る画面遷移 '{tr.Id}' を起こす操作の画面項目がありません。操作の画面項目を紐付けるか、画面遷移に no_operation_item で理由を記述してください。",
                            UiMessage: $"画面遷移「{tr.Event}」に対応する操作の画面項目が未設定です。操作の画面項目を紐付けるか、画面項目を持たない理由を記述してください。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"op-{tr.Id}"));
                    }
                    else if (hasOp && hasReason)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Warning,
                            ui.SourceFile,
                            $"transition:{tr.Id}",
                            $"画面遷移 '{tr.Id}' には操作の画面項目があるため、no_operation_item を削除できます。",
                            UiMessage: $"画面遷移「{tr.Event}」には操作の画面項目が設定されているため、画面項目を持たない理由の記述は不要です。",
                            TargetRoute: screenRoute,
                            TargetLabel: screenLabel,
                            TargetAnchor: $"op-{tr.Id}"));
                    }
                }
            }
        }

        if (transitionsByFrom.TryGetValue("*", out var commonTransitions))
        {
            foreach (var tr in commonTransitions)
            {
                if (operatedCommon.Contains(tr.Id) && !string.IsNullOrWhiteSpace(tr.NoOperationItem))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        ui.SourceFile,
                        $"transition:{tr.Id}",
                        $"画面遷移 '{tr.Id}' には操作の画面項目があるため、no_operation_item を削除できます。",
                        UiMessage: $"全画面共通の画面遷移「{tr.Event}」には操作の画面項目が設定されているため、画面項目を持たない理由の記述は不要です。",
                        TargetRoute: $"/systems/{ui.SystemId}/ui/{ui.Id}",
                        TargetLabel: $"画面遷移「{ui.Name}」"));
                }
            }
        }
    }

    public static IEnumerable<ScreenItem> FlattenItems(IEnumerable<ScreenItem> items)
    {
        var list = new List<ScreenItem>();
        CollectItems(items, list);
        return list;
    }

    private static void CollectItems(IEnumerable<ScreenItem> items, List<ScreenItem> output)
    {
        foreach (var item in items)
        {
            output.Add(item);
            if (item.Items.Count > 0)
            {
                CollectItems(item.Items, output);
            }
        }
    }

    private static HashSet<string> GetAttributeNames(
        BusinessObject obj,
        Dictionary<string, BusinessObject> objectsById,
        Dictionary<string, HashSet<string>> cache)
    {
        if (cache.TryGetValue(obj.Id, out var cached)) return cached;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var cur = obj; cur is not null && visited.Add(cur.Id);
             cur = !string.IsNullOrEmpty(cur.Extends) && objectsById.TryGetValue(cur.Extends, out var parent) ? parent : null)
        {
            foreach (var attr in cur.Attributes)
            {
                names.Add(attr.Name);
            }
        }
        cache[obj.Id] = names;
        return names;
    }

    private static HashSet<string> ComputeReachableNodes(string startId, IEnumerable<(string From, string To)> edges)
    {
        var adj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (from, to) in edges)
        {
            if (!adj.TryGetValue(from, out var list))
            {
                list = [];
                adj[from] = list;
            }
            list.Add(to);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { startId };
        var queue = new Queue<string>();
        queue.Enqueue(startId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!adj.TryGetValue(cur, out var nexts)) continue;
            foreach (var next in nexts)
            {
                if (visited.Add(next)) queue.Enqueue(next);
            }
        }
        return visited;
    }

    private static void ValidateClassDiagramLayout(
        ClassDiagramLayout layout,
        IReadOnlyList<BusinessObject> allObjects,
        Dictionary<string, BusinessObject> objectsById,
        List<Diagnostic> diagnostics)
    {
        const string file = "layouts/class-diagram.yaml";
        const string layoutRoute = "/business/objects";
        const string layoutLabel = "ビジネスオブジェクト（クラス図）";
        static string ViewDisplayLabel(string key) =>
            string.Equals(key, "all", StringComparison.Ordinal) ? "全体"
            : key.StartsWith("group:", StringComparison.Ordinal) ? $"グループ「{key["group:".Length..].Trim()}」"
            : key;

        var validGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var obj in allObjects)
        {
            if (!string.IsNullOrWhiteSpace(obj.Group)) validGroups.Add(obj.Group.Trim());
        }

        foreach (var (viewKey, view) in layout.Views)
        {
            var viewLabel = ViewDisplayLabel(viewKey);
            if (viewKey.StartsWith("group:", StringComparison.Ordinal))
            {
                var groupName = viewKey["group:".Length..].Trim();
                if (!validGroups.Contains(groupName))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}",
                        $"レイアウトビュー '{viewKey}' のグループ '{groupName}' に属するビジネスオブジェクトがありません。",
                        UiMessage: $"クラス図の配置定義にあるグループ「{groupName}」に属するビジネスオブジェクトがありません。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }

            foreach (var nodeId in view.Nodes.Keys)
            {
                if (!objectsById.ContainsKey(nodeId))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.nodes.{nodeId}",
                        $"レイアウトに未定義のビジネスオブジェクト '{nodeId}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の配置定義に、モデルに存在しないビジネスオブジェクト（{nodeId}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }

            foreach (var parentId in view.Inheritances.Keys)
            {
                if (!objectsById.ContainsKey(parentId))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.inheritances.{parentId}",
                        $"レイアウトの継承設定に未定義のビジネスオブジェクト '{parentId}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の継承配線定義に、モデルに存在しないビジネスオブジェクト（{parentId}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }

            for (var i = 0; i < view.Edges.Count; i++)
            {
                var edge = view.Edges[i];
                if (!objectsById.ContainsKey(edge.From))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.edges[{i}]",
                        $"レイアウトの関係線に未定義のビジネスオブジェクト '{edge.From}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の関係線定義に、モデルに存在しないビジネスオブジェクト（{edge.From}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
                if (!objectsById.ContainsKey(edge.To))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Warning,
                        file,
                        $"views.{viewKey}.edges[{i}]",
                        $"レイアウトの関係線に未定義のビジネスオブジェクト '{edge.To}' が含まれています。",
                        UiMessage: $"クラス図（{viewLabel}）の関係線定義に、モデルに存在しないビジネスオブジェクト（{edge.To}）が含まれています。",
                        TargetRoute: layoutRoute,
                        TargetLabel: layoutLabel));
                }
            }
        }
    }

    private static void Error(List<Diagnostic> diagnostics, string file, string element, string message) =>
        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, file, element, message));
}
