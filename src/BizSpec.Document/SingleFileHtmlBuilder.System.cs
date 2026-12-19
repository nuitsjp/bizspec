using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    private static UiPageIndex BuildUiPageIndex(HtmlRenderContext ctx, SystemDefinition sys, UserInterface ui)
    {
        var uiGraph = ctx.Analysis.GetUiGraph(ui);
        var specsById = ui.ScreenSpecs.ToFirstById(s => s.Id);

        // 1 パスで画面ごとの「通るシナリオ」を集計
        var passingByScreen = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
        var testCasesByItem = new Dictionary<(string Screen, string Item), List<string>>();
        foreach (var suc in sys.SystemUseCases
            .Where(u => u.Kind == "user" && string.Equals(u.Ui, ui.Id, StringComparison.Ordinal))
            .OrderBy(u => u.Id, StringComparer.Ordinal))
        {
            foreach (var sc in suc.Scenarios)
            {
                var steps = ctx.Analysis.GetScreenSteps(sc, ui);
                if (steps is null) continue;
                var testLink = SystemTestCaseLink(sys, suc, sc);
                var link = $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}\">{SvgHelper.Esc(sc.Name)}</a>";
                foreach (var step in steps)
                {
                    var screenId = step.ScreenId;
                    if (screenId is null) continue;
                    if (!passingByScreen.TryGetValue(screenId, out var byTrans))
                    {
                        byTrans = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                        passingByScreen[screenId] = byTrans;
                    }
                    var tid = step.Transition.Id;
                    if (!byTrans.TryGetValue(tid, out var links))
                    {
                        links = [];
                        byTrans[tid] = links;
                    }
                    if (!links.Contains(link)) links.Add(link);

                    foreach (var item in step.OperationItems.Concat(step.Inputs.Select(input => input.Item)).Concat(step.MissingRequiredInputs))
                    {
                        var key = (screenId, item.Id);
                        if (!testCasesByItem.TryGetValue(key, out var cases))
                        {
                            cases = [];
                            testCasesByItem.Add(key, cases);
                        }
                        if (!cases.Contains(testLink)) cases.Add(testLink);
                    }
                }
            }
        }

        // 1 パスで入力チェック網羅エントリを UI・画面別に分類
        var coverageEntries = new List<InputValidationEntry>();
        var confirmationsByScreen = new Dictionary<string, Dictionary<(string Item, string Validation), List<string>>>(StringComparer.Ordinal);
        if (ctx.InputCoverage is { } report)
        {
            foreach (var e in report.Entries)
            {
                if (!ReferenceEquals(e.Ui, ui)) continue;
                coverageEntries.Add(e);
                if (e.Status != PairCoverageStatus.Covered) continue;
                if (!confirmationsByScreen.TryGetValue(e.Screen.Id, out var screenMap))
                {
                    screenMap = [];
                    confirmationsByScreen[e.Screen.Id] = screenMap;
                }
                var key = (e.Item.Id, e.Validation.Id);
                if (!screenMap.ContainsKey(key))
                {
                    screenMap[key] = e.ConfirmedBy.Select(x => ScenarioLink(e, x.UseCase, x.Scenario)).ToList();
                }
            }
        }

        return new UiPageIndex
        {
            ScreensById = uiGraph.ScreensById,
            SpecsById = specsById,
            PassingByScreen = passingByScreen,
            ConfirmationsByScreen = confirmationsByScreen,
            CoverageEntries = coverageEntries,
            TestCasesByItem = testCasesByItem,
        };
    }

    private string RenderSystemsOverview(HtmlRenderContext ctx)
    {
        var tasksById = ctx.Analysis.TasksById;
        var isDevMode = ctx.IsDevMode;

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<h1>システム</h1>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\"><h2>システム一覧</h2>");
        sb.Append(RenderTable(
            ["システム", "概要", "担う作業", "構成", "網羅状況"],
            ctx.OrderedSystems.Select(sys =>
            {
                var refinedTaskNames = sys.SystemUseCases
                    .OrderBy(s => s.Id, StringComparer.Ordinal)
                    .Select(s => tasksById.TryGetValue(s.Refines, out var t) ? t.Name : s.Refines)
                    .ToList();
                var tasksText = refinedTaskNames.Count > 0 ? SvgHelper.Esc(string.Join("、", refinedTaskNames)) : "—";
                int sysCovTr = 0, sysTotTr = 0, sysCovPairs = 0, sysExPairs = 0, sysUncovPairs = 0;
                foreach (var ui in sys.UserInterfaces)
                {
                    var (uiCov, _) = ctx.Analysis.GetUiCoverage(sys, ui);
                    sysCovTr += uiCov.Coverage.CoveredTransitions;
                    sysTotTr += uiCov.Coverage.TotalTransitions;
                    sysCovPairs += uiCov.Coverage.CoveredPairs;
                    sysExPairs += uiCov.Coverage.ExcludedPairs;
                    sysUncovPairs += uiCov.Coverage.UncoveredPairs;
                }
                foreach (var suc in sys.SystemUseCases)
                {
                    if (suc.Kind != "service") continue;
                    var (scCov, _) = ctx.Analysis.GetSystemCoverage(sys, suc);
                    sysCovTr += scCov.CoveredTransitions;
                    sysTotTr += scCov.TotalTransitions;
                    sysCovPairs += scCov.CoveredPairs;
                    sysExPairs += scCov.ExcludedPairs;
                    sysUncovPairs += scCov.UncoveredPairs;
                }
                var sysSummary = new LayerCoverageSummary(sysCovTr, sysTotTr, sysCovPairs, sysExPairs, sysUncovPairs);
                return new[]
                {
                    $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}\">{SvgHelper.Esc(sys.Name)}</a>",
                    Editable(sys.Summary, sys.SourceFile, ["summary"], isDevMode),
                    tasksText,
                    $"<span class=\"nowrap\">UI {sys.UserInterfaces.Count} / UC {sys.SystemUseCases.Count}</span>",
                    FormatLayerCoverageCell(sysSummary),
                };
            }),
            firstColName: true));
        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderSystemOverview(HtmlRenderContext ctx, SystemDefinition sys)
    {
        var model = ctx.Model;
        var tasksById = ctx.Analysis.TasksById;
        var isDevMode = ctx.IsDevMode;

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/systems\">システム</a></div>");
        sb.Append($"<h1>{Editable(sys.Name, sys.SourceFile, ["name"], isDevMode)}</h1>");
        if (!string.IsNullOrWhiteSpace(sys.Summary) || isDevMode)
        {
            sb.Append($"<p class=\"lead\">{Editable(sys.Summary, sys.SourceFile, ["summary"], isDevMode)}</p>");
        }
        sb.Append("</header>");

        if (sys.SystemUseCases.Count > 0)
        {
            sb.Append("<section class=\"section\">");
            sb.Append(RenderDiagramCard($"uc {sys.Name}", _useCaseDiagram.RenderSystem(model, sys), ""));

            sb.Append("<h2>システムユースケース一覧</h2>");
            sb.Append(RenderTable(
                ["システムユースケース", "種別", "詳細化する作業", "概要", "網羅状況"],
                sys.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal).Select(s =>
                {
                    var (cov, _) = ctx.Analysis.GetSystemCoverage(sys, s);
                    var taskName = tasksById.TryGetValue(s.Refines, out var t) ? t.Name : s.Refines;
                    return new[]
                    {
                        $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(s.Id)}\">{SvgHelper.Esc(s.Name)}</a>",
                        $"<span class=\"nowrap\">{SvgHelper.Esc(s.Kind == "service" ? "自動処理" : "ユーザー操作")}</span>",
                        $"<span class=\"nowrap\">{SvgHelper.Esc(taskName)}</span>",
                        Editable(s.Summary, s.SourceFile, ["summary"], isDevMode),
                        FormatCoverageSummaryCell(cov, s.Scenarios.Count),
                    };
                }),
                firstColName: true));
            sb.Append("</section>");
        }

        if (sys.UserInterfaces.Count > 0)
        {
            sb.Append("<section class=\"section\"><h2>ユーザーインターフェース</h2>");
            sb.Append(RenderTable(
                ["ユーザーインターフェース", "説明", "画面数", "網羅状況"],
                sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal).Select(u =>
                {
                    var (uiCov, _) = ctx.Analysis.GetUiCoverage(sys, u);
                    var ucCount = sys.SystemUseCases.Count(s => s.Kind == "user" && string.Equals(s.Ui, u.Id, StringComparison.Ordinal));
                    var cell = FormatUiCoverageSummaryCell(uiCov.Coverage, ucCount, uiCov.UnscopedTransitions.Count);
                    return new[]
                    {
                        $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/ui/{SvgHelper.Esc(u.Id)}\">{SvgHelper.Esc(u.Name)}</a>",
                        Editable(u.Description, u.SourceFile, ["description"], isDevMode),
                        u.Screens.Count.ToString(),
                        cell,
                    };
                }),
                firstColName: true));
            sb.Append("</section>");
        }

        return sb.ToString();
    }

    private string RenderUserInterface(HtmlRenderContext ctx, SystemDefinition sys, UserInterface ui, UiPageIndex uiIndex)
    {
        var isDevMode = ctx.IsDevMode;
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append($"<div class=\"eyebrow\"><a href=\"#/systems\">システム</a> / <a href=\"#/systems/{SvgHelper.Esc(sys.Id)}\">{SvgHelper.Esc(sys.Name)}</a> / 画面遷移</div>");
        sb.Append($"<h1>{Editable(ui.Name, ui.SourceFile, ["name"], isDevMode)}</h1>");
        if (!string.IsNullOrWhiteSpace(ui.Description) || isDevMode)
        {
            sb.Append($"<p class=\"lead\">{Editable(ui.Description, ui.SourceFile, ["description"], isDevMode)}</p>");
        }
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        var (uiCov, uiCoveredTids) = ctx.Analysis.GetUiCoverage(sys, ui);
        var prepared = _stateMachine.Prepare(ui, isScoped: false);
        sb.Append(RenderDiagramCard(
            $"stm {ui.Name}",
            _stateMachine.RenderPrepared(
                prepared,
                coveredTransitions: uiCoveredTids,
                useSharedMarkers: true,
                screenRoutePrefix: $"#/systems/{sys.Id}/ui/{ui.Id}/screens/"),
            RenderCoverageBadges(uiCov.Coverage)));

        var commonOps = new List<ScreenTransition>();
        var globalNavs = new List<ScreenTransition>();
        var screenInternals = new Dictionary<string, List<ScreenTransition>>(StringComparer.Ordinal);
        var outgoing = new Dictionary<string, List<ScreenTransition>>(StringComparer.Ordinal);
        foreach (var t in ui.Transitions)
        {
            if (t.From == "*")
            {
                if (t.To == "*") commonOps.Add(t);
                else globalNavs.Add(t);
            }
            else if (string.Equals(t.From, t.To, StringComparison.Ordinal))
            {
                if (!screenInternals.TryGetValue(t.From, out var list)) screenInternals[t.From] = list = [];
                list.Add(t);
            }
            else
            {
                if (!outgoing.TryGetValue(t.From, out var list)) outgoing[t.From] = list = [];
                list.Add(t);
            }
        }

        var screensById = uiIndex.ScreensById;
        if (commonOps.Count > 0 || globalNavs.Count > 0)
        {
            sb.Append("<h2>内部遷移・ダイレクト遷移（全画面共通）</h2>");
            var rows = new List<string[]>(commonOps.Count + globalNavs.Count);
            foreach (var t in commonOps)
            {
                var effCell = string.IsNullOrWhiteSpace(t.Effect) && !isDevMode
                    ? "—"
                    : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode);
                rows.Add(["内部遷移", Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode), effCell, "現在画面を維持"]);
            }
            foreach (var t in globalNavs)
            {
                var destHtml = screensById.TryGetValue(t.To, out var sc) ? ScreenLink(sys, ui, sc) : SvgHelper.Esc(t.To);
                var effCell = string.IsNullOrWhiteSpace(t.Effect) && !isDevMode
                    ? "—"
                    : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode);
                rows.Add(["ローカル遷移（サイドメニュー）", Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode), effCell, destHtml]);
            }
            sb.Append(RenderTable(["種別", "アクターの操作・イベント", "システムの振る舞い", "遷移先"], rows, firstColName: true));
        }

        sb.Append("<h2>画面</h2>");
        if (screenInternals.Count > 0)
        {
            sb.Append(RenderTable(
                ["画面", "説明", "内部遷移（画面内操作）", "そこから出る画面遷移"],
                ui.Screens.Select(s => new[]
                {
                    ScreenLink(sys, ui, s),
                    Editable(s.Description, ui.SourceFile, ["screens", $"id={s.Id}", "description"], isDevMode),
                    screenInternals.TryGetValue(s.Id, out var ints)
                        ? string.Join("、", ints.Select(t => FormatEditableTransitionLabel(t, ui.SourceFile, isDevMode)))
                        : "—",
                    outgoing.TryGetValue(s.Id, out var evs)
                        ? string.Join("、", evs.Select(t => FormatEditableTransitionLabel(t, ui.SourceFile, isDevMode)))
                        : "—",
                }),
                firstColName: true));
        }
        else
        {
            sb.Append(RenderTable(
                ["画面", "説明", "そこから出る画面遷移"],
                ui.Screens.Select(s => new[]
                {
                    ScreenLink(sys, ui, s),
                    Editable(s.Description, ui.SourceFile, ["screens", $"id={s.Id}", "description"], isDevMode),
                    outgoing.TryGetValue(s.Id, out var evs)
                        ? string.Join("、", evs.Select(t => FormatEditableTransitionLabel(t, ui.SourceFile, isDevMode)))
                        : "—",
                }),
                firstColName: true));
        }

        sb.Append(RenderUiCoverageDetails(uiCov, sys, ui, isDevMode));
        sb.Append(RenderInputValidationCoverage(uiIndex.CoverageEntries, ui));
        sb.Append("</section>");
        return sb.ToString();
    }

    // 画面遷移のメニュー項目を開くと、その下に画面の一覧（各画面の画面仕様へのリンク）を表示する
    private static void AppendUiNav(StringBuilder sb, SystemDefinition sys, UserInterface ui, string label, string toggleChevron)
    {
        var uiRoute = $"/systems/{sys.Id}/ui/{ui.Id}";
        sb.Append($"<div class=\"nav-tree\" data-nav-tree=\"ui:{SvgHelper.Esc(sys.Id)}:{SvgHelper.Esc(ui.Id)}\">");
        sb.Append("<div class=\"nav-row\">");
        sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"{SvgHelper.Esc(label)} の画面を開閉\">{toggleChevron}</button>");
        sb.Append($"<a class=\"nav-link nav-item-l2\" data-nav-route=\"{SvgHelper.Esc(uiRoute)}\" href=\"#{SvgHelper.Esc(uiRoute)}\">{SvgHelper.Esc(label)}</a>");
        sb.Append("</div>");
        sb.Append("<div class=\"nav-branch nav-scenarios\">");
        foreach (var screen in ui.Screens)
        {
            var route = ScreenRoute(sys, ui, screen.Id);
            sb.Append($"<a class=\"nav-link nav-item-scenario\" data-nav-route=\"{SvgHelper.Esc(route)}\" href=\"#{SvgHelper.Esc(route)}\">{SvgHelper.Esc(screen.Name)}</a>");
        }
        sb.Append("</div></div>");
    }

    private string RenderSystemUseCase(
        HtmlRenderContext ctx,
        SystemDefinition sys,
        SystemUseCase suc,
        UseCaseCoverageReport coverage,
        HashSet<string> coveredSet,
        UserInterface? targetUi,
        HashSet<string>? scopeSet,
        ActivitySvgRenderer.PreparedLayout? preparedActivity,
        StateMachineSvgRenderer.PreparedLayout? preparedStm)
    {
        var tasksById = ctx.Analysis.TasksById;
        var actorsById = ctx.Analysis.ActorsById;
        var objectsById = ctx.Analysis.ObjectsById;
        var isDevMode = ctx.IsDevMode;

        var task = tasksById[suc.Refines];
        var outcomesById = task.Outcomes.ToFirstById(o => o.Id);
        var outcomeNamesById = new Dictionary<string, string>(task.Outcomes.Count, StringComparer.Ordinal);
        foreach (var oc in task.Outcomes) outcomeNamesById.TryAdd(oc.Id, oc.Name);

        var referencingBucs = ctx.BucsByTaskId.TryGetValue(task.Id, out var bucs) ? bucs : [];

        var kindLabel = suc.Kind == "service" ? "サービスユースケース" : "ユーザーユースケース";
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append($"<div class=\"eyebrow\"><a href=\"#/systems\">システム</a> / <a href=\"#/systems/{SvgHelper.Esc(sys.Id)}\">{SvgHelper.Esc(sys.Name)}</a> / {kindLabel}</div>");
        sb.Append($"<h1>{Editable(suc.Name, suc.SourceFile, ["name"], isDevMode)}</h1>");
        sb.Append("</header>");

        var bucLinks = referencingBucs.Count > 0
            ? "（使用元：" + string.Join("、", referencingBucs.Select(b => $"<a href=\"#/business/use-cases/{SvgHelper.Esc(b.Id)}\">{SvgHelper.Esc(b.Name)}</a>")) + "）"
            : "";
        var actorName = actorsById.TryGetValue(task.Actor, out var a) ? a.Name : task.Actor;

        sb.Append("<section class=\"section\">");
        sb.Append("<dl class=\"facts\">");
        sb.Append($"<dt>詳細化する作業</dt><dd>{SvgHelper.Esc(task.Name)}（{SvgHelper.Esc(FormatTaskKind(task.Kind))}）{bucLinks}</dd>");
        sb.Append($"<dt>担い手</dt><dd>{SvgHelper.Esc(actorName)}</dd>");
        if (targetUi is not null)
        {
            sb.Append($"<dt>画面遷移</dt><dd><a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/ui/{SvgHelper.Esc(targetUi.Id)}\">{SvgHelper.Esc(targetUi.Name)}</a></dd>");
        }
        sb.Append($"<dt>概要</dt><dd>{Editable(suc.Summary, suc.SourceFile, ["summary"], isDevMode)}</dd>");
        sb.Append($"<dt>きっかけ</dt><dd>{Editable(suc.Trigger, suc.SourceFile, ["trigger"], isDevMode)}</dd>");
        sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(suc.Preconditions, suc.SourceFile, ["preconditions"], isDevMode)}</dd>");
        // 詳細化元作業の作業結果ごとの事後条件を引き継いで表示する（ADR-62）
        sb.Append("<dt>事後条件</dt><dd><ul class=\"post-groups\">");
        foreach (var oc in task.Outcomes)
        {
            sb.Append($"<li><b>{Editable(oc.Name, task.SourceFile, ["outcomes", $"id={oc.Id}", "name"], isDevMode)}</b>");
            if (oc.Postconditions.Count == 1)
            {
                sb.Append($"：{Editable(oc.Postconditions[0].Text, task.SourceFile, ["outcomes", $"id={oc.Id}", "postconditions", $"id={oc.Postconditions[0].Id}", "text"], isDevMode)}");
            }
            else if (oc.Postconditions.Count > 1)
            {
                sb.Append("<ul class=\"post-sub\">");
                for (var i = 0; i < oc.Postconditions.Count; i++)
                {
                    sb.Append($"<li>{Editable(oc.Postconditions[i].Text, task.SourceFile, ["outcomes", $"id={oc.Id}", "postconditions", $"id={oc.Postconditions[i].Id}", "text"], isDevMode)}</li>");
                }
                sb.Append("</ul>");
            }
            sb.Append("</li>");
        }
        sb.Append("</ul></dd>");
        sb.Append("</dl>");

        var taskRuleCov = task.DecisionTable is not null ? ctx.DecisionRuleCoverage.ForTask(task.Id) : null;
        var statusBar = RenderCoverageBadges(coverage, taskRuleCov);

        if (suc.Kind == "service" && preparedActivity is not null)
        {
            sb.Append(RenderDiagramCard($"act {suc.Name}", _activity.RenderPrepared(preparedActivity, useSharedMarkers: true), statusBar));
        }
        else if (targetUi is not null && preparedStm is not null)
        {
            sb.Append(RenderDiagramCard(
                $"stm {targetUi.Name}",
                _stateMachine.RenderPrepared(
                    preparedStm,
                    scopeSet,
                    coveredSet,
                    markerSuffix: suc.Id,
                    useSharedMarkers: true,
                    screenRoutePrefix: $"#/systems/{sys.Id}/ui/{targetUi.Id}/screens/"),
                statusBar));
        }

        if (task.DecisionTable is not null && taskRuleCov is not null)
        {
            sb.Append(RenderDecisionTableSection(task, taskRuleCov, isDevMode));
        }

        // Clean scenario index table -> navigates to dedicated scenario page
        sb.Append("<h2>シナリオ一覧</h2>");
        sb.Append(RenderTable(
            ["シナリオ", "目的", "終わり方（作業結果）"],
            suc.Scenarios.Select(sc =>
            {
                var ocName = outcomesById.TryGetValue(sc.Outcome, out var oc) ? oc.Name : sc.Outcome;
                var href = $"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}";
                return new[]
                {
                    $"<a class=\"sc-link\" href=\"{href}\">{SvgHelper.Esc(sc.Name)} →</a>",
                    Editable(sc.Purpose, suc.SourceFile, ["scenarios", $"id={sc.Id}", "purpose"], isDevMode),
                    $"<span class=\"nowrap\">{SvgHelper.Esc(ocName)}</span>",
                };
            }),
            firstColName: true));

        sb.Append(RenderCoverageDetails(
            coverage,
            suc.SourceFile,
            isDevMode,
            viaLabel: suc.Kind == "service" ? "経由する節点" : "経由する画面",
            viaRouteResolver: targetUi is not null ? id => ScreenRoute(sys, targetUi, id) : null));

        if (suc.Kind == "service")
        {
            sb.Append("<h2>処理</h2>");
            sb.Append(RenderTable(
                ["処理", "説明"],
                suc.Nodes.Where(n => n.Kind == "action").Select(n => new[]
                {
                    Editable(n.Name ?? "", suc.SourceFile, ["nodes", $"id={n.Id}", "name"], isDevMode),
                    Editable(n.Description ?? "", suc.SourceFile, ["nodes", $"id={n.Id}", "description"], isDevMode),
                }),
                firstColName: true));

            var serviceNodesById = ctx.Analysis.GetServiceGraph(suc).Nodes;
            var guardedTransitions = suc.Transitions
                .Where(t => !string.IsNullOrWhiteSpace(t.Guard)
                    || (serviceNodesById.TryGetValue(t.From, out var fn) && fn.Kind == "decision"))
                .ToList();
            if (guardedTransitions.Count > 0)
            {
                string ServiceNodeLabel(string nodeId) =>
                    serviceNodesById.TryGetValue(nodeId, out var n)
                        ? n.FormatDisplayName(outcomeNamesById, includeEndOutcome: true)
                        : nodeId;
                sb.Append("<h2>分岐条件</h2>");
                sb.Append(RenderTable(
                    ["分岐", "条件", "次の処理"],
                    guardedTransitions.Select(t => new[]
                    {
                        SvgHelper.Esc(ServiceNodeLabel(t.From)),
                        Editable(t.Guard ?? "", suc.SourceFile, ["transitions", $"id={t.Id}", "guard"], isDevMode),
                        SvgHelper.Esc(ServiceNodeLabel(t.To)),
                    }),
                    firstColName: true));
            }
        }

        if (suc.Objects.Count > 0)
        {
            sb.Append("<details class=\"ref-fold\"><summary>扱う情報の詳細を表示</summary>");
            sb.Append(RenderTable(
                ["ビジネスオブジェクト", "使い方"],
                suc.Objects.Select((o, idx) => new[]
                {
                    objectsById.ContainsKey(o.Object) ? ObjectLink(o.Object, objectsById) : SvgHelper.Esc(o.Object),
                    Editable(o.Usage, suc.SourceFile, ["objects", idx.ToString(), "usage"], isDevMode),
                }),
                firstColName: true));
            sb.Append("</details>");
        }

        sb.Append("</section>");
        return sb.ToString();
    }
}
