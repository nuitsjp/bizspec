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

    private static string ScreenRoute(SystemDefinition sys, UserInterface ui, string screenId) =>
        $"/systems/{sys.Id}/ui/{ui.Id}/screens/{screenId}";

    private static string ScreenLink(SystemDefinition sys, UserInterface ui, Screen screen) =>
        $"<a href=\"#{SvgHelper.Esc(ScreenRoute(sys, ui, screen.Id))}\">{SvgHelper.Esc(screen.Name)}</a>";

    private static string RenderScreenSpecPage(
        HtmlRenderContext ctx,
        SystemDefinition sys,
        UserInterface ui,
        Screen screen,
        UiPageIndex uiIndex)
    {
        var isDevMode = ctx.IsDevMode;
        uiIndex.SpecsById.TryGetValue(screen.Id, out var spec);
        var screensById = uiIndex.ScreensById;
        var uiGraph = ctx.Analysis.GetUiGraph(ui);
        var uiRoute = $"/systems/{sys.Id}/ui/{ui.Id}";

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append($"<div class=\"eyebrow\"><a href=\"#/systems\">システム</a> / <a href=\"#/systems/{SvgHelper.Esc(sys.Id)}\">{SvgHelper.Esc(sys.Name)}</a> / <a href=\"#{SvgHelper.Esc(uiRoute)}\">{SvgHelper.Esc(ui.Name)}</a> / 画面仕様</div>");
        sb.Append($"<h1>{Editable(screen.Name, ui.SourceFile, ["screens", $"id={screen.Id}", "name"], isDevMode)}</h1>");
        if (!string.IsNullOrWhiteSpace(screen.Description) || isDevMode)
        {
            sb.Append($"<p class=\"lead\">{Editable(screen.Description, ui.SourceFile, ["screens", $"id={screen.Id}", "description"], isDevMode)}</p>");
        }
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        if (spec is null)
        {
            sb.Append("<p class=\"note\">この画面の画面仕様は未記述です。</p>");
        }
        else
        {
            var itemsById = ModelValidator.FlattenItems(spec.Items).ToFirstById(item => item.Id);
            var screenRoute = ScreenRoute(sys, ui, screen.Id);
            sb.Append("<div class=\"screen-inspector\">");
            if (spec.ImageData is { } image)
            {
                sb.Append("<div><h2>画面イメージ</h2>");
                sb.Append("<figure class=\"screen-image\"><div class=\"screen-frame\">");
                sb.Append($"<div class=\"screen-frame-bar\" aria-hidden=\"true\"><span class=\"screen-frame-dots\"><i></i><i></i><i></i></span><span class=\"screen-frame-title\">{SvgHelper.Esc(screen.Name)}</span></div>");
                // ADR-44（配布モードはデータ URI 埋め込み）・ADR-55（開発モードはローカルサーバー配信）
                var imgSrc = isDevMode
                    ? $"/api/images/{Uri.EscapeDataString(sys.Id)}/{Uri.EscapeDataString(ui.Id)}/{Uri.EscapeDataString(spec.Image!)}?v={image.ContentHash}"
                    : image.ToDataUri();
                sb.Append($"<div class=\"screen-image-map\"><img src=\"{SvgHelper.Esc(imgSrc)}\" loading=\"lazy\" alt=\"{SvgHelper.Esc(screen.Name)}の画面イメージ\">");
                if (ctx.Analysis.Model.ScreenLayout is { } layout)
                {
                    foreach (var position in layout.Items.Where(p => p.System == sys.Id && p.Ui == ui.Id && p.Screen == screen.Id))
                    {
                        var item = itemsById[position.Item];
                        var point = FormattableString.Invariant($"left:{position.X}%;top:{position.Y}%");
                        sb.Append($"<a class=\"screen-item-marker\" href=\"#{SvgHelper.Esc(screenRoute)}?anchor=item-{SvgHelper.Esc(item.Id)}\" data-screen-item=\"item-{SvgHelper.Esc(item.Id)}\" style=\"{point}\" aria-label=\"{SvgHelper.Esc(item.Name)}\" title=\"{SvgHelper.Esc(item.Name)}\"></a>");
                    }
                }
                sb.Append("</div></div></figure></div>");
            }

            RenderScreenItemDetails(sb, sys, ui, screen, spec, itemsById.Values, uiIndex, uiGraph);
            sb.Append("</div>");
            sb.Append("<h2>画面項目</h2>");
            var rows = new List<(string? Anchor, string[] Cells)>();
            var confirmations = uiIndex.ConfirmationsByScreen.TryGetValue(screen.Id, out var conf)
                ? conf
                : [];
            var messagesById = uiGraph.SpecIndexByScreenId.TryGetValue(screen.Id, out var specIndex)
                ? specIndex.MessagesById
                : spec.Messages.ToFirstById(m => m.Id);
            AppendScreenItemRows(rows, spec.Items, [], "", spec, messagesById, confirmations,
                ctx.Analysis.ObjectsById, screenRoute, isDevMode);
            sb.Append(RenderAnchoredTable(
                ["No.", "項目名", "区分", "コントロール", "ビジネスオブジェクト・属性", "型", "桁", "必須", "初期値", "入力チェック", "説明"],
                rows));
        }

        IReadOnlyDictionary<string, List<ScreenItem>> actionItemsByTransition =
            uiGraph.SpecIndexByScreenId.TryGetValue(screen.Id, out var sIdx)
                ? sIdx.OperationsByTransitionId
                : new Dictionary<string, List<ScreenItem>>(StringComparer.Ordinal);
        var operations = ui.Transitions
            .Where(t => string.Equals(t.From, screen.Id, StringComparison.Ordinal)
                        || (t.From == "*" && actionItemsByTransition.ContainsKey(t.Id)))
            .ToList();
        sb.Append("<h2>操作</h2>");
        if (operations.Count == 0)
        {
            sb.Append("<p class=\"note\">この画面から出る画面遷移はありません。</p>");
        }
        else
        {
            var passing = uiIndex.PassingByScreen.TryGetValue(screen.Id, out var p)
                ? p
                : [];
            sb.Append(RenderAnchoredTable(
                ["アクターの操作・イベント", "画面項目", "システムの振る舞い", "遷移先", "通るシナリオ"],
                operations.Select(t =>
                {
                    string itemCell;
                    if (actionItemsByTransition.TryGetValue(t.Id, out var items))
                    {
                        itemCell = SvgHelper.Esc(string.Join("、", items.Select(i => i.Name)));
                    }
                    else if (!string.IsNullOrWhiteSpace(t.NoOperationItem))
                    {
                        itemCell = $"<span class=\"note-inline\">画面項目なし（{Editable(t.NoOperationItem, ui.SourceFile, ["transitions", $"id={t.Id}", "no_operation_item"], isDevMode)}）</span>";
                    }
                    else if (spec is not null)
                    {
                        itemCell = "<span class=\"badge-warn\">未設定</span>";
                    }
                    else
                    {
                        itemCell = "—";
                    }

                    return ((string?)$"op-{t.Id}", new[]
                    {
                        Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode),
                        itemCell,
                        string.IsNullOrWhiteSpace(t.Effect) && !isDevMode ? "—" : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode),
                        t.To == "*" || string.Equals(t.To, screen.Id, StringComparison.Ordinal)
                            ? "現在画面を維持"
                            : screensById.TryGetValue(t.To, out var dest) ? ScreenLink(sys, ui, dest) : SvgHelper.Esc(t.To),
                        passing.TryGetValue(t.Id, out var links) ? string.Join("<br>", links) : "—",
                    });
                }),
                firstColName: true));
        }

        var incoming = ui.Transitions
            .Where(t => string.Equals(t.To, screen.Id, StringComparison.Ordinal) && !string.Equals(t.From, screen.Id, StringComparison.Ordinal))
            .ToList();
        if (incoming.Count > 0)
        {
            sb.Append("<h2>この画面へ入る画面遷移</h2>");
            sb.Append(RenderTable(
                ["遷移元", "アクターの操作・イベント", "システムの振る舞い"],
                incoming.Select(t => new[]
                {
                    t.From == "*" ? "任意の画面" : screensById.TryGetValue(t.From, out var src) ? ScreenLink(sys, ui, src) : SvgHelper.Esc(t.From),
                    SvgHelper.Esc(t.Event),
                    string.IsNullOrWhiteSpace(t.Effect) ? "—" : SvgHelper.Esc(t.Effect),
                }),
                firstColName: true));
        }

        if (spec is not null && spec.Messages.Count > 0)
        {
            sb.Append("<h2>メッセージ</h2>");
            sb.Append(RenderTable(
                ["メッセージ", "表示条件"],
                spec.Messages.Select(m => new[]
                {
                    Editable(m.Text, spec.SourceFile, ["messages", $"id={m.Id}", "text"], isDevMode),
                    string.IsNullOrWhiteSpace(m.Condition) && !isDevMode ? "—" : Editable(m.Condition ?? "", spec.SourceFile, ["messages", $"id={m.Id}", "condition"], isDevMode),
                })));
        }

        var screenTransitionIds = ui.Transitions
            .Where(t => string.Equals(t.From, screen.Id, StringComparison.Ordinal) || string.Equals(t.To, screen.Id, StringComparison.Ordinal))
            .Select(t => t.Id)
            .ToHashSet(StringComparer.Ordinal);
        var useCases = sys.SystemUseCases
            .Where(u => u.Kind == "user" && string.Equals(u.Ui, ui.Id, StringComparison.Ordinal) && u.Scope.Any(screenTransitionIds.Contains))
            .OrderBy(u => u.Id, StringComparer.Ordinal)
            .ToList();
        if (useCases.Count > 0)
        {
            sb.Append("<h2>この画面を使うユーザーユースケース</h2>");
            sb.Append(RenderTable(
                ["ユーザーユースケース", "概要"],
                useCases.Select(u => new[]
                {
                    $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(u.Id)}\">{SvgHelper.Esc(u.Name)}</a>",
                    SvgHelper.Esc(u.Summary),
                }),
                firstColName: true));
        }
        sb.Append("</section>");
        return sb.ToString();
    }

    private static string SystemTestCaseLink(SystemDefinition system, SystemUseCase useCase, SystemScenario scenario) =>
        $"<a href=\"#/tests/systems/{SvgHelper.Esc(system.Id)}/{SvgHelper.Esc(useCase.Id)}?case={SvgHelper.Esc(scenario.Id)}\">{SvgHelper.Esc(scenario.Name)}</a>";

    private static void RenderScreenItemDetails(StringBuilder sb, SystemDefinition system, UserInterface ui,
        Screen screen, ScreenSpec spec, IEnumerable<ScreenItem> items, UiPageIndex index, UiFlowGraph graph)
    {
        if (spec.Items.Count == 0) return;

        var messages = spec.Messages.ToFirstById(message => message.Id);
        var route = ScreenRoute(system, ui, screen.Id);

        sb.Append("<div class=\"screen-item-details\"><h2>項目の詳細</h2>");
        sb.Append("<p class=\"note\" data-screen-item-placeholder>画像または表から項目を選択してください。</p>");
        foreach (var item in items)
        {
            sb.Append($"<section hidden data-screen-item-detail=\"item-{SvgHelper.Esc(item.Id)}\"><h3>{SvgHelper.Esc(item.Name)}</h3>");
            if (!string.IsNullOrWhiteSpace(item.Description))
                sb.Append($"<p>{SvgHelper.Esc(item.Description)}</p>");

            if (item.Kind == "action")
            {
                sb.Append("<h4>操作・画面遷移</h4>");
                if (item.Transitions.Count == 0)
                    sb.Append($"<p>{SvgHelper.Esc(item.NoTransition ?? "")}</p>");
                else
                {
                    sb.Append("<ul>");
                    foreach (var id in item.Transitions)
                    {
                        if (!graph.TransitionsById.TryGetValue(id, out var transition)) continue;
                        var destination = transition.To == "*" || transition.To == screen.Id ? "現在画面を維持"
                            : index.ScreensById.TryGetValue(transition.To, out var next) ? ScreenLink(system, ui, next) : "";
                        sb.Append($"<li><a href=\"#{SvgHelper.Esc(route)}?anchor=op-{SvgHelper.Esc(id)}\">{SvgHelper.Esc(transition.Event)}</a> → {destination}");
                        if (!string.IsNullOrWhiteSpace(transition.Effect))
                            sb.Append($"<br>{SvgHelper.Esc(transition.Effect)}");
                        sb.Append("</li>");
                    }
                    sb.Append("</ul>");
                }
            }

            if (item.Validations.Count > 0)
            {
                sb.Append("<h4>入力チェック・メッセージ</h4><ul>");
                foreach (var validation in item.Validations)
                {
                    sb.Append($"<li>{SvgHelper.Esc(validation.Rule)}");
                    if (validation.Message is { } id && messages.TryGetValue(id, out var message))
                        sb.Append($"<br>メッセージ「{SvgHelper.Esc(message.Text)}」");
                    sb.Append("</li>");
                }
                sb.Append("</ul>");
            }

            if (index.TestCasesByItem.TryGetValue((screen.Id, item.Id), out var tests))
                sb.Append($"<h4>関連テストケース</h4><ul>{string.Concat(tests.Select(test => $"<li>{test}</li>"))}</ul>");
            sb.Append("</section>");
        }
        sb.Append("</div>");
    }

    private static string ScenarioLink(InputValidationEntry e, SystemUseCase suc, SystemScenario sc) =>
        $"<a href=\"#/systems/{SvgHelper.Esc(e.System.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}\">{SvgHelper.Esc(sc.Name)}</a>";

    // ユーザーインターフェースの入力チェックを、確認シナリオまたは対象外理由とともに一覧する（ADR-47、ADR-49）
    private static string RenderInputValidationCoverage(List<InputValidationEntry> entries, UserInterface ui)
    {
        if (entries.Count == 0) return "";
        var uiReport = new InputValidationCoverageReport(entries);
        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\"><summary>入力チェックの確認状況（確認済み {uiReport.Covered}/{uiReport.EffectiveTotal}・対象外 {uiReport.Excluded}）</summary>");
        sb.Append(RenderTable(
            ["画面", "画面項目", "入力チェック", "状態", "確認シナリオ・対象外理由"],
            entries
                .OrderBy(e => e.Status switch
                {
                    PairCoverageStatus.Uncovered => 0,
                    PairCoverageStatus.Excluded => 1,
                    _ => 2,
                })
                .Select(e => new[]
                {
                    ScreenLink(e.System, ui, e.Screen),
                    SvgHelper.Esc(e.Item.Name),
                    SvgHelper.Esc(e.Validation.Rule),
                    e.Status switch
                    {
                        PairCoverageStatus.Covered => "<span class=\"cov-badge cov-ok\">確認済み</span>",
                        PairCoverageStatus.Excluded => "<span class=\"cov-badge cov-muted\">対象外</span>",
                        _ => "<span class=\"cov-badge cov-warn\">未確認</span>",
                    },
                    e.Status switch
                    {
                        PairCoverageStatus.Covered => string.Join("<br>", e.ConfirmedBy.Select(x => ScenarioLink(e, x.UseCase, x.Scenario))),
                        PairCoverageStatus.Excluded => SvgHelper.Esc(e.Validation.Excluded ?? ""),
                        _ => "<span class=\"step-empty\">確認シナリオの追加または理由付きの対象外宣言が必要</span>",
                    },
                }),
            firstColName: true));
        sb.Append("</details>");
        return sb.ToString();
    }

    private static BusinessObject? FindAttributeOwner(string objectId, string attribute,
        IReadOnlyDictionary<string, BusinessObject> objectsById)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (string? id = objectId; id is not null && visited.Add(id) && objectsById.TryGetValue(id, out var obj);
             id = obj.Extends)
            if (obj.Attributes.Any(candidate => string.Equals(candidate.Name, attribute, StringComparison.Ordinal)))
                return obj;

        return null;
    }

    private static void AppendScreenItemRows(
        List<(string? Anchor, string[] Cells)> rows,
        IReadOnlyList<ScreenItem> items,
        string[] parentPath,
        string parentNumber,
        ScreenSpec spec,
        Dictionary<string, ScreenMessage> messagesById,
        Dictionary<(string Item, string Validation), List<string>> confirmations,
        Dictionary<string, BusinessObject> objectsById,
        string screenRoute,
        bool isDevMode)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var number = parentNumber.Length == 0 ? (i + 1).ToString() : $"{parentNumber}-{i + 1}";
            string[] path = [.. parentPath, "items", $"id={item.Id}"];
            string Field(string? value, string key) =>
                string.IsNullOrWhiteSpace(value) && !isDevMode ? "—" : Editable(value ?? "", spec.SourceFile, [.. path, key], isDevMode);

            var objectCell = string.IsNullOrEmpty(item.Object) ? "—" : ObjectLink(item.Object, objectsById);
            if (!string.IsNullOrEmpty(item.Object) && !string.IsNullOrEmpty(item.Attribute))
            {
                var attribute = SvgHelper.Esc(item.Attribute);
                var owner = FindAttributeOwner(item.Object, item.Attribute, objectsById);
                objectCell += owner is null ? $" / {attribute}"
                    : $" / <a href=\"#/business/objects/{SvgHelper.Esc(owner.Id)}?anchor={Uri.EscapeDataString("attribute-" + item.Attribute)}\">{attribute}</a>";
            }
            var validationCell = item.Validations.Count == 0
                ? "—"
                : "<ul class=\"plain\">" + string.Concat(item.Validations.Select((v, vi) =>
                {
                    var rule = Editable(v.Rule, spec.SourceFile, [.. path, "validations", vi.ToString(), "rule"], isDevMode);
                    var message = !string.IsNullOrEmpty(v.Message) && messagesById.TryGetValue(v.Message, out var m)
                        ? $"<br><span class=\"note-inline\">メッセージ「{SvgHelper.Esc(m.Text)}」</span>"
                        : "";
                    var confirmed = confirmations.TryGetValue((item.Id, v.Id), out var links)
                        ? $"<br><span class=\"note-inline\">確認シナリオ：{string.Join("、", links)}</span>"
                        : v.Excluded is not null
                            ? $"<br><span class=\"note-inline\">対象外：{Editable(v.Excluded, spec.SourceFile, [.. path, "validations", vi.ToString(), "excluded"], isDevMode)}</span>"
                            : "<br><span class=\"note-inline\">確認シナリオなし</span>";
                    return $"<li>{rule}{message}{confirmed}</li>";
                })) + "</ul>";
            var descCell = Field(item.Description, "description");
            if (item.Kind == "action")
            {
                if (item.Submits is { } submits)
                {
                    var note = submits ? "必須入力を確認する操作" : "必須入力を確認しない操作";
                    descCell = descCell == "—" ? note : $"{descCell}<br>{note}";
                }
                if (!string.IsNullOrWhiteSpace(item.NoTransition))
                {
                    var note = $"<span class=\"note-inline\">画面遷移なし：{Editable(item.NoTransition, spec.SourceFile, [.. path, "no_transition"], isDevMode)}</span>";
                    descCell = descCell == "—" ? note : $"{descCell}<br>{note}";
                }
                else if (item.Transitions.Count == 0)
                {
                    var badge = "<span class=\"badge-warn\">画面遷移未設定</span>";
                    descCell = descCell == "—" ? badge : $"{descCell}<br>{badge}";
                }
            }
            var indent = parentPath.Length == 0 ? "" : $" style=\"padding-left:{parentPath.Length / 2 * 16}px\"";
            var anchor = $"item-{item.Id}";
            var itemName = Editable(item.Name, spec.SourceFile, [.. path, "name"], isDevMode);
            var selection = $"<a href=\"#{SvgHelper.Esc(screenRoute)}?anchor={SvgHelper.Esc(anchor)}\" class=\"screen-item-row-link\" data-screen-item=\"{SvgHelper.Esc(anchor)}\">{(isDevMode ? "詳細" : itemName)}</a>";
            rows.Add((anchor,
            [
                $"<span class=\"nowrap\">{number}</span>",
                $"<span class=\"item-name\"{indent}>{(isDevMode ? $"{itemName} {selection}" : selection)}</span>",
                $"<span class=\"nowrap\">{FormatItemKind(item.Kind)}</span>",
                "<span class=\"item-short\">" + Field(item.Control, "control") + "</span>",
                objectCell,
                "<span class=\"item-short\">" + Field(item.Type, "type") + "</span>",
                Field(item.Length, "length"),
                item.Required is null ? "—" : item.Required.Value ? "必須" : "任意",
                Field(item.Initial, "initial"),
                validationCell,
                descCell,
            ]));
            if (item.Items.Count > 0)
            {
                AppendScreenItemRows(rows, item.Items, path, number, spec, messagesById, confirmations, objectsById, screenRoute, isDevMode);
            }
        }
    }

    private static string FormatItemKind(string kind) => kind switch
    {
        "input" => "入力",
        "display" => "表示",
        "action" => "操作",
        _ => kind,
    };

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
                sb.Append($"：{Editable(oc.Postconditions[0], task.SourceFile, ["outcomes", $"id={oc.Id}", "postconditions", "0"], isDevMode)}");
            }
            else if (oc.Postconditions.Count > 1)
            {
                sb.Append("<ul class=\"post-sub\">");
                for (var i = 0; i < oc.Postconditions.Count; i++)
                {
                    sb.Append($"<li>{Editable(oc.Postconditions[i], task.SourceFile, ["outcomes", $"id={oc.Id}", "postconditions", i.ToString()], isDevMode)}</li>");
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

    private string RenderSystemScenarioPage(
        HtmlRenderContext ctx,
        SystemDefinition sys,
        SystemUseCase suc,
        int index,
        HashSet<string> coveredSet,
        UserInterface? targetUi,
        HashSet<string>? scopeSet,
        ActivitySvgRenderer.PreparedLayout? preparedActivity,
        StateMachineSvgRenderer.PreparedLayout? preparedStm)
    {
        var sc = suc.Scenarios[index];
        var isDevMode = ctx.IsDevMode;
        var task = ctx.Analysis.TasksById[suc.Refines];
        var outcomeObj = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, sc.Outcome, StringComparison.Ordinal));
        var ocName = outcomeObj?.Name ?? sc.Outcome;

        var baseHref = $"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}";
        var parentHref = baseHref;
        var prevHref = index > 0 ? $"{baseHref}/scenarios/{SvgHelper.Esc(suc.Scenarios[index - 1].Id)}" : null;
        var nextHref = index + 1 < suc.Scenarios.Count ? $"{baseHref}/scenarios/{SvgHelper.Esc(suc.Scenarios[index + 1].Id)}" : null;

        var pathSet = ctx.Analysis.AnalyzeSystemScenario(sys, suc, sc, targetUi, scopeSet).ExecutedTransitions.ToHashSet(StringComparer.Ordinal);
        string RenderScenarioCard()
        {
            if (preparedActivity is not null)
                return RenderDiagramCard($"act {suc.Name}", _activity.RenderPrepared(preparedActivity,
                    pathSet, useSharedMarkers: true), "");
            var svg = _stateMachine.RenderPrepared(preparedStm!, scopeSet, coveredSet, pathSet, useSharedMarkers: true,
                screenRoutePrefix: $"#/systems/{sys.Id}/ui/{targetUi!.Id}/screens/");
            return RenderDiagramCard($"stm {targetUi.Name}", svg, "");
        }

        var sb = new StringBuilder();
        sb.Append(RenderScenarioTopNav(parentHref, isDevMode ? null : suc.Name, index + 1, suc.Scenarios.Count, prevHref, nextHref));

        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"sc-page-head\">");
        sb.Append($"<div><div class=\"eyebrow\">{SvgHelper.Esc(sys.Name)} / システムシナリオ</div><h1>{Editable(sc.Name, suc.SourceFile, ["scenarios", $"id={sc.Id}", "name"], isDevMode)}</h1></div>");
        sb.Append($"<span class=\"end-badge\">作業結果：{SvgHelper.Esc(ocName)}</span>");
        sb.Append("</div>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        sb.Append("<dl class=\"facts\">");
        sb.Append($"<dt>目的</dt><dd>{Editable(sc.Purpose, suc.SourceFile, ["scenarios", $"id={sc.Id}", "purpose"], isDevMode)}</dd>");
        sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(sc.Preconditions, suc.SourceFile, ["scenarios", $"id={sc.Id}", "preconditions"], isDevMode)}</dd>");
        if (sc.Rules.Count > 0 && task.DecisionTable is not null)
        {
            sb.Append($"<dt>確認する判断規則</dt><dd>{RenderSystemScenarioRuleSummary(ctx, task, sc)}</dd>");
        }
        sb.Append($"<dt>テスト仕様</dt><dd>{SystemTestCaseLink(sys, suc, sc)}</dd>");
        sb.Append("</dl>");

        sb.Append(RenderScenarioDiagram(ctx, parentHref, pathSet, RenderScenarioCard));

        if (suc.Kind == "user" && targetUi is not null)
        {
            sb.Append("<h2>手順（画面と操作）</h2>");
            sb.Append(RenderScenarioScreenStepsTable(ctx, sys, targetUi, sc, suc.SourceFile, isDevMode));
        }
        else if (suc.Kind == "service")
        {
            sb.Append("<h2>手順（処理の流れ）</h2>");
            sb.Append(RenderServiceScenarioStepsTable(ctx.Analysis.GetServiceGraph(suc), task, sc));
        }

        sb.Append("<h2>期待結果と終わり方</h2>");
        sb.Append("<dl class=\"facts\">");
        sb.Append($"<dt>期待結果</dt><dd>{Editable(sc.Expected, suc.SourceFile, ["scenarios", $"id={sc.Id}", "expected"], isDevMode)}</dd>");
        sb.Append($"<dt>終わり方</dt><dd>{RenderSystemEndingWithPostconditions(outcomeObj, ocName)}</dd>");
        sb.Append("</dl>");
        sb.Append("</section>");
        return sb.ToString();
    }

    // シナリオが通る画面遷移ごとに、画面・入力値・操作項目・イベント・システムの振る舞い・遷移先を並べる（ADR-46、ADR-62）
    private static string RenderScenarioScreenStepsTable(
        HtmlRenderContext ctx,
        SystemDefinition sys,
        UserInterface ui,
        SystemScenario sc,
        string sourceFile,
        bool isDevMode)
    {
        var uiGraph = ctx.Analysis.GetUiGraph(ui);
        var steps = ctx.Analysis.GetScreenSteps(sc, ui);
        if (steps is null) return "";
        var screensById = uiGraph.ScreensById;

        string ScreenCell(string? id) =>
            id is null ? "任意の画面" : screensById.TryGetValue(id, out var screen) ? ScreenLink(sys, ui, screen) : SvgHelper.Esc(id);

        string InputCell(ScenarioScreenStep step)
        {
            if (step.Inputs.Count == 0 && step.MissingRequiredInputs.Count == 0) return "—";
            var cellSb = new StringBuilder("<ul class=\"plain\">");
            foreach (var x in step.Inputs)
            {
                var valueHtml = string.IsNullOrEmpty(x.Value.Value) && !isDevMode
                    ? "（未入力）"
                    : Editable(x.Value.Value, sourceFile, ["scenarios", $"id={sc.Id}", "inputs", x.InputIndex.ToString(), "values", x.ValueIndex.ToString(), "value"], isDevMode);
                cellSb.Append($"<li>{SvgHelper.Esc(x.Item.Name)}：{valueHtml}");
                if (x.Violates is { } v)
                {
                    var message = x.ViolatedMessage is { } m
                        ? $"（メッセージ「{SvgHelper.Esc(m.Text)}」）"
                        : "";
                    cellSb.Append($"<br><span class=\"note-inline\">入力チェック違反：{SvgHelper.Esc(v.Rule)}{message}</span>");
                }
                cellSb.Append("</li>");
            }
            foreach (var missing in step.MissingRequiredInputs)
                cellSb.Append($"<li class=\"badge-warn\">{SvgHelper.Esc(missing.Name)}：必須の入力例がありません</li>");
            cellSb.Append("</ul>");
            return cellSb.ToString();
        }

        string BehaviorCell(ScenarioScreenStep step)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(step.Transition.Effect))
            {
                parts.Add(SvgHelper.Esc(step.Transition.Effect!));
            }
            foreach (var x in step.Inputs)
            {
                if (x.ViolatedMessage is { } m)
                {
                    parts.Add($"メッセージ「{SvgHelper.Esc(m.Text)}」を表示する");
                }
            }
            return parts.Count == 0 ? "—" : string.Join("<br>", parts);
        }

        var rows = steps.Select(step => new[]
        {
            $"<span class=\"nowrap\">{step.Step + 1}</span>",
            ScreenCell(step.ScreenId),
            InputCell(step),
            step.OperationItems.Count == 0 ? "—" : SvgHelper.Esc(string.Join("、", step.OperationItems.Select(i => i.Name))),
            SvgHelper.Esc(step.Transition.Event),
            BehaviorCell(step),
            step.StaysOnScreen ? "現在画面を維持" : ScreenCell(step.Transition.To),
        });
        return RenderStepTable(["#", "画面", "入力値", "操作の画面項目", "アクターの操作・イベント", "システムの振る舞い", "遷移先"], rows);
    }

    private static string RenderServiceScenarioStepsTable(
        ServiceFlowGraph graph,
        BusinessTask task,
        SystemScenario sc)
    {
        var steps = TestCaseDeriver.DeriveServiceSteps(graph, task.Outcomes.ToFirstById(o => o.Id), sc);
        return RenderStepTable(["#", "処理・分岐", "条件", "次の処理・内容"], steps.Select((step, i) =>
        {
            var condition = string.IsNullOrWhiteSpace(step.Guard) ? "—" : SvgHelper.Esc(step.Guard);
            var destination = SvgHelper.Esc(step.Destination);
            if (!string.IsNullOrWhiteSpace(step.Description))
                destination = $"<b>{destination}</b><br><span class=\"note-inline\">{SvgHelper.Esc(step.Description)}</span>";
            return new[] { $"<span class=\"nowrap\">{i + 1}</span>", SvgHelper.Esc(step.FromName), condition, destination };
        }));
    }

    private static string RenderSystemScenarioRuleSummary(HtmlRenderContext ctx, BusinessTask task, SystemScenario sc)
    {
        if (task.DecisionTable is not { } table) return "—";
        var outcomeNames = task.Outcomes.ToFirstById(o => o.Id);
        var rulesById = table.Rules.ToFirstById(r => r.Id);
        var items = new List<string>(sc.Rules.Count);
        foreach (var rid in sc.Rules)
        {
            if (!rulesById.TryGetValue(rid, out var rule)) continue;
            var ocName = outcomeNames.TryGetValue(rule.Outcome, out var oc) ? oc.Name : rule.Outcome;
            items.Add($"<li>{RuleLink(ctx, task, rule.Id, table.Describe(rule, ocName))}</li>");
        }
        return items.Count == 0 ? "—" : $"<ul class=\"plain\">{string.Concat(items)}</ul>";
    }

    private static string RenderSystemEndingWithPostconditions(TaskOutcome? outcome, string ocName)
    {
        var head = $"作業結果「<b>{SvgHelper.Esc(ocName)}</b>」";
        if (outcome is null || outcome.Postconditions.Count == 0) return head;
        if (outcome.Postconditions.Count == 1)
        {
            return $"{head}<br><span class=\"note-inline\">事後条件：{SvgHelper.Esc(outcome.Postconditions[0])}</span>";
        }
        var items = string.Concat(outcome.Postconditions.Select(p => $"<li>{SvgHelper.Esc(p)}</li>"));
        return $"{head}<div class=\"note-inline\">事後条件：</div><ul class=\"post-sub\">{items}</ul>";
    }
}
