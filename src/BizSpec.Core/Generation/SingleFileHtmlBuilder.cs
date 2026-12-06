using System.Text;
using System.Text.Json;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

/// <summary>
/// 全仕様書と BPMN/UML 図を 1 つの自己完結 HTML にまとめるビルダー。
/// 配布モード（export）と開発モード（serve）の双方で同じ描画エンジンを共有する。
/// </summary>
public sealed class SingleFileHtmlBuilder
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly BpmnSvgRenderer _bpmn = new();
    private readonly ActivitySvgRenderer _activity = new();
    private readonly StateMachineSvgRenderer _stateMachine = new();
    private readonly UseCaseDiagramSvgRenderer _useCaseDiagram = new();
    private readonly ClassDiagramSvgRenderer _classDiagram = new();

    public void ExportToFile(BizSpecModel model, string outputFilePath)
    {
        var fullPath = Path.GetFullPath(outputFilePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var html = BuildDocument(model, isDevMode: false);
        File.WriteAllText(fullPath, html.Replace("\r\n", "\n"), Utf8NoBom);
    }

    public string BuildDocument(BizSpecModel model, bool isDevMode)
    {
        var appHtml = BuildAppMarkup(model, isDevMode);
        return WrapShell(model.Manifest.Name, appHtml, isDevMode);
    }

    public string BuildAppMarkup(BizSpecModel model, bool isDevMode)
    {
        var sucByTaskId = model.SystemUseCases.ToDictionary(s => s.Refines, StringComparer.Ordinal);
        var tasksById = model.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var actorsById = model.Actors.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var objectsById = model.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        var orderedSystems = model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();

        var sb = new StringBuilder();
        if (isDevMode)
            sb.Append($"<span hidden data-file-versions=\"{SvgHelper.Esc(JsonSerializer.Serialize(model.FileVersions))}\"></span>");
        sb.Append(RenderSidebar(model, orderedSystems, isDevMode));
        sb.Append("<div class=\"content-area\">");

        // 1. Business overview (top page)
        sb.Append("<article class=\"view\" data-route=\"/\">");
        sb.Append(RenderBusinessOverview(model, actorsById, sucByTaskId, isDevMode));
        sb.Append("</article>");

        // 1. Business -> Business objects (UML class diagram & table) + one page per object
        var screenItemRefs = ScreenItemRefsByObject(model, objectsById);
        sb.Append("<article class=\"view\" data-route=\"/business/objects\">");
        sb.Append(RenderBusinessObjects(model, objectsById, isDevMode));
        sb.Append("</article>");
        foreach (var obj in model.Objects)
        {
            sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(ObjectRoute(obj.Id))}\" data-parent-route=\"/business/objects\">");
            sb.Append(RenderBusinessObjectPage(model, obj, objectsById, screenItemRefs, isDevMode));
            sb.Append("</article>");
        }

        // 1. Business -> Business use cases + dedicated scenario pages
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            var bucRoute = $"/business/use-cases/{buc.Id}";
            sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(bucRoute)}\">");
            sb.Append(RenderBusinessUseCase(model, buc, actorsById, tasksById, objectsById, sucByTaskId, isDevMode));
            sb.Append("</article>");

            var nodesById = buc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            for (var i = 0; i < buc.Scenarios.Count; i++)
            {
                var sc = buc.Scenarios[i];
                var scRoute = $"{bucRoute}/scenarios/{sc.Id}";
                sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(scRoute)}\" data-parent-route=\"{SvgHelper.Esc(bucRoute)}\">");
                sb.Append(RenderBusinessScenarioPage(model, buc, i, nodesById, isDevMode));
                sb.Append("</article>");
            }
        }

        // 2. Systems overview + each system (2.1, 2.2, ...)
        if (orderedSystems.Count > 0)
        {
            var inputCoverage = CoverageEvaluator.EvaluateInputValidationCoverage(model);
            sb.Append("<article class=\"view\" data-route=\"/systems\">");
            sb.Append(RenderSystemsOverview(orderedSystems, tasksById, isDevMode));
            sb.Append("</article>");

            for (var sysIdx = 0; sysIdx < orderedSystems.Count; sysIdx++)
            {
                var sys = orderedSystems[sysIdx];
                var sysRoute = $"/systems/{sys.Id}";

                sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(sysRoute)}\">");
                sb.Append(RenderSystemOverview(model, sys, tasksById, isDevMode));
                sb.Append("</article>");

                foreach (var ui in sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
                {
                    sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(sysRoute)}/ui/{SvgHelper.Esc(ui.Id)}\">");
                    sb.Append(RenderUserInterface(sys, ui, inputCoverage, isDevMode));
                    sb.Append("</article>");

                    var uiRoute = $"{sysRoute}/ui/{ui.Id}";
                    foreach (var screen in ui.Screens)
                    {
                        sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(ScreenRoute(sys, ui, screen.Id))}\" data-parent-route=\"{SvgHelper.Esc(uiRoute)}\">");
                        sb.Append(RenderScreenSpecPage(sys, ui, screen, inputCoverage, isDevMode));
                        sb.Append("</article>");
                    }
                }

                foreach (var suc in sys.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal))
                {
                    var sucRoute = $"{sysRoute}/use-cases/{suc.Id}";
                    sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(sucRoute)}\">");
                    sb.Append(RenderSystemUseCase(model, sys, suc, tasksById, actorsById, objectsById, isDevMode));
                    sb.Append("</article>");

                    for (var i = 0; i < suc.Scenarios.Count; i++)
                    {
                        var sc = suc.Scenarios[i];
                        var scRoute = $"{sucRoute}/scenarios/{sc.Id}";
                        sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(scRoute)}\" data-parent-route=\"{SvgHelper.Esc(sucRoute)}\">");
                        sb.Append(RenderSystemScenarioPage(model, sys, suc, i, tasksById, isDevMode));
                        sb.Append("</article>");
                    }
                }
            }
        }

        sb.Append("</div>");
        return sb.ToString();
    }

    private static string RenderSidebar(BizSpecModel model, IReadOnlyList<SystemDefinition> orderedSystems, bool isDevMode)
    {
        var sb = new StringBuilder();
        sb.Append("<aside class=\"sidebar\">");
        sb.Append("<div class=\"brand\">");
        sb.Append("<div class=\"eyebrow\">bizspec</div>");
        sb.Append($"<a class=\"brand-name\" href=\"#/\">{Editable(model.Manifest.Name, model.Manifest.SourceFile, ["name"], isDevMode)}</a>");
        if (!string.IsNullOrWhiteSpace(model.Manifest.Summary) || isDevMode)
        {
            sb.Append($"<p class=\"brand-summary\">{Editable(model.Manifest.Summary, model.Manifest.SourceFile, ["summary"], isDevMode)}</p>");
        }
        sb.Append("</div>");

        if (isDevMode)
        {
            sb.Append("<div class=\"dev-tools\">");
            sb.Append("<div class=\"dev-badge\" data-dev-status>● ライブ反映中</div>");
            sb.Append("<button type=\"button\" class=\"edit-toggle\" data-edit-toggle aria-pressed=\"false\">文言編集モード：OFF</button>");
            sb.Append("<a class=\"export-btn\" href=\"/api/export\" download>仕様書を書き出す</a>");
            sb.Append("</div>");
        }

        sb.Append("<div class=\"nav-search-wrap\">");
        sb.Append("<input type=\"search\" class=\"nav-search\" data-nav-search placeholder=\"仕様を絞り込み...\" aria-label=\"仕様を絞り込み\">");
        sb.Append("</div>");

        const string toggleChevron = "<svg class=\"nav-chev\" viewBox=\"0 0 16 16\" aria-hidden=\"true\"><path d=\"M5.5 3.5L10.5 8L5.5 12.5\"/></svg>";

        sb.Append("<nav class=\"nav\" data-nav-list>");

        // 1. Business (level 1: open by default -> shows level 2 items)
        sb.Append("<div class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"business\">");
        sb.Append("<div class=\"nav-row\">");
        sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"true\" aria-label=\"ビジネス を開閉\">{toggleChevron}</button>");
        sb.Append("<a class=\"nav-link nav-chapter\" data-nav-route=\"/\" href=\"#/\">ビジネス</a>");
        sb.Append("</div>");
        sb.Append("<div class=\"nav-children nav-branch\">");
        if (model.Objects.Count > 0)
        {
            // ビジネスオブジェクトを開くと、一覧と同じ順に各ビジネスオブジェクトのページへのリンクを表示する
            sb.Append("<div class=\"nav-tree\" data-nav-tree=\"objects\">");
            sb.Append("<div class=\"nav-row\">");
            sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"ビジネスオブジェクト を開閉\">{toggleChevron}</button>");
            sb.Append("<a class=\"nav-link nav-item-l1\" data-nav-route=\"/business/objects\" href=\"#/business/objects\">ビジネスオブジェクト</a>");
            sb.Append("</div>");
            sb.Append("<div class=\"nav-branch nav-scenarios\">");
            foreach (var obj in ClassDiagramSvgRenderer.GetOrderedGroups(model).SelectMany(g => ObjectsInGroup(model, g)))
            {
                var objRoute = ObjectRoute(obj.Id);
                sb.Append($"<a class=\"nav-link nav-item-scenario\" data-nav-route=\"{SvgHelper.Esc(objRoute)}\" href=\"#{SvgHelper.Esc(objRoute)}\">{SvgHelper.Esc(obj.Name)}</a>");
            }
            sb.Append("</div></div>");
        }
        else
        {
            sb.Append("<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-item-l1\" data-nav-route=\"/business/objects\" href=\"#/business/objects\">ビジネスオブジェクト</a></div>");
        }
        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            var bucRoute = $"/business/use-cases/{buc.Id}";
            if (buc.Scenarios.Count > 0)
            {
                sb.Append($"<div class=\"nav-tree\" data-nav-tree=\"buc:{SvgHelper.Esc(buc.Id)}\">");
                sb.Append("<div class=\"nav-row\">");
                sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"{SvgHelper.Esc(buc.Name)} のシナリオを開閉\">{toggleChevron}</button>");
                sb.Append($"<a class=\"nav-link nav-item-l1\" data-nav-route=\"{SvgHelper.Esc(bucRoute)}\" href=\"#{SvgHelper.Esc(bucRoute)}\">{SvgHelper.Esc(buc.Name)}</a>");
                sb.Append("</div>");
                sb.Append("<div class=\"nav-branch nav-scenarios\">");
                foreach (var sc in buc.Scenarios)
                {
                    var scRoute = $"{bucRoute}/scenarios/{sc.Id}";
                    sb.Append($"<a class=\"nav-link nav-item-scenario\" data-nav-route=\"{SvgHelper.Esc(scRoute)}\" href=\"#{SvgHelper.Esc(scRoute)}\">{SvgHelper.Esc(sc.Name)}</a>");
                }
                sb.Append("</div></div>");
            }
            else
            {
                sb.Append($"<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-item-l1\" data-nav-route=\"{SvgHelper.Esc(bucRoute)}\" href=\"#{SvgHelper.Esc(bucRoute)}\">{SvgHelper.Esc(buc.Name)}</a></div>");
            }
        }
        sb.Append("</div></div>");

        // 2. Systems (level 1: open by default -> shows level 2 systems; level 2 systems collapsed by default)
        if (orderedSystems.Count > 0)
        {
            sb.Append("<div class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"systems\">");
            sb.Append("<div class=\"nav-row\">");
            sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"true\" aria-label=\"システム を開閉\">{toggleChevron}</button>");
            sb.Append("<a class=\"nav-link nav-chapter\" data-nav-route=\"/systems\" href=\"#/systems\">システム</a>");
            sb.Append("</div>");
            sb.Append("<div class=\"nav-children nav-branch\">");
            for (var i = 0; i < orderedSystems.Count; i++)
            {
                var sys = orderedSystems[i];
                var sysRoute = $"/systems/{sys.Id}";
                var hasSysChildren = sys.UserInterfaces.Count > 0 || sys.SystemUseCases.Count > 0;
                if (hasSysChildren)
                {
                    sb.Append($"<div class=\"nav-subgroup nav-tree\" data-nav-subgroup data-nav-tree=\"sys:{SvgHelper.Esc(sys.Id)}\">");
                    sb.Append("<div class=\"nav-row\">");
                    sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"{SvgHelper.Esc(sys.Name)} を開閉\">{toggleChevron}</button>");
                    sb.Append($"<a class=\"nav-link nav-subchapter\" data-nav-route=\"{SvgHelper.Esc(sysRoute)}\" href=\"#{SvgHelper.Esc(sysRoute)}\">{SvgHelper.Esc(sys.Name)}</a>");
                    sb.Append("</div>");
                    sb.Append("<div class=\"nav-subchildren nav-branch\">");
                    if (sys.UserInterfaces.Count == 1)
                    {
                        AppendUiNav(sb, sys, sys.UserInterfaces[0], "画面遷移", toggleChevron);
                    }
                    else if (sys.UserInterfaces.Count > 1)
                    {
                        sb.Append("<div class=\"nav-subheading\">画面遷移</div>");
                        foreach (var ui in sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
                        {
                            AppendUiNav(sb, sys, ui, ui.Name, toggleChevron);
                        }
                    }
                    foreach (var suc in sys.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal))
                    {
                        var sucRoute = $"{sysRoute}/use-cases/{suc.Id}";
                        if (suc.Scenarios.Count > 0)
                        {
                            sb.Append($"<div class=\"nav-tree\" data-nav-tree=\"suc:{SvgHelper.Esc(sys.Id)}:{SvgHelper.Esc(suc.Id)}\">");
                            sb.Append("<div class=\"nav-row\">");
                            sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"{SvgHelper.Esc(suc.Name)} のシナリオを開閉\">{toggleChevron}</button>");
                            sb.Append($"<a class=\"nav-link nav-item-l2\" data-nav-route=\"{SvgHelper.Esc(sucRoute)}\" href=\"#{SvgHelper.Esc(sucRoute)}\">{SvgHelper.Esc(suc.Name)}</a>");
                            sb.Append("</div>");
                            sb.Append("<div class=\"nav-branch nav-scenarios\">");
                            foreach (var sc in suc.Scenarios)
                            {
                                var scRoute = $"{sucRoute}/scenarios/{sc.Id}";
                                sb.Append($"<a class=\"nav-link nav-item-scenario\" data-nav-route=\"{SvgHelper.Esc(scRoute)}\" href=\"#{SvgHelper.Esc(scRoute)}\">{SvgHelper.Esc(sc.Name)}</a>");
                            }
                            sb.Append("</div></div>");
                        }
                        else
                        {
                            sb.Append($"<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-item-l2\" data-nav-route=\"{SvgHelper.Esc(sucRoute)}\" href=\"#{SvgHelper.Esc(sucRoute)}\">{SvgHelper.Esc(suc.Name)}</a></div>");
                        }
                    }
                    sb.Append("</div></div>");
                }
                else
                {
                    sb.Append($"<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-subchapter\" data-nav-route=\"{SvgHelper.Esc(sysRoute)}\" href=\"#{SvgHelper.Esc(sysRoute)}\">{SvgHelper.Esc(sys.Name)}</a></div>");
                }
            }
            sb.Append("</div></div>");
        }

        sb.Append("</nav></aside>");
        return sb.ToString();
    }

    private string RenderBusinessOverview(
        BizSpecModel model,
        Dictionary<string, Actor> actorsById,
        Dictionary<string, SystemUseCase> sucByTaskId,
        bool isDevMode)
    {
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<h1>ビジネス</h1>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        sb.Append(RenderDiagramCard($"uc {model.Manifest.Name}", _useCaseDiagram.Render(model), ""));

        sb.Append("<h2>ビジネスユースケース一覧</h2>");
        sb.Append(RenderTable(
            ["ビジネスユースケース", "概要", "網羅状況"],
            model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal).Select(b =>
            {
                var cov = CoverageEvaluator.EvaluateBusinessUseCase(model, b);
                return new[]
                {
                    $"<a href=\"#/business/use-cases/{SvgHelper.Esc(b.Id)}\">{SvgHelper.Esc(b.Name)}</a>",
                    Editable(b.Summary, b.SourceFile, ["summary"], isDevMode),
                    FormatCoverageSummaryCell(cov, b.Scenarios.Count),
                };
            }),
            firstColName: true));

        sb.Append("<h2>アクター一覧</h2>");
        sb.Append(RenderTable(
            ["アクター", "役割"],
            model.Actors.Select(a => new[]
            {
                Editable(a.Name, a.SourceFile, ["actors", $"id={a.Id}", "name"], isDevMode),
                Editable(a.Role, a.SourceFile, ["actors", $"id={a.Id}", "role"], isDevMode),
            }),
            firstColName: true));

        sb.Append("<h2>作業一覧</h2>");
        sb.Append(RenderTable(
            ["作業", "種類", "担い手", "概要", "システム詳細化"],
            model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t =>
            {
                var actorName = actorsById.TryGetValue(t.Actor, out var a) ? a.Name : t.Actor;
                var refinement = t.Kind == "manual"
                    ? "—"
                    : sucByTaskId.TryGetValue(t.Id, out var suc)
                        ? $"<a href=\"#/systems/{SvgHelper.Esc(suc.SystemId)}/use-cases/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(suc.Name)}</a>"
                        : "<span class=\"badge-warn\">未定義</span>";
                return new[]
                {
                    Editable(t.Name, t.SourceFile, ["name"], isDevMode),
                    $"<span class=\"nowrap\">{SvgHelper.Esc(FormatTaskKind(t.Kind))}</span>",
                    $"<span class=\"nowrap\">{SvgHelper.Esc(actorName)}</span>",
                    Editable(t.Summary, t.SourceFile, ["summary"], isDevMode),
                    refinement,
                };
            }),
            firstColName: true));

        var cross = CoverageEvaluator.EvaluateBusinessCrossCoverage(model);
        sb.Append(RenderBusinessCrossCoverageDetails(cross));
        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderSystemsOverview(
        IReadOnlyList<SystemDefinition> orderedSystems,
        Dictionary<string, BusinessTask> tasksById,
        bool isDevMode)
    {
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<h1>システム</h1>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\"><h2>システム一覧</h2>");
        sb.Append(RenderTable(
            ["システム", "概要", "担う作業", "構成"],
            orderedSystems.Select(sys =>
            {
                var refinedTaskNames = sys.SystemUseCases
                    .OrderBy(s => s.Id, StringComparer.Ordinal)
                    .Select(s => tasksById.TryGetValue(s.Refines, out var t) ? t.Name : s.Refines)
                    .ToList();
                var tasksText = refinedTaskNames.Count > 0 ? SvgHelper.Esc(string.Join("、", refinedTaskNames)) : "—";
                return new[]
                {
                    $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}\">{SvgHelper.Esc(sys.Name)}</a>",
                    Editable(sys.Summary, sys.SourceFile, ["summary"], isDevMode),
                    tasksText,
                    $"<span class=\"nowrap\">UI {sys.UserInterfaces.Count} / UC {sys.SystemUseCases.Count}</span>",
                };
            }),
            firstColName: true));
        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderSystemOverview(
        BizSpecModel model,
        SystemDefinition sys,
        Dictionary<string, BusinessTask> tasksById,
        bool isDevMode)
    {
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
                    var cov = CoverageEvaluator.EvaluateSystemUseCase(model, sys, s);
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
                ["ユーザーインターフェース", "説明", "画面数"],
                sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal).Select(u => new[]
                {
                    $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/ui/{SvgHelper.Esc(u.Id)}\">{SvgHelper.Esc(u.Name)}</a>",
                    Editable(u.Description, u.SourceFile, ["description"], isDevMode),
                    u.Screens.Count.ToString(),
                }),
                firstColName: true));
            sb.Append("</section>");
        }

        return sb.ToString();
    }

    private string RenderBusinessObjects(
        BizSpecModel model,
        Dictionary<string, BusinessObject> objectsById,
        bool isDevMode)
    {
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/\">ビジネス</a></div>");
        sb.Append("<h1>ビジネスオブジェクト</h1>");
        sb.Append("</header>");

        var groups = ClassDiagramSvgRenderer.GetOrderedGroups(model);
        sb.Append("<section class=\"section\">");

        if (model.Objects.Count == 0)
        {
            sb.Append("<p class=\"note\">ビジネスオブジェクトはまだ定義されていません。</p>");
        }
        else if (groups.Count <= 1)
        {
            sb.Append(RenderDiagramCard(
                $"class {model.Manifest.Name}",
                _classDiagram.Render(model, groupFilter: null, markerSuffix: "all", includeLayoutHandles: isDevMode),
                "",
                layoutViewKey: isDevMode ? ClassDiagramSvgRenderer.AllViewKey : null,
                layoutViewLabel: "全体"));
        }
        else
        {
            sb.Append("<div class=\"diagram-tabs\" data-tab-group>");
            sb.Append("<div class=\"tab-bar\" role=\"tablist\" aria-label=\"クラス図の表示範囲\">");
            sb.Append("<button type=\"button\" class=\"tab-btn is-active\" role=\"tab\" aria-selected=\"true\" data-tab-target=\"all\" data-tab-key=\"all\">全体</button>");
            for (var i = 0; i < groups.Count; i++)
            {
                sb.Append($"<button type=\"button\" class=\"tab-btn\" role=\"tab\" aria-selected=\"false\" data-tab-target=\"g{i}\" data-tab-key=\"{SvgHelper.Esc(ClassDiagramSvgRenderer.GroupViewKey(groups[i]))}\">{SvgHelper.Esc(groups[i])}</button>");
            }
            sb.Append("</div>");

            sb.Append("<div class=\"tab-panel is-active\" data-tab-panel=\"all\">");
            sb.Append(RenderDiagramCard(
                $"class {model.Manifest.Name}",
                _classDiagram.Render(model, groupFilter: null, markerSuffix: "all", includeLayoutHandles: isDevMode),
                "",
                layoutViewKey: isDevMode ? ClassDiagramSvgRenderer.AllViewKey : null,
                layoutViewLabel: "全体"));
            sb.Append("</div>");

            for (var i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                sb.Append($"<div class=\"tab-panel\" data-tab-panel=\"g{i}\" hidden>");
                sb.Append(RenderDiagramCard(
                    $"class {g}",
                    _classDiagram.Render(model, groupFilter: g, markerSuffix: $"g{i}", includeLayoutHandles: isDevMode),
                    "",
                    layoutViewKey: isDevMode ? ClassDiagramSvgRenderer.GroupViewKey(g) : null,
                    layoutViewLabel: g));
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }

        sb.Append("<h2>ビジネスオブジェクト一覧</h2>");
        if (groups.Count <= 1)
        {
            sb.Append(RenderObjectTable(model.Objects, objectsById, isDevMode));
        }
        else
        {
            foreach (var g in groups)
            {
                var groupObjs = ObjectsInGroup(model, g).ToList();
                if (groupObjs.Count == 0) continue;
                sb.Append($"<h3>{SvgHelper.Esc(g)}</h3>");
                sb.Append(RenderObjectTable(groupObjs, objectsById, isDevMode));
            }
        }

        sb.Append("</section>");
        return sb.ToString();
    }

    // グループの中は定義の順に並べる。グループを書いていないビジネスオブジェクトは既定のグループに入れる
    private static IEnumerable<BusinessObject> ObjectsInGroup(BizSpecModel model, string group) =>
        model.Objects.Where(o => string.Equals(string.IsNullOrWhiteSpace(o.Group) ? "ビジネスオブジェクト" : o.Group.Trim(), group, StringComparison.Ordinal));

    private static string ObjectRoute(string objectId) => $"/business/objects/{objectId}";

    private static string ObjectLink(string objectId, Dictionary<string, BusinessObject> objectsById) =>
        $"<a href=\"#{SvgHelper.Esc(ObjectRoute(objectId))}\">{SvgHelper.Esc(objectsById.TryGetValue(objectId, out var o) ? o.Name : objectId)}</a>";

    // ビジネスオブジェクトごとのページ。一覧では 1 行に収まらない属性の説明などを表で表示する
    private string RenderBusinessObjectPage(
        BizSpecModel model,
        BusinessObject obj,
        Dictionary<string, BusinessObject> objectsById,
        Dictionary<string, List<(string? Attribute, string Html)>> screenItemRefs,
        bool isDevMode)
    {
        string[] EditPath(params string[] rest) => ["objects", $"id={obj.Id}", .. rest];
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/\">ビジネス</a> / <a href=\"#/business/objects\">ビジネスオブジェクト</a></div>");
        sb.Append($"<h1>{Editable(obj.Name, obj.SourceFile, EditPath("name"), isDevMode)}</h1>");
        if (!string.IsNullOrWhiteSpace(obj.Description) || isDevMode)
        {
            sb.Append($"<p class=\"lead\">{Editable(obj.Description, obj.SourceFile, EditPath("description"), isDevMode)}</p>");
        }
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        var facts = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(obj.Group)) facts.Append($"<dt>グループ</dt><dd>{SvgHelper.Esc(obj.Group.Trim())}</dd>");
        if (!string.IsNullOrWhiteSpace(obj.Stereotype)) facts.Append($"<dt>ステレオタイプ</dt><dd>«{SvgHelper.Esc(obj.Stereotype)}»</dd>");
        if (!string.IsNullOrWhiteSpace(obj.Extends)) facts.Append($"<dt>継承元</dt><dd>{ObjectLink(obj.Extends, objectsById)}</dd>");
        if (facts.Length > 0) sb.Append($"<dl class=\"facts\">{facts}</dl>");

        sb.Append("<h2>属性</h2>");
        if (obj.Attributes.Count == 0)
        {
            sb.Append("<p class=\"note\">属性はまだ定義されていません。</p>");
        }
        else
        {
            sb.Append(RenderTable(
                ["属性", "型", "説明"],
                obj.Attributes.Select((a, idx) => new[]
                {
                    Editable(a.Name, obj.SourceFile, EditPath("attributes", idx.ToString(), "name"), isDevMode),
                    EditableOrDash(a.Type, obj.SourceFile, EditPath("attributes", idx.ToString(), "type"), isDevMode),
                    EditableOrDash(a.Description, obj.SourceFile, EditPath("attributes", idx.ToString(), "description"), isDevMode),
                }),
                firstColName: true));
        }

        // 継承と関係でつながるビジネスオブジェクトがあれば、それらと自身だけのクラス図で関係を示す
        if (model.Objects.Any(o => o != obj && ClassDiagramSvgRenderer.IsFocusNeighbor(obj, o)))
        {
            sb.Append("<h2>関係</h2>");
            sb.Append(RenderDiagramCard(
                $"class {obj.Name}",
                _classDiagram.Render(model, markerSuffix: $"obj-{obj.Id}", focusObjectId: obj.Id),
                ""));
        }

        if (obj.StateAxes.Count > 0)
        {
            sb.Append("<h2>状態軸</h2>");
            sb.Append(RenderTable(
                ["状態軸", "状態"],
                obj.StateAxes.Select(ax => new[]
                {
                    Editable(ax.Name, obj.SourceFile, EditPath("state_axes", $"id={ax.Id}", "name"), isDevMode),
                    string.Join("、", ax.States.Select(s =>
                        Editable(s.Name, obj.SourceFile, EditPath("state_axes", $"id={ax.Id}", "states", $"id={s.Id}", "name"), isDevMode))),
                }),
                firstColName: true));
        }

        if (screenItemRefs.TryGetValue(obj.Id, out var refs))
        {
            sb.Append("<h2>このビジネスオブジェクトを使う画面項目</h2>");
            sb.Append(RenderTable(
                ["属性", "画面項目"],
                GroupScreenItemRefs(obj, refs).Select(g => new[] { g.Label, string.Join("<br>", g.Items) }),
                firstColName: true));
        }

        sb.Append("</section>");
        return sb.ToString();
    }

    // 値がなければ「—」と表示する。ライブ UI の文言編集モードでは、空の値も書き込めるようにする
    private static string EditableOrDash(string? text, string file, string[] pathSegments, bool isDevMode)
    {
        if (!string.IsNullOrWhiteSpace(text)) return Editable(text, file, pathSegments, isDevMode);
        if (!isDevMode) return "—";
        return $"<span class=\"view-only\">—</span><span class=\"edit-only\">{Editable("", file, pathSegments, true)}</span>";
    }

    // 画面項目が指すビジネスオブジェクトと属性から、画面項目への逆引きを作る。
    // 継承元で定義した属性は、その属性を定義したビジネスオブジェクトに集める。
    private static Dictionary<string, List<(string? Attribute, string Html)>> ScreenItemRefsByObject(
        BizSpecModel model,
        Dictionary<string, BusinessObject> objectsById)
    {
        var result = new Dictionary<string, List<(string? Attribute, string Html)>>(StringComparer.Ordinal);
        foreach (var sys in model.Systems.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            foreach (var ui in sys.UserInterfaces.OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                var screensById = ui.Screens.ToDictionary(x => x.Id, StringComparer.Ordinal);
                foreach (var spec in ui.ScreenSpecs.Where(x => screensById.ContainsKey(x.Id)))
                {
                    foreach (var item in ModelValidator.FlattenItems(spec.Items).Where(x => !string.IsNullOrEmpty(x.Object)))
                    {
                        var owner = item.Object!;
                        if (!string.IsNullOrEmpty(item.Attribute))
                        {
                            var visited = new HashSet<string>(StringComparer.Ordinal);
                            for (var cur = owner; cur is not null && visited.Add(cur) && objectsById.TryGetValue(cur, out var o); cur = o.Extends)
                            {
                                if (o.Attributes.Any(a => string.Equals(a.Name, item.Attribute, StringComparison.Ordinal)))
                                {
                                    owner = cur;
                                    break;
                                }
                            }
                        }
                        if (!result.TryGetValue(owner, out var refs)) result[owner] = refs = [];
                        refs.Add((item.Attribute, $"{ScreenLink(sys, ui, screensById[spec.Id])}「{SvgHelper.Esc(item.Name)}」（{FormatItemKind(item.Kind)}）"));
                    }
                }
            }
        }
        return result;
    }

    // 一覧は名前と説明だけにする。属性や関係などはビジネスオブジェクトごとのページで表示する
    private static string RenderObjectTable(
        IEnumerable<BusinessObject> items,
        Dictionary<string, BusinessObject> objectsById,
        bool isDevMode) =>
        RenderTable(
            ["ビジネスオブジェクト", "説明"],
            items.Select(o =>
            {
                var nameHtml = ObjectLink(o.Id, objectsById);
                if (!string.IsNullOrWhiteSpace(o.Stereotype))
                {
                    nameHtml = $"<span class=\"obj-stereo\">«{SvgHelper.Esc(o.Stereotype)}»</span><br>{nameHtml}";
                }
                return new[]
                {
                    nameHtml,
                    Editable(o.Description, o.SourceFile, ["objects", $"id={o.Id}", "description"], isDevMode),
                };
            }),
            firstColName: true);

    // 属性の定義順に並べ、属性を指定しない画面項目は最後にまとめる
    private static IEnumerable<(string Label, IEnumerable<string> Items)> GroupScreenItemRefs(
        BusinessObject obj,
        List<(string? Attribute, string Html)> refs) =>
        refs
            .GroupBy(r => r.Attribute ?? "")
            .OrderBy(g => g.Key.Length == 0 ? 1 : 0)
            .ThenBy(g => obj.Attributes.FindIndex(a => string.Equals(a.Name, g.Key, StringComparison.Ordinal)))
            .Select(g => (g.Key.Length == 0 ? "（属性の指定なし）" : SvgHelper.Esc(g.Key), g.Select(r => r.Html)));

    private string RenderBusinessUseCase(
        BizSpecModel model,
        BusinessUseCase buc,
        Dictionary<string, Actor> actorsById,
        Dictionary<string, BusinessTask> tasksById,
        Dictionary<string, BusinessObject> objectsById,
        Dictionary<string, SystemUseCase> sucByTaskId,
        bool isDevMode)
    {
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/\">ビジネス</a> / ビジネスユースケース</div>");
        sb.Append($"<h1>{Editable(buc.Name, buc.SourceFile, ["name"], isDevMode)}</h1>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        var ends = buc.Nodes.Where(n => n.Kind == "end").ToList();
        sb.Append("<dl class=\"facts\">");
        sb.Append($"<dt>概要</dt><dd>{Editable(buc.Summary, buc.SourceFile, ["summary"], isDevMode)}</dd>");
        sb.Append($"<dt>きっかけ</dt><dd>{Editable(buc.Trigger, buc.SourceFile, ["trigger"], isDevMode)}</dd>");
        sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(buc.Preconditions, buc.SourceFile, ["preconditions"], isDevMode)}</dd>");
        sb.Append("<dt>事後条件</dt><dd><ul class=\"post-groups\">");
        foreach (var end in ends)
        {
            sb.Append($"<li><b>{Editable(end.Name ?? "", buc.SourceFile, ["nodes", $"id={end.Id}", "name"], isDevMode)}</b>");
            if (end.Postconditions.Count == 1)
            {
                sb.Append($"：{Editable(end.Postconditions[0], buc.SourceFile, ["nodes", $"id={end.Id}", "postconditions", "0"], isDevMode)}");
            }
            else if (end.Postconditions.Count > 1)
            {
                sb.Append("<ul class=\"post-sub\">");
                for (var i = 0; i < end.Postconditions.Count; i++)
                {
                    sb.Append($"<li>{Editable(end.Postconditions[i], buc.SourceFile, ["nodes", $"id={end.Id}", "postconditions", i.ToString()], isDevMode)}</li>");
                }
                sb.Append("</ul>");
            }
            var endStateHtml = FormatStateChanges(end.StateChanges, objectsById);
            if (!string.IsNullOrEmpty(endStateHtml))
            {
                sb.Append($"<div class=\"state-meta\"><span class=\"state-meta-label\">状態変更</span>{endStateHtml}</div>");
            }
            sb.Append("</li>");
        }
        sb.Append("</ul></dd></dl>");

        var coverage = CoverageEvaluator.EvaluateBusinessUseCase(model, buc);
        var statusBar = RenderCoverageBadges(coverage);
        sb.Append(RenderDiagramCard($"bpmn {buc.Name}", _bpmn.Render(model, buc), statusBar));

        // Clean scenario index table -> navigates to dedicated scenario page
        var transitionsById = buc.Transitions.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var nodesById = buc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        sb.Append("<h2>シナリオ一覧</h2>");
        sb.Append(RenderTable(
            ["シナリオ", "目的", "終わり方"],
            buc.Scenarios.Select(sc =>
            {
                var ends = ScenarioFlowAnalyzer.AnalyzeBusiness(buc, sc).EndNodes;
                var endName = ends.Count > 0
                    ? string.Join("、", ends.Distinct(StringComparer.Ordinal).Select(id => nodesById[id].Name ?? "—"))
                    : "—";
                var href = $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}";
                return new[]
                {
                    $"<a class=\"sc-link\" href=\"{href}\">{SvgHelper.Esc(sc.Name)} →</a>",
                    Editable(sc.Purpose, buc.SourceFile, ["scenarios", $"id={sc.Id}", "purpose"], isDevMode),
                    $"<span class=\"nowrap\">{SvgHelper.Esc(endName)}</span>",
                };
            }),
            firstColName: true));

        sb.Append(RenderCoverageDetails(coverage, buc.SourceFile, isDevMode, viaLabel: "経由する作業・節点"));

        // Tasks table
        var bucTasks = buc.Nodes
            .Where(n => n.Kind == "task" && n.Task is not null && tasksById.ContainsKey(n.Task))
            .Select(n => tasksById[n.Task!])
            .ToList();
        sb.Append("<h2>作業</h2>");
        sb.Append(RenderTable(
            ["作業", "種類", "担い手", "概要", "事前条件", "作業結果と事後条件"],
            bucTasks.Select(t =>
            {
                var nameHtml = sucByTaskId.TryGetValue(t.Id, out var suc)
                    ? $"<a href=\"#/systems/{SvgHelper.Esc(suc.SystemId)}/use-cases/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(t.Name)} ↗</a>"
                    : Editable(t.Name, t.SourceFile, ["name"], isDevMode);
                var actorName = actorsById.TryGetValue(t.Actor, out var a) ? a.Name : t.Actor;
                var preStatesHtml = FormatPreconditionStates(t.Objects, objectsById);
                string preCellHtml;
                if (t.Preconditions.Count == 0 && string.IsNullOrEmpty(preStatesHtml))
                {
                    preCellHtml = "—";
                }
                else
                {
                    var preParts = new List<string>();
                    if (t.Preconditions.Count > 0)
                    {
                        preParts.Add(RenderEditableList(t.Preconditions, t.SourceFile, ["preconditions"], isDevMode));
                    }
                    if (!string.IsNullOrEmpty(preStatesHtml))
                    {
                        preParts.Add($"<div class=\"state-meta\"><span class=\"state-meta-label\">前提状態</span>{preStatesHtml}</div>");
                    }
                    preCellHtml = string.Join("", preParts);
                }

                var outcomesHtml = string.Join("", t.Outcomes.Select(o =>
                {
                    var stateHtml = FormatStateChanges(o.StateChanges, objectsById);
                    var condHtml = o.Postconditions.Count switch
                    {
                        0 => string.IsNullOrEmpty(stateHtml) ? "—" : "",
                        1 => Editable(o.Postconditions[0], t.SourceFile, ["outcomes", $"id={o.Id}", "postconditions", "0"], isDevMode),
                        _ => "<ul class=\"post-sub\">" + string.Join("", o.Postconditions.Select((p, i) => $"<li>{Editable(p, t.SourceFile, ["outcomes", $"id={o.Id}", "postconditions", i.ToString()], isDevMode)}</li>")) + "</ul>",
                    };
                    var headHtml = string.IsNullOrEmpty(condHtml)
                        ? $"<b>{Editable(o.Name, t.SourceFile, ["outcomes", $"id={o.Id}", "name"], isDevMode)}</b>"
                        : $"<b>{Editable(o.Name, t.SourceFile, ["outcomes", $"id={o.Id}", "name"], isDevMode)}</b>：{condHtml}";
                    var stateBlock = string.IsNullOrEmpty(stateHtml)
                        ? ""
                        : $"<div class=\"state-meta\"><span class=\"state-meta-label\">状態変更</span>{stateHtml}</div>";
                    return $"<div class=\"outcome-item\">{headHtml}{stateBlock}</div>";
                }));
                return new[]
                {
                    nameHtml,
                    $"<span class=\"nowrap\">{SvgHelper.Esc(FormatTaskKind(t.Kind))}</span>",
                    $"<span class=\"nowrap\">{SvgHelper.Esc(actorName)}</span>",
                    Editable(t.Summary, t.SourceFile, ["summary"], isDevMode),
                    preCellHtml,
                    outcomesHtml,
                };
            }),
            firstColName: true));

        // Actors & Objects (collapsible secondary reference)
        var usedActorIds = bucTasks.Select(t => t.Actor).ToHashSet(StringComparer.Ordinal);
        var usedObjIds = bucTasks.SelectMany(t => t.Objects.Select(o => o.Object))
            .Concat(ends.SelectMany(e => e.StateChanges.Select(s => s.Object)))
            .ToHashSet(StringComparer.Ordinal);

        sb.Append("<details class=\"ref-fold\"><summary>アクター・扱う情報の詳細を表示</summary>");
        sb.Append("<h3>アクター</h3>");
        sb.Append(RenderTable(
            ["アクター", "役割"],
            model.Actors.Where(a => usedActorIds.Contains(a.Id)).Select(a => new[]
            {
                Editable(a.Name, a.SourceFile, ["actors", $"id={a.Id}", "name"], isDevMode),
                Editable(a.Role, a.SourceFile, ["actors", $"id={a.Id}", "role"], isDevMode),
            }),
            firstColName: true));
        if (usedObjIds.Count > 0)
        {
            sb.Append("<h3>扱う情報</h3>");
            sb.Append(RenderTable(
                ["ビジネスオブジェクト", "説明", "状態"],
                model.Objects.Where(o => usedObjIds.Contains(o.Id)).Select(o => new[]
                {
                    Editable(o.Name, o.SourceFile, ["objects", $"id={o.Id}", "name"], isDevMode),
                    Editable(o.Description, o.SourceFile, ["objects", $"id={o.Id}", "description"], isDevMode),
                    FormatObjectStates(o, isDevMode),
                }),
                firstColName: true));
        }
        sb.Append("</details>");

        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderBusinessScenarioPage(
        BizSpecModel model,
        BusinessUseCase buc,
        int index,
        Dictionary<string, BusinessNode> nodesById,
        bool isDevMode)
    {
        var sc = buc.Scenarios[index];
        var parentHref = $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}";
        var prevHref = index > 0 ? $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}/scenarios/{SvgHelper.Esc(buc.Scenarios[index - 1].Id)}" : null;
        var nextHref = index + 1 < buc.Scenarios.Count ? $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}/scenarios/{SvgHelper.Esc(buc.Scenarios[index + 1].Id)}" : null;
        var analysis = ScenarioFlowAnalyzer.AnalyzeBusiness(buc, sc);
        var endName = analysis.EndNodes.Count > 0
            ? string.Join("、", analysis.EndNodes.Distinct(StringComparer.Ordinal).Select(id => nodesById[id].Name ?? "—"))
            : "—";
        var pathSet = analysis.ExecutedTransitions.ToHashSet(StringComparer.Ordinal);
        var highlightedSvg = _bpmn.Render(model, buc, pathSet, markerSuffix: sc.Id);

        var sb = new StringBuilder();
        sb.Append(RenderScenarioTopNav(parentHref, buc.Name, index + 1, buc.Scenarios.Count, prevHref, nextHref));

        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"sc-page-head\">");
        sb.Append($"<div><div class=\"eyebrow\">ビジネスシナリオ</div><h1>{Editable(sc.Name, buc.SourceFile, ["scenarios", $"id={sc.Id}", "name"], isDevMode)}</h1></div>");
        sb.Append($"<span class=\"end-badge\">終わり方：{SvgHelper.Esc(endName)}</span>");
        sb.Append("</div>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        sb.Append("<dl class=\"facts\">");
        sb.Append($"<dt>目的</dt><dd>{Editable(sc.Purpose, buc.SourceFile, ["scenarios", $"id={sc.Id}", "purpose"], isDevMode)}</dd>");
        sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(sc.Preconditions, buc.SourceFile, ["scenarios", $"id={sc.Id}", "preconditions"], isDevMode)}</dd>");
        sb.Append("</dl>");

        sb.Append(RenderDiagramCard($"bpmn {buc.Name}", highlightedSvg, ""));

        sb.Append("<h2>手順と期待結果</h2>");
        sb.Append("<dl class=\"facts\">");
        sb.Append("<dt>手順</dt><dd><ol class=\"steps\">");
        for (var i = 0; i < sc.Steps.Count; i++)
        {
            sb.Append($"<li>{Editable(sc.Steps[i], buc.SourceFile, ["scenarios", $"id={sc.Id}", "steps", i.ToString()], isDevMode)}</li>");
        }
        sb.Append("</ol></dd>");
        sb.Append($"<dt>期待結果</dt><dd>{Editable(sc.Expected, buc.SourceFile, ["scenarios", $"id={sc.Id}", "expected"], isDevMode)}</dd>");
        sb.Append($"<dt>終わり方</dt><dd>{SvgHelper.Esc(endName)}</dd>");
        sb.Append("</dl>");
        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderUserInterface(SystemDefinition sys, UserInterface ui, InputValidationCoverageReport inputCoverage, bool isDevMode)
    {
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
        sb.Append(RenderDiagramCard($"stm {ui.Name}", _stateMachine.Render(ui), ""));

        var commonOps = ui.Transitions.Where(t => t.From == "*" && t.To == "*").ToList();
        var globalNavs = ui.Transitions.Where(t => t.From == "*" && t.To != "*").ToList();
        var screensById = ui.Screens.ToDictionary(s => s.Id, StringComparer.Ordinal);
        if (commonOps.Count > 0 || globalNavs.Count > 0)
        {
            sb.Append("<h2>内部遷移・ダイレクト遷移（全画面共通）</h2>");
            var rows = new List<string[]>();
            foreach (var t in commonOps)
            {
                var effCell = string.IsNullOrWhiteSpace(t.Effect) && !isDevMode
                    ? "—"
                    : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode);
                rows.Add(["内部遷移", Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode), effCell, "現在画面を維持"]);
            }
            foreach (var t in globalNavs)
            {
                var dest = screensById.TryGetValue(t.To, out var sc) ? sc.Name : t.To;
                var effCell = string.IsNullOrWhiteSpace(t.Effect) && !isDevMode
                    ? "—"
                    : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode);
                rows.Add(["ローカル遷移（サイドメニュー）", Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode), effCell, SvgHelper.Esc(dest)]);
            }
            sb.Append(RenderTable(["種別", "アクターの操作・イベント", "システムの振る舞い", "遷移先"], rows, firstColName: true));
        }

        var screenInternals = ui.Transitions
            .Where(t => t.From != "*" && string.Equals(t.From, t.To, StringComparison.Ordinal))
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var outgoing = ui.Transitions
            .Where(t => t.From != "*" && !string.Equals(t.From, t.To, StringComparison.Ordinal))
            .GroupBy(t => t.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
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

        sb.Append(RenderInputValidationCoverage(inputCoverage, ui));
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
        SystemDefinition sys,
        UserInterface ui,
        Screen screen,
        InputValidationCoverageReport inputCoverage,
        bool isDevMode)
    {
        var spec = ui.ScreenSpecs.FirstOrDefault(s => string.Equals(s.Id, screen.Id, StringComparison.Ordinal));
        var screensById = ui.Screens.ToDictionary(s => s.Id, StringComparer.Ordinal);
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
            if (spec.ImageData is { } image)
            {
                sb.Append("<h2>画面イメージ</h2>");
                sb.Append("<figure class=\"screen-image\"><div class=\"screen-frame\">");
                sb.Append($"<div class=\"screen-frame-bar\" aria-hidden=\"true\"><span class=\"screen-frame-dots\"><i></i><i></i><i></i></span><span class=\"screen-frame-title\">{SvgHelper.Esc(screen.Name)}</span></div>");
                sb.Append($"<img src=\"data:{image.MediaType};base64,{Convert.ToBase64String(image.Content)}\" alt=\"{SvgHelper.Esc(screen.Name)}の画面イメージ\">");
                sb.Append("</div></figure>");
            }

            sb.Append("<h2>画面項目</h2>");
            var rows = new List<string[]>();
            AppendScreenItemRows(rows, spec.Items, [], "", spec, ValidationConfirmations(inputCoverage, ui, screen.Id), isDevMode);
            sb.Append(RenderTable(
                ["No.", "項目名", "区分", "コントロール", "ビジネスオブジェクト・属性", "型", "桁", "必須", "初期値", "入力チェック", "説明"],
                rows));
        }

        var actionItemsByTransition = spec is null
            ? new Dictionary<string, List<ScreenItem>>(StringComparer.Ordinal)
            : ModelValidator.FlattenItems(spec.Items)
                .SelectMany(i => i.Transitions.Select(t => (Transition: t, Item: i)))
                .GroupBy(x => x.Transition, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Item).ToList(), StringComparer.Ordinal);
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
            var passing = PassingScenarios(sys, ui, screen.Id);
            sb.Append(RenderTable(
                ["アクターの操作・イベント", "画面項目", "システムの振る舞い", "遷移先", "通るシナリオ"],
                operations.Select(t => new[]
                {
                    Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode),
                    actionItemsByTransition.TryGetValue(t.Id, out var items) ? SvgHelper.Esc(string.Join("、", items.Select(i => i.Name))) : "—",
                    string.IsNullOrWhiteSpace(t.Effect) && !isDevMode ? "—" : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode),
                    t.To == "*" || string.Equals(t.To, screen.Id, StringComparison.Ordinal)
                        ? "現在画面を維持"
                        : screensById.TryGetValue(t.To, out var dest) ? ScreenLink(sys, ui, dest) : SvgHelper.Esc(t.To),
                    passing.TryGetValue(t.Id, out var links) ? string.Join("<br>", links) : "—",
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
                ["ID", "メッセージ", "表示条件"],
                spec.Messages.Select(m => new[]
                {
                    $"<span class=\"nowrap\">{SvgHelper.Esc(m.Id)}</span>",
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

    // この画面にいる時点で画面遷移を起こすシナリオへのリンクを、画面遷移ごとに集める
    private static Dictionary<string, List<string>> PassingScenarios(SystemDefinition sys, UserInterface ui, string screenId)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var suc in sys.SystemUseCases.Where(u => u.Kind == "user" && string.Equals(u.Ui, ui.Id, StringComparison.Ordinal)).OrderBy(u => u.Id, StringComparer.Ordinal))
        {
            foreach (var sc in suc.Scenarios)
            {
                var screens = ScenarioInputAnalyzer.ScreensAtSteps(sc, ui);
                if (screens is null) continue;
                var link = $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}\">{SvgHelper.Esc(sc.Name)}</a>";
                for (var i = 0; i < sc.Path.Count; i++)
                {
                    if (!string.Equals(screens[i], screenId, StringComparison.Ordinal)) continue;
                    if (!result.TryGetValue(sc.Path[i], out var links)) result[sc.Path[i]] = links = [];
                    if (!links.Contains(link)) links.Add(link);
                }
            }
        }
        return result;
    }

    // 画面の入力チェックごとに、違反する入力値でそれを確かめるシナリオへのリンクを集める（ADR-45、ADR-47）
    private static Dictionary<(string Item, string Validation), List<string>> ValidationConfirmations(InputValidationCoverageReport report, UserInterface ui, string screenId) =>
        report.Entries
            .Where(e => ReferenceEquals(e.Ui, ui) && string.Equals(e.Screen.Id, screenId, StringComparison.Ordinal) && e.Status == PairCoverageStatus.Covered)
            .GroupBy(e => (e.Item.Id, e.Validation.Id))
            .ToDictionary(g => g.Key, g => g.First().ConfirmedBy.Select(x => ScenarioLink(g.First(), x.UseCase, x.Scenario)).ToList());

    private static string ScenarioLink(InputValidationEntry e, SystemUseCase suc, SystemScenario sc) =>
        $"<a href=\"#/systems/{SvgHelper.Esc(e.System.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}\">{SvgHelper.Esc(sc.Name)}</a>";

    // ユーザーインターフェースの入力チェックを、確認シナリオまたは対象外理由とともに一覧する（ADR-47、ADR-49）
    private static string RenderInputValidationCoverage(InputValidationCoverageReport report, UserInterface ui)
    {
        var entries = report.Entries.Where(e => ReferenceEquals(e.Ui, ui)).ToList();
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

    private static void AppendScreenItemRows(
        List<string[]> rows,
        IReadOnlyList<ScreenItem> items,
        string[] parentPath,
        string parentNumber,
        ScreenSpec spec,
        Dictionary<(string Item, string Validation), List<string>> confirmations,
        bool isDevMode)
    {
        var messagesById = spec.Messages.ToDictionary(m => m.Id, StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var number = parentNumber.Length == 0 ? (i + 1).ToString() : $"{parentNumber}-{i + 1}";
            string[] path = [.. parentPath, "items", $"id={item.Id}"];
            string Field(string? value, string key) =>
                string.IsNullOrWhiteSpace(value) && !isDevMode ? "—" : Editable(value ?? "", spec.SourceFile, [.. path, key], isDevMode);

            var objectCell = string.IsNullOrEmpty(item.Object)
                ? "—"
                : SvgHelper.Esc(item.Object) + (string.IsNullOrEmpty(item.Attribute) ? "" : " / " + SvgHelper.Esc(item.Attribute));
            var validationCell = item.Validations.Count == 0
                ? "—"
                : "<ul class=\"plain\">" + string.Concat(item.Validations.Select((v, vi) =>
                {
                    // シナリオの violates に書く ID が分かるよう、チェックの内容に ID を添える
                    var rule = Editable(v.Rule, spec.SourceFile, [.. path, "validations", vi.ToString(), "rule"], isDevMode)
                        + $"（{SvgHelper.Esc(v.Id)}）";
                    var message = !string.IsNullOrEmpty(v.Message) && messagesById.TryGetValue(v.Message, out var m)
                        ? $"<br><span class=\"note-inline\">{SvgHelper.Esc(m.Id)}：{SvgHelper.Esc(m.Text)}</span>"
                        : "";
                    var confirmed = confirmations.TryGetValue((item.Id, v.Id), out var links)
                        ? $"<br><span class=\"note-inline\">確認シナリオ：{string.Join("、", links)}</span>"
                        : v.Excluded is not null
                            ? $"<br><span class=\"note-inline\">対象外：{Editable(v.Excluded, spec.SourceFile, [.. path, "validations", vi.ToString(), "excluded"], isDevMode)}</span>"
                            : "<br><span class=\"note-inline\">確認シナリオなし</span>";
                    return $"<li>{rule}{message}{confirmed}</li>";
                })) + "</ul>";
            var indent = parentPath.Length == 0 ? "" : $" style=\"padding-left:{parentPath.Length / 2 * 16}px\"";
            rows.Add(
            [
                $"<span class=\"nowrap\">{number}</span>",
                $"<span class=\"item-name\"{indent}>{Editable(item.Name, spec.SourceFile, [.. path, "name"], isDevMode)}</span>",
                $"<span class=\"nowrap\">{FormatItemKind(item.Kind)}</span>",
                "<span class=\"item-short\">" + Field(item.Control, "control") + "</span>",
                objectCell,
                "<span class=\"item-short\">" + Field(item.Type, "type") + "</span>",
                Field(item.Length, "length"),
                item.Required is null ? "—" : item.Required.Value ? "必須" : "任意",
                Field(item.Initial, "initial"),
                validationCell,
                Field(item.Description, "description"),
            ]);
            AppendScreenItemRows(rows, item.Items, path, number, spec, confirmations, isDevMode);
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
        BizSpecModel model,
        SystemDefinition sys,
        SystemUseCase suc,
        Dictionary<string, BusinessTask> tasksById,
        Dictionary<string, Actor> actorsById,
        Dictionary<string, BusinessObject> objectsById,
        bool isDevMode)
    {
        var task = tasksById[suc.Refines];
        var outcomesById = task.Outcomes.ToDictionary(o => o.Id, o => o.Name, StringComparer.Ordinal);
        var referencingBucs = model.BusinessUseCases
            .Where(b => b.Nodes.Any(n => n.Kind == "task" && n.Task == task.Id))
            .OrderBy(b => b.Id, StringComparer.Ordinal)
            .ToList();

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
        UserInterface? targetUi = suc.Kind == "user" && suc.Ui is not null
            ? sys.UserInterfaces.First(u => u.Id == suc.Ui)
            : null;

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
        sb.Append("</dl>");

        var coveredSet = suc.Scenarios.SelectMany(s => ScenarioFlowAnalyzer.AnalyzeSystem(suc, s, sys.UserInterfaces.FirstOrDefault(u => u.Id == suc.Ui)).ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
        var coverage = CoverageEvaluator.EvaluateSystemUseCase(model, sys, suc);
        var statusBar = RenderCoverageBadges(coverage);

        if (suc.Kind == "service")
        {
            sb.Append(RenderDiagramCard($"act {suc.Name}", _activity.Render(model, suc), statusBar));
        }
        else if (targetUi is not null)
        {
            var scopeSet = suc.Scope.ToHashSet(StringComparer.Ordinal);
            sb.Append(RenderDiagramCard(
                $"stm {targetUi.Name}",
                _stateMachine.Render(targetUi, scopeSet, suc.Entry, suc.Scenarios.Count > 0 ? coveredSet : null, markerSuffix: suc.Id),
                statusBar));
        }

        // Clean scenario index table -> navigates to dedicated scenario page
        sb.Append("<h2>シナリオ一覧</h2>");
        sb.Append(RenderTable(
            ["シナリオ", "目的", "終わり方（作業結果）"],
            suc.Scenarios.Select(sc =>
            {
                var ocName = outcomesById.TryGetValue(sc.Outcome, out var oc) ? oc : sc.Outcome;
                var href = $"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}";
                return new[]
                {
                    $"<a class=\"sc-link\" href=\"{href}\">{SvgHelper.Esc(sc.Name)} →</a>",
                    Editable(sc.Purpose, suc.SourceFile, ["scenarios", $"id={sc.Id}", "purpose"], isDevMode),
                    $"<span class=\"nowrap\">{SvgHelper.Esc(ocName)}</span>",
                };
            }),
            firstColName: true));

        sb.Append(RenderCoverageDetails(coverage, suc.SourceFile, isDevMode, viaLabel: suc.Kind == "service" ? "経由する節点" : "経由する画面"));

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

            var serviceNodesById = suc.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            var guardedTransitions = suc.Transitions
                .Where(t => !string.IsNullOrWhiteSpace(t.Guard)
                    || (serviceNodesById.TryGetValue(t.From, out var fn) && fn.Kind == "decision"))
                .ToList();
            if (guardedTransitions.Count > 0)
            {
                string ServiceNodeLabel(string nodeId)
                {
                    if (!serviceNodesById.TryGetValue(nodeId, out var n)) return nodeId;
                    return n.Kind switch
                    {
                        "start" => "開始",
                        "end" => !string.IsNullOrWhiteSpace(n.Outcome) && outcomesById.TryGetValue(n.Outcome, out var on) ? $"終了（{on}）" : "終了",
                        "decision" => string.IsNullOrWhiteSpace(n.Name) ? "分岐" : n.Name!,
                        "merge" => "合流",
                        _ => string.IsNullOrWhiteSpace(n.Name) ? n.Id : n.Name!,
                    };
                }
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
                    SvgHelper.Esc(objectsById.TryGetValue(o.Object, out var bo) ? bo.Name : o.Object),
                    Editable(o.Usage, suc.SourceFile, ["objects", idx.ToString(), "usage"], isDevMode),
                }),
                firstColName: true));
            sb.Append("</details>");
        }

        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderSystemScenarioPage(
        BizSpecModel model,
        SystemDefinition sys,
        SystemUseCase suc,
        int index,
        Dictionary<string, BusinessTask> tasksById,
        bool isDevMode)
    {
        var sc = suc.Scenarios[index];
        var task = tasksById[suc.Refines];
        var outcomesById = task.Outcomes.ToDictionary(o => o.Id, o => o.Name, StringComparer.Ordinal);
        var ocName = outcomesById.TryGetValue(sc.Outcome, out var oc) ? oc : sc.Outcome;

        var baseHref = $"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}";
        var parentHref = baseHref;
        var prevHref = index > 0 ? $"{baseHref}/scenarios/{SvgHelper.Esc(suc.Scenarios[index - 1].Id)}" : null;
        var nextHref = index + 1 < suc.Scenarios.Count ? $"{baseHref}/scenarios/{SvgHelper.Esc(suc.Scenarios[index + 1].Id)}" : null;

        var pathSet = ScenarioFlowAnalyzer.AnalyzeSystem(suc, sc, sys.UserInterfaces.FirstOrDefault(u => u.Id == suc.Ui)).ExecutedTransitions.ToHashSet(StringComparer.Ordinal);
        var coveredSet = suc.Scenarios.SelectMany(s => ScenarioFlowAnalyzer.AnalyzeSystem(suc, s, sys.UserInterfaces.FirstOrDefault(u => u.Id == suc.Ui)).ExecutedTransitions).ToHashSet(StringComparer.Ordinal);
        string diagramSvg;
        string sysFrameTitle;
        if (suc.Kind == "service")
        {
            diagramSvg = _activity.Render(model, suc, pathSet, markerSuffix: sc.Id);
            sysFrameTitle = $"act {suc.Name}";
        }
        else
        {
            var ui = sys.UserInterfaces.First(u => u.Id == suc.Ui);
            var scopeSet = suc.Scope.ToHashSet(StringComparer.Ordinal);
            diagramSvg = _stateMachine.Render(ui, scopeSet, suc.Entry, coveredSet, pathSet, markerSuffix: $"{suc.Id}-{sc.Id}");
            sysFrameTitle = $"stm {ui.Name}";
        }

        var sb = new StringBuilder();
        sb.Append(RenderScenarioTopNav(parentHref, suc.Name, index + 1, suc.Scenarios.Count, prevHref, nextHref));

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
        sb.Append("</dl>");

        sb.Append(RenderDiagramCard(sysFrameTitle, diagramSvg, ""));

        if (suc.Kind == "user")
        {
            sb.Append(RenderScenarioScreenSteps(sys, sys.UserInterfaces.First(u => u.Id == suc.Ui), sc, suc.SourceFile, isDevMode));
        }

        sb.Append("<h2>手順と期待結果</h2>");
        sb.Append("<dl class=\"facts\">");
        sb.Append("<dt>手順</dt><dd>");
        sb.Append(RenderSystemScenarioStepsTable(sc, suc.SourceFile, isDevMode));
        sb.Append("</dd>");
        sb.Append($"<dt>期待結果</dt><dd>{Editable(sc.Expected, suc.SourceFile, ["scenarios", $"id={sc.Id}", "expected"], isDevMode)}</dd>");
        sb.Append($"<dt>終わり方</dt><dd>作業結果「{SvgHelper.Esc(ocName)}」</dd>");
        sb.Append("</dl>");
        sb.Append("</section>");
        return sb.ToString();
    }

    // シナリオが通る画面遷移ごとに、その時点の画面・入力値・操作の画面項目・遷移先を並べる（ADR-45）
    private static string RenderScenarioScreenSteps(SystemDefinition sys, UserInterface ui, SystemScenario sc, string sourceFile, bool isDevMode)
    {
        var steps = ScenarioInputAnalyzer.ScreenSteps(sc, ui);
        if (steps is null) return "";
        var screensById = ui.Screens.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var specsById = ui.ScreenSpecs.ToDictionary(s => s.Id, StringComparer.Ordinal);

        string ScreenCell(string? id) =>
            id is null ? "任意の画面" : screensById.TryGetValue(id, out var screen) ? ScreenLink(sys, ui, screen) : SvgHelper.Esc(id);

        string InputCell(ScenarioScreenStep step)
        {
            var lines = step.Inputs.Select(x =>
            {
                var valueHtml = string.IsNullOrEmpty(x.Value.Value) && !isDevMode
                    ? "（未入力）"
                    : Editable(x.Value.Value, sourceFile, ["scenarios", $"id={sc.Id}", "inputs", x.InputIndex.ToString(), "values", x.ValueIndex.ToString(), "value"], isDevMode);
                var line = $"{SvgHelper.Esc(x.Item.Name)}：{valueHtml}";
                if (x.Violates is { } v)
                {
                    var message = !string.IsNullOrEmpty(v.Message)
                                  && specsById.TryGetValue(x.ScreenId, out var spec)
                                  && spec.Messages.FirstOrDefault(m => string.Equals(m.Id, v.Message, StringComparison.Ordinal)) is { } m
                        ? $"（{SvgHelper.Esc(m.Id)}：{SvgHelper.Esc(m.Text)}）"
                        : "";
                    line += $"<br><span class=\"note-inline\">入力チェック違反：{SvgHelper.Esc(v.Rule)}{message}</span>";
                }
                return $"<li>{line}</li>";
            }).ToList();
            return lines.Count == 0 ? "—" : "<ul class=\"plain\">" + string.Concat(lines) + "</ul>";
        }

        var rows = steps.Select(step => new[]
        {
            $"<span class=\"nowrap\">{step.Step + 1}</span>",
            ScreenCell(step.ScreenId),
            InputCell(step),
            step.OperationItems.Count == 0 ? "—" : SvgHelper.Esc(string.Join("、", step.OperationItems.Select(i => i.Name))),
            SvgHelper.Esc(step.Transition.Event),
            step.StaysOnScreen ? "現在画面を維持" : ScreenCell(step.Transition.To),
        });
        var sb = new StringBuilder();
        sb.Append("<h2>画面と操作</h2>");
        sb.Append(RenderTable(["#", "画面", "入力値", "操作の画面項目", "アクターの操作・イベント", "遷移先"], rows));
        return sb.ToString();
    }

    private static string RenderSystemScenarioStepsTable(SystemScenario sc, string sourceFile, bool isDevMode)
    {
        if (sc.Steps.Count == 0) return "—";
        var sb = new StringBuilder();
        sb.Append("<div class=\"tbl\"><table class=\"step-table\"><thead><tr>");
        sb.Append("<th class=\"step-num\">#</th><th class=\"step-col\">アクター</th><th class=\"step-col\">システム</th>");
        sb.Append("</tr></thead><tbody>");
        for (var i = 0; i < sc.Steps.Count; i++)
        {
            var step = sc.Steps[i];
            var actorHtml = string.IsNullOrWhiteSpace(step.Actor) && !isDevMode
                ? "<span class=\"step-empty\">—</span>"
                : Editable(step.Actor ?? "", sourceFile, ["scenarios", $"id={sc.Id}", "steps", i.ToString(), "actor"], isDevMode);
            var systemHtml = string.IsNullOrWhiteSpace(step.System) && !isDevMode
                ? "<span class=\"step-empty\">—</span>"
                : Editable(step.System ?? "", sourceFile, ["scenarios", $"id={sc.Id}", "steps", i.ToString(), "system"], isDevMode);
            sb.Append($"<tr><td class=\"step-num\">{i + 1}</td><td>{actorHtml}</td><td>{systemHtml}</td></tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    private static string RenderScenarioTopNav(string parentHref, string parentName, int position, int total, string? prevHref, string? nextHref)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"sc-top-nav\">");
        sb.Append($"<a class=\"back-link\" href=\"{parentHref}\">← {SvgHelper.Esc(parentName)} に戻る</a>");
        sb.Append("<div class=\"sc-pager\">");
        if (prevHref is not null)
        {
            sb.Append($"<a class=\"pager-btn\" href=\"{prevHref}\">← 前のシナリオ</a>");
        }
        else
        {
            sb.Append("<span class=\"pager-btn is-disabled\">← 前のシナリオ</span>");
        }
        sb.Append($"<span class=\"pager-pos\">{position} / {total}</span>");
        if (nextHref is not null)
        {
            sb.Append($"<a class=\"pager-btn\" href=\"{nextHref}\">次のシナリオ →</a>");
        }
        else
        {
            sb.Append("<span class=\"pager-btn is-disabled\">次のシナリオ →</span>");
        }
        sb.Append("</div></div>");
        return sb.ToString();
    }

    private static string FormatCoverageSummaryCell(UseCaseCoverageReport cov, int scenarioCount)
    {
        var parts = new List<string> { $"遷移 {cov.CoveredTransitions}/{cov.TotalTransitions}" };
        if (cov.Pairs.Count > 0)
        {
            var exText = cov.ExcludedPairs > 0 ? $"・対象外 {cov.ExcludedPairs}" : "";
            parts.Add($"連続2遷移 {cov.CoveredPairs}/{cov.EffectiveTotalPairs}{exText}");
        }
        return $"<span class=\"nowrap\">{SvgHelper.Esc(string.Join(" / ", parts))}（シナリオ {scenarioCount}）</span>";
    }

    private static string RenderCoverageBadges(UseCaseCoverageReport report)
    {
        if (report.TotalTransitions == 0 && report.Pairs.Count == 0 && report.TotalOutcomes == 0) return "";
        var sb = new StringBuilder();
        sb.Append("<span class=\"diagram-status\" data-diagram-status>");
        if (report.TotalTransitions > 0)
        {
            var pct = (int)Math.Round(report.CoveredTransitions * 100.0 / report.TotalTransitions);
            var cls = report.CoveredTransitions == report.TotalTransitions ? "cov-badge cov-ok" : "cov-badge cov-warn";
            sb.Append($"<span class=\"{cls}\" title=\"単一遷移網羅（0-switch）：シナリオで確認済みの遷移数 / 全遷移数\">遷移 {report.CoveredTransitions}/{report.TotalTransitions} ({pct}%)</span>");
        }
        if (report.Pairs.Count > 0)
        {
            var eff = report.EffectiveTotalPairs;
            var pct = eff > 0 ? (int)Math.Round(report.CoveredPairs * 100.0 / eff) : 100;
            var cls = report.UncoveredPairs == 0 ? "cov-badge cov-ok" : "cov-badge cov-warn";
            var exText = report.ExcludedPairs > 0 ? $"・対象外 {report.ExcludedPairs}" : "";
            sb.Append($"<span class=\"{cls}\" title=\"連続する2遷移網羅（1-switch）：確認済み / 対象（理由付き対象外を除く）\">連続2遷移 {report.CoveredPairs}/{eff} ({pct}%{exText})</span>");
        }
        if (report.TotalOutcomes > 0)
        {
            var cls = report.CoveredOutcomes == report.TotalOutcomes ? "cov-badge cov-ok" : "cov-badge cov-warn";
            sb.Append($"<span class=\"{cls}\" title=\"詳細化先作業の全作業結果に対するシナリオ到達数\">作業結果 {report.CoveredOutcomes}/{report.TotalOutcomes}</span>");
        }
        sb.Append("</span>");
        return sb.ToString();
    }

    private static string RenderCoverageDetails(UseCaseCoverageReport report, string sourceFile, bool isDevMode, string viaLabel)
    {
        if (report.Pairs.Count == 0 && report.Outcomes.Count == 0) return "";
        var hasGap = report.UncoveredPairs > 0 || report.CoveredOutcomes < report.TotalOutcomes;
        var openAttr = hasGap ? " open" : "";
        var summaryParts = new List<string>();
        if (report.Pairs.Count > 0)
        {
            summaryParts.Add($"連続する2遷移 {report.CoveredPairs}/{report.EffectiveTotalPairs}（対象外 {report.ExcludedPairs}・未確認 {report.UncoveredPairs}）");
        }
        if (report.TotalOutcomes > 0)
        {
            summaryParts.Add($"作業結果 {report.CoveredOutcomes}/{report.TotalOutcomes}");
        }

        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\"{openAttr}><summary>網羅状況の詳細（{SvgHelper.Esc(string.Join(" / ", summaryParts))}）</summary>");
        if (report.Pairs.Count > 0)
        {
            var ordered = report.Pairs
                .OrderBy(p => p.Status switch
                {
                    PairCoverageStatus.Uncovered => 0,
                    PairCoverageStatus.Excluded => 1,
                    _ => 2,
                })
                .ToList();
            sb.Append(RenderTable(
                [viaLabel, "前の遷移", "次の遷移", "状態", "確認シナリオ・対象外理由"],
                ordered.Select(p =>
                {
                    var badge = p.Status switch
                    {
                        PairCoverageStatus.Covered => "<span class=\"cov-badge cov-ok\">確認済み</span>",
                        PairCoverageStatus.Excluded => "<span class=\"cov-badge cov-muted\">対象外</span>",
                        _ => "<span class=\"cov-badge cov-warn\">未確認</span>",
                    };
                    var detail = p.Status switch
                    {
                        PairCoverageStatus.Covered => SvgHelper.Esc(string.Join("、", p.CoveredByScenarios)),
                        PairCoverageStatus.Excluded => p.ExclusionIndex.HasValue
                            ? Editable(p.ExclusionReason ?? "", sourceFile, ["excluded_pairs", p.ExclusionIndex.Value.ToString(), "reason"], isDevMode)
                            : SvgHelper.Esc(p.ExclusionReason ?? ""),
                        _ => "<span class=\"step-empty\">シナリオ追加または理由付き対象外宣言が必要</span>",
                    };
                    return new[]
                    {
                        $"<span class=\"nowrap\">{SvgHelper.Esc(p.ViaNodeLabel)}</span>",
                        SvgHelper.Esc(p.FirstLabel),
                        SvgHelper.Esc(p.SecondLabel),
                        badge,
                        detail,
                    };
                })));
        }
        if (report.TotalOutcomes > 0 && report.CoveredOutcomes < report.TotalOutcomes)
        {
            sb.Append("<h3 class=\"sub-h3\">作業結果の網羅</h3>");
            sb.Append(RenderTable(
                ["作業結果", "状態", "確認シナリオ"],
                report.Outcomes.Select(o => new[]
                {
                    SvgHelper.Esc(o.OutcomeName),
                    o.Covered ? "<span class=\"cov-badge cov-ok\">確認済み</span>" : "<span class=\"cov-badge cov-warn\">未確認</span>",
                    o.Covered ? SvgHelper.Esc(string.Join("、", o.CoveredByScenarios)) : "—",
                }),
                firstColName: true));
        }
        sb.Append("</details>");
        return sb.ToString();
    }

    private static string RenderBusinessCrossCoverageDetails(BusinessCrossCoverageReport cross)
    {
        if (cross.TotalDefUse == 0 && cross.TotalStates == 0) return "";
        var parts = new List<string>();
        if (cross.TotalDefUse > 0) parts.Add($"変更→参照ペア {cross.CoveredDefUse}/{cross.TotalDefUse}");
        if (cross.TotalStates > 0) parts.Add($"状態到達 {cross.CoveredStates}/{cross.TotalStates}");
        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\"><summary>ビジネスレイヤー横断の網羅状況（{SvgHelper.Esc(string.Join(" / ", parts))}）</summary>");
        if (cross.TotalDefUse > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">ビジネスオブジェクトの変更 → 参照ペア</h3>");
            sb.Append(RenderTable(
                ["オブジェクト", "変更作業 → 参照作業", "ビジネスユースケース", "状態", "確認シナリオ"],
                cross.DefUsePairs
                    .OrderBy(p => p.Covered ? 1 : 0)
                    .Select(p => new[]
                    {
                        SvgHelper.Esc(p.ObjectName),
                        SvgHelper.Esc($"{p.WriterTaskName} → {p.ReaderTaskName}"),
                        SvgHelper.Esc(p.BusinessUseCaseName),
                        p.Covered ? "<span class=\"cov-badge cov-ok\">確認済み</span>" : "<span class=\"cov-badge cov-warn\">未確認</span>",
                        p.Covered ? SvgHelper.Esc(string.Join("、", p.CoveredByScenarios)) : "—",
                    }),
                firstColName: true));
        }
        if (cross.TotalStates > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">ビジネスオブジェクトの状態到達</h3>");
            sb.Append(RenderTable(
                ["オブジェクト", "状態軸", "状態", "到達", "確認シナリオ"],
                cross.ObjectStates
                    .OrderBy(s => s.Covered ? 1 : 0)
                    .Select(s => new[]
                    {
                        SvgHelper.Esc(s.ObjectName),
                        SvgHelper.Esc(s.AxisName),
                        SvgHelper.Esc(s.StateName),
                        s.Covered ? "<span class=\"cov-badge cov-ok\">到達済み</span>" : "<span class=\"cov-badge cov-muted\">未到達</span>",
                        s.Covered ? SvgHelper.Esc(string.Join("、", s.CoveredByScenarios)) : "—",
                    }),
                firstColName: true));
        }
        sb.Append("</details>");
        return sb.ToString();
    }

    private static string RenderDiagramCard(
        string frameTitle,
        string svgHtml,
        string statusBadgeHtml,
        string? layoutViewKey = null,
        string? layoutViewLabel = null)
    {
        var layoutControls = string.IsNullOrEmpty(layoutViewKey)
            ? ""
            : """
              <button type="button" class="layout-btn" data-layout-toggle aria-pressed="false" title="クラスをドラッグして配置を整える">レイアウト編集：OFF</button>
              <button type="button" class="layout-btn layout-save" data-layout-save hidden>配置を保存</button>
              <button type="button" class="layout-btn" data-layout-reset hidden title="手動配置を解除して自動レイアウトへ戻す">自動配置に戻す</button>
              <span class="toolbar-sep"></span>
              """;
        var layoutAttr = string.IsNullOrEmpty(layoutViewKey)
            ? ""
            : $" data-layout-view=\"{SvgHelper.Esc(layoutViewKey)}\" data-layout-label=\"{SvgHelper.Esc(layoutViewLabel ?? layoutViewKey)}\"";
        return $"""
        <div class="diagram-card" data-diagram{layoutAttr}>
          <div class="diagram-frame-bar">
            <div class="diagram-frame-tab">
              <span class="diagram-frame-tab-label">{SvgHelper.Esc(frameTitle)}</span>
              <svg class="diagram-frame-tab-corner" viewBox="0 0 14 28" width="14" height="28" aria-hidden="true"><polygon points="0,0 13.3,0 13.3,17 1,27.3 0,27.3" fill="#f1f5f9"/><polyline points="13.3,0 13.3,17 1,27.3 0,27.3" fill="none" stroke="#64748b" stroke-width="1.3"/></svg>
            </div>
            <div class="diagram-frame-actions">
              {statusBadgeHtml}
              <div class="diagram-controls">
                {layoutControls}
                <button type="button" data-action="zoom-out" title="縮小">−</button>
                <span class="diagram-zoom" data-zoom-label>100%</span>
                <button type="button" data-action="zoom-in" title="拡大">＋</button>
                <button type="button" data-action="reset" title="表示をリセット">リセット</button>
                <button type="button" data-action="fullscreen" title="全画面表示の切替">全画面</button>
              </div>
            </div>
          </div>
          <div class="diagram-viewport" data-viewport>
            <div class="diagram-stage" data-stage>{svgHtml}</div>
          </div>
        </div>
        """;
    }

    private static string Editable(string text, string file, string[] pathSegments, bool isDevMode)
    {
        if (!isDevMode || string.IsNullOrEmpty(file))
        {
            return SvgHelper.Esc(text);
        }
        var pathJson = JsonSerializer.Serialize(pathSegments);
        if (string.IsNullOrEmpty(text))
        {
            return $"<span class=\"editable is-empty\" data-edit-file=\"{SvgHelper.Esc(file)}\" data-edit-path=\"{SvgHelper.Esc(pathJson)}\" data-empty=\"1\"></span>";
        }
        return $"<span class=\"editable\" data-edit-file=\"{SvgHelper.Esc(file)}\" data-edit-path=\"{SvgHelper.Esc(pathJson)}\">{SvgHelper.Esc(text)}</span>";
    }

    private static string RenderEditableList(IReadOnlyList<string> items, string file, string[] basePath, bool isDevMode)
    {
        if (items.Count == 0) return "—";
        if (items.Count == 1)
        {
            return Editable(items[0], file, [.. basePath, "0"], isDevMode);
        }
        var sb = new StringBuilder("<ul class=\"plain\">");
        for (var i = 0; i < items.Count; i++)
        {
            sb.Append($"<li>{Editable(items[i], file, [.. basePath, i.ToString()], isDevMode)}</li>");
        }
        sb.Append("</ul>");
        return sb.ToString();
    }

    private static string RenderTable(IEnumerable<string> headers, IEnumerable<string[]> rows, bool firstColName = false)
    {
        var headerList = headers.ToList();
        var sb = new StringBuilder();
        sb.Append("<div class=\"tbl\"><table><thead><tr>");
        for (var i = 0; i < headerList.Count; i++)
        {
            var cls = firstColName && i == 0 ? " class=\"col-name\"" : "";
            sb.Append($"<th{cls}>{SvgHelper.Esc(headerList[i])}</th>");
        }
        sb.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            sb.Append("<tr>");
            for (var i = 0; i < row.Length; i++)
            {
                var cls = firstColName && i == 0 ? " class=\"col-name\"" : "";
                sb.Append($"<td{cls}>{row[i]}</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    private static string FormatTaskKind(string kind) => kind switch
    {
        "user" => "ユーザー作業",
        "service" => "サービス作業",
        "manual" => "マニュアル作業",
        _ => kind,
    };

    private static string FormatEditableTransitionLabel(ScreenTransition t, string sourceFile, bool isDevMode)
    {
        if (!isDevMode)
        {
            return SvgHelper.Esc(t.FormatLabel());
        }
        var eventHtml = Editable(t.Event, sourceFile, ["transitions", $"id={t.Id}", "event"], true);
        if (!string.IsNullOrWhiteSpace(t.Effect))
        {
            var effectHtml = Editable(t.Effect!, sourceFile, ["transitions", $"id={t.Id}", "effect"], true);
            return $"{eventHtml} / {effectHtml}";
        }
        var emptyEffectHtml = Editable("", sourceFile, ["transitions", $"id={t.Id}", "effect"], true);
        return $"{eventHtml}<span class=\"edit-only\"> / {emptyEffectHtml}</span>";
    }

    private static string FormatObjectStates(BusinessObject obj, bool isDevMode)
    {
        if (obj.StateAxes.Count == 0) return "—";
        return string.Join("<br>", obj.StateAxes.Select(ax =>
        {
            var axisName = Editable(ax.Name, obj.SourceFile, ["objects", $"id={obj.Id}", "state_axes", $"id={ax.Id}", "name"], isDevMode);
            var states = string.Join("、", ax.States.Select(s =>
                Editable(s.Name, obj.SourceFile, ["objects", $"id={obj.Id}", "state_axes", $"id={ax.Id}", "states", $"id={s.Id}", "name"], isDevMode)));
            return $"<b>{axisName}</b>：{states}";
        }));
    }

    private static string FormatPreconditionStates(
        IReadOnlyList<TaskObjectRef> objectRefs,
        Dictionary<string, BusinessObject> objectsById)
    {
        var chips = new List<string>();
        foreach (var objRef in objectRefs)
        {
            foreach (var ps in objRef.PreconditionStates)
            {
                chips.Add(FormatStateChip(objRef.Object, ps.Axis, ps.State, objectsById));
            }
        }
        return chips.Count > 0 ? string.Join("", chips) : "";
    }

    private static string FormatStateChanges(
        IReadOnlyList<StateChange> changes,
        Dictionary<string, BusinessObject> objectsById)
    {
        if (changes.Count == 0) return "";
        return string.Join("", changes.Select(ch => FormatStateChip(ch.Object, ch.Axis, ch.State, objectsById)));
    }

    private static string FormatStateChip(
        string objectId,
        string axisId,
        string stateId,
        Dictionary<string, BusinessObject> objectsById)
    {
        var objName = objectId;
        var axisName = axisId;
        var stateName = stateId;
        if (objectsById.TryGetValue(objectId, out var obj))
        {
            objName = obj.Name;
            var axis = obj.StateAxes.FirstOrDefault(a => string.Equals(a.Id, axisId, StringComparison.Ordinal));
            if (axis is not null)
            {
                axisName = axis.Name;
                var state = axis.States.FirstOrDefault(s => string.Equals(s.Id, stateId, StringComparison.Ordinal));
                if (state is not null)
                {
                    stateName = state.Name;
                }
            }
        }
        return $"<span class=\"state-chip\">{SvgHelper.Esc(objName)}（{SvgHelper.Esc(axisName)}：{SvgHelper.Esc(stateName)}）</span>";
    }

    private static string WrapShell(string title, string appHtml, bool isDevMode)
    {
        var devScript = isDevMode
            ? """
              var isEditMode = false;
              var pendingReload = false;
              var snapshotSeq = 0;
              var clientId = (window.crypto && crypto.randomUUID) ? crypto.randomUUID() : ('c-' + Math.random().toString(36).slice(2) + '-' + Date.now());
              function isEditingActive(){
                return !!document.querySelector('.inline-editor, .is-layout-edit');
              }
              function fileVersion(file){
                var holder = document.querySelector('[data-file-versions]');
                var versions = holder ? JSON.parse(holder.getAttribute('data-file-versions')) : {};
                return Object.prototype.hasOwnProperty.call(versions, file) ? versions[file] : 'missing';
              }
              function setFileVersion(file, version){
                var holder = document.querySelector('[data-file-versions]');
                if (!holder || !version) return;
                var versions = JSON.parse(holder.getAttribute('data-file-versions') || '{}');
                versions[file] = version;
                holder.setAttribute('data-file-versions', JSON.stringify(versions));
              }
              function escapeHtml(s){
                return String(s || '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
              }
              function syncEditModeUI(){
                document.body.classList.toggle('is-edit-mode', isEditMode);
                document.querySelectorAll('[data-edit-toggle]').forEach(function(btn){
                  btn.textContent = isEditMode ? '文言編集モード：ON' : '文言編集モード：OFF';
                  btn.classList.toggle('is-on', isEditMode);
                  btn.setAttribute('aria-pressed', isEditMode ? 'true' : 'false');
                });
              }
              function formatDiagnosticItems(list){
                return list.map(function(e){
                  var loc = e.element ? (e.filePath + ' (' + e.element + ')') : e.filePath;
                  return '<li><b>' + escapeHtml(loc) + '</b>: ' + escapeHtml(e.message) + '</li>';
                }).join('');
              }
              function renderErrors(errors){
                var banner = document.getElementById('error-banner');
                if (!errors || errors.length === 0){ banner.hidden = true; banner.innerHTML = ''; return; }
                banner.innerHTML = '<h4>構造エラーが検出されました（直前の図を表示しています）</h4><ul>' + formatDiagnosticItems(errors) + '</ul>';
                banner.hidden = false;
              }
              function renderWarnings(warnings){
                var banner = document.getElementById('warning-banner');
                if (!banner) return;
                if (!warnings || warnings.length === 0){ banner.hidden = true; banner.innerHTML = ''; return; }
                banner.innerHTML = '<h4>警告が検出されました（論理モデルの表示は継続しています）</h4><ul>' + formatDiagnosticItems(warnings) + '</ul>';
                banner.hidden = false;
              }
              function flushPendingReload(){
                if (pendingReload && !isEditingActive()){
                  refreshSnapshot(true, function(){ showToast('仕様の変更を反映しました'); });
                }
              }
              function refreshSnapshot(force, onUpdated){
                if (!force && isEditingActive()){ pendingReload = true; return false; }
                var reqSeq = ++snapshotSeq;
                var activeTabBtn = document.querySelector('[data-tab-group] .tab-btn.is-active');
                var activeTabKey = activeTabBtn ? activeTabBtn.getAttribute('data-tab-key') : null;
                var activeTabTarget = activeTabBtn ? activeTabBtn.getAttribute('data-tab-target') : null;
                var allTrees = document.querySelectorAll('[data-nav-tree]');
                var hadNavTrees = allTrees.length > 0;
                var openTrees = [];
                allTrees.forEach(function(t){
                  if (t.classList.contains('is-open')) openTrees.push(t.getAttribute('data-nav-tree'));
                });
                var searchEl = document.querySelector('[data-nav-search]');
                var searchValue = searchEl ? searchEl.value : '';
                var openDetails = [];
                document.querySelectorAll('.view.is-active details.ref-fold').forEach(function(d, idx){
                  if (d.open) openDetails.push(idx);
                });
                var diagramStates = [];
                document.querySelectorAll('.view.is-active [data-diagram]').forEach(function(card, idx){
                  if (typeof card._getViewState === 'function'){
                    var st = card._getViewState();
                    if (st && (st.scale !== 1 || st.tx !== 0 || st.ty !== 0)){
                      diagramStates.push({ idx: idx, viewKey: card.getAttribute('data-layout-view') || '', state: st });
                    }
                  }
                });
                fetch('/api/snapshot').then(function(r){ return r.json(); }).then(function(data){
                  if (reqSeq !== snapshotSeq) return;
                  if (!force && isEditingActive()){ pendingReload = true; return; }
                  pendingReload = false;
                  renderErrors(data.errors || []);
                  renderWarnings(data.warnings || []);
                  if (data.ok && data.appHtml){
                    var scrollY = window.scrollY;
                    exitAllFullscreen();
                    var app = document.getElementById('app');
                    app.innerHTML = data.appHtml;
                    if (hadNavTrees){
                      app.querySelectorAll('[data-nav-tree]').forEach(function(t){
                        var isOpen = openTrees.indexOf(t.getAttribute('data-nav-tree')) !== -1;
                        t.classList.toggle('is-open', isOpen);
                        var btn = t.querySelector(':scope > .nav-row > [data-nav-toggle]');
                        if (btn) btn.setAttribute('aria-expanded', isOpen ? 'true' : 'false');
                      });
                    }
                    bindInteractions(app);
                    applyRoute(true);
                    var restoredTab = null;
                    if (activeTabKey){
                      app.querySelectorAll('[data-tab-group] [data-tab-key]').forEach(function(b){
                        if (!restoredTab && b.getAttribute('data-tab-key') === activeTabKey) restoredTab = b;
                      });
                    }
                    if (!restoredTab && activeTabTarget){
                      app.querySelectorAll('[data-tab-group] [data-tab-target]').forEach(function(b){
                        if (!restoredTab && b.getAttribute('data-tab-target') === activeTabTarget) restoredTab = b;
                      });
                    }
                    if (restoredTab) restoredTab.click();
                    if (searchValue){
                      var newSearch = app.querySelector('[data-nav-search]');
                      if (newSearch){
                        newSearch.value = searchValue;
                        newSearch.dispatchEvent(new Event('input'));
                      }
                    }
                    if (openDetails.length > 0){
                      app.querySelectorAll('.view.is-active details.ref-fold').forEach(function(d, idx){
                        if (openDetails.indexOf(idx) !== -1) d.open = true;
                      });
                    }
                    if (diagramStates.length > 0){
                      var newCards = app.querySelectorAll('.view.is-active [data-diagram]');
                      diagramStates.forEach(function(entry){
                        var targetCard = null;
                        if (entry.viewKey){
                          newCards.forEach(function(c){
                            if (!targetCard && c.getAttribute('data-layout-view') === entry.viewKey) targetCard = c;
                          });
                        }
                        if (!targetCard && entry.idx < newCards.length) targetCard = newCards[entry.idx];
                        if (targetCard && typeof targetCard._setViewState === 'function'){
                          targetCard._setViewState(entry.state);
                        }
                      });
                    }
                    syncEditModeUI();
                    window.scrollTo(0, scrollY);
                    if (typeof onUpdated === 'function') onUpdated();
                  }
                }).catch(function(){});
                return true;
              }
              function bindLayoutEditing(root){
                root.querySelectorAll('[data-layout-view]').forEach(function(card){
                  var viewKey = card.getAttribute('data-layout-view');
                  var viewLabel = card.getAttribute('data-layout-label') || viewKey;
                  var toggleBtn = card.querySelector('[data-layout-toggle]');
                  var saveBtn = card.querySelector('[data-layout-save]');
                  var resetBtn = card.querySelector('[data-layout-reset]');
                  var svg = card.querySelector('svg[data-cd-view]');
                  if (!toggleBtn || !svg) return;
                  var editing = false;
                  var busy = false;
                  var offsets = {};

                  function syncLayoutUI(){
                    card.classList.toggle('is-layout-edit', editing);
                    toggleBtn.textContent = editing ? 'レイアウト編集：ON' : 'レイアウト編集：OFF';
                    toggleBtn.classList.toggle('is-on', editing);
                    toggleBtn.setAttribute('aria-pressed', editing ? 'true' : 'false');
                    if (saveBtn) saveBtn.hidden = !editing;
                    if (resetBtn) resetBtn.hidden = !editing;
                  }
                  function setBusy(flag){
                    busy = flag;
                    if (saveBtn) saveBtn.disabled = flag;
                    if (resetBtn) resetBtn.disabled = flag;
                    toggleBtn.disabled = flag;
                  }
                  function resetOffsets(){
                    offsets = {};
                    svg.querySelectorAll('.cd-box[data-node-id]').forEach(function(box){
                      box.removeAttribute('transform');
                    });
                  }

                  toggleBtn.addEventListener('click', function(){
                    if (busy) return;
                    editing = !editing;
                    if (!editing) resetOffsets();
                    syncLayoutUI();
                    showToast(editing ? 'レイアウト編集 ON：クラスをドラッグして配置し「配置を保存」を押してください' : 'レイアウト編集 OFF');
                    if (!editing) flushPendingReload();
                  });

                  svg.querySelectorAll('.cd-box[data-node-id]').forEach(function(box){
                    var nodeId = box.getAttribute('data-node-id');
                    var baseX = parseFloat(box.getAttribute('data-x') || '0');
                    var baseY = parseFloat(box.getAttribute('data-y') || '0');
                    var dragState = null;

                    box.addEventListener('pointerdown', function(e){
                      if (!editing || busy || e.button !== 0) return;
                      e.stopPropagation();
                      var ctm = svg.getScreenCTM();
                      if (!ctm) return;
                      var inv;
                      try { inv = ctm.inverse(); } catch (_err) { return; }
                      var pt = svg.createSVGPoint();
                      pt.x = e.clientX; pt.y = e.clientY;
                      var svgPt = pt.matrixTransform(inv);
                      var cur = offsets[nodeId] || { dx: 0, dy: 0 };
                      dragState = { startSvgX: svgPt.x, startSvgY: svgPt.y, origDx: cur.dx, origDy: cur.dy, inv: inv };
                      box.classList.add('is-dragging-box');
                      box.setPointerCapture(e.pointerId);
                    });

                    box.addEventListener('pointermove', function(e){
                      if (!dragState) return;
                      e.stopPropagation();
                      var pt = svg.createSVGPoint();
                      pt.x = e.clientX; pt.y = e.clientY;
                      var svgPt = pt.matrixTransform(dragState.inv);
                      var rawDx = dragState.origDx + (svgPt.x - dragState.startSvgX);
                      var rawDy = dragState.origDy + (svgPt.y - dragState.startSvgY);
                      var snapX = Math.max(20, Math.round((baseX + rawDx) / 10) * 10);
                      var snapY = Math.max(50, Math.round((baseY + rawDy) / 10) * 10);
                      var dx = snapX - baseX;
                      var dy = snapY - baseY;
                      offsets[nodeId] = { dx: dx, dy: dy };
                      box.setAttribute('transform', 'translate(' + dx + ',' + dy + ')');
                    });

                    function endDrag(){
                      if (!dragState) return;
                      dragState = null;
                      box.classList.remove('is-dragging-box');
                    }
                    box.addEventListener('pointerup', endDrag);
                    box.addEventListener('pointercancel', endDrag);
                  });

                  if (saveBtn){
                    saveBtn.addEventListener('click', function(){
                      if (busy) return;
                      var nodes = {};
                      svg.querySelectorAll('.cd-box[data-node-id]').forEach(function(box){
                        var id = box.getAttribute('data-node-id');
                        var bx = parseFloat(box.getAttribute('data-x') || '0');
                        var by = parseFloat(box.getAttribute('data-y') || '0');
                        var off = offsets[id] || { dx: 0, dy: 0 };
                        nodes[id] = { x: Math.round(bx + off.dx), y: Math.round(by + off.dy) };
                      });
                      setBusy(true);
                      var layoutVersion = fileVersion('layouts/class-diagram.yaml');
                      fetch('/api/layout/class-diagram', {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
                        body: JSON.stringify({ view: viewKey, nodes: nodes, reset: false, expectedVersion: layoutVersion })
                      }).then(function(r){ return r.json(); }).then(function(res){
                        setBusy(false);
                        if (!res.ok){
                          alert('レイアウト保存エラー: ' + (res.error || '不明なエラー'));
                          if (res.conflict){
                            editing = false;
                            resetOffsets();
                            syncLayoutUI();
                            refreshSnapshot(true, function(){ showToast('最新の内容へ更新しました'); });
                          }
                        } else {
                          setFileVersion('layouts/class-diagram.yaml', res.version);
                          editing = false;
                          resetOffsets();
                          syncLayoutUI();
                          showToast('クラス図の配置を保存しました');
                          refreshSnapshot(true);
                        }
                      }).catch(function(err){
                        setBusy(false);
                        alert('通信エラー: ' + err);
                      });
                    });
                  }

                  if (resetBtn){
                    resetBtn.addEventListener('click', function(){
                      if (busy) return;
                      if (!confirm('「' + viewLabel + '」の手動配置を削除して自動レイアウトへ戻しますか？')) return;
                      setBusy(true);
                      var layoutVersion = fileVersion('layouts/class-diagram.yaml');
                      fetch('/api/layout/class-diagram', {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
                        body: JSON.stringify({ view: viewKey, nodes: {}, reset: true, expectedVersion: layoutVersion })
                      }).then(function(r){ return r.json(); }).then(function(res){
                        setBusy(false);
                        if (!res.ok){
                          alert('リセットエラー: ' + (res.error || '不明なエラー'));
                          if (res.conflict){
                            editing = false;
                            resetOffsets();
                            syncLayoutUI();
                            refreshSnapshot(true, function(){ showToast('最新の内容へ更新しました'); });
                          }
                        } else {
                          setFileVersion('layouts/class-diagram.yaml', res.version);
                          editing = false;
                          resetOffsets();
                          syncLayoutUI();
                          showToast('自動レイアウトへ戻しました');
                          refreshSnapshot(true);
                        }
                      }).catch(function(err){
                        setBusy(false);
                        alert('通信エラー: ' + err);
                      });
                    });
                  }
                });
              }
              function closeAllInlineEditors(root){
                (root || document).querySelectorAll('.inline-editor').forEach(function(ed){
                  if (typeof ed._cancel === 'function') ed._cancel();
                });
              }
              function bindDevEditing(root){
                bindLayoutEditing(root);
                root.querySelectorAll('[data-edit-toggle]').forEach(function(btn){
                  btn.addEventListener('click', function(){
                    isEditMode = !isEditMode;
                    if (!isEditMode) closeAllInlineEditors(document);
                    syncEditModeUI();
                    showToast(isEditMode ? '文言編集モード ON：点線下線の文言をクリックして編集できます' : '文言編集モード OFF（閲覧モード）');
                  });
                });
                syncEditModeUI();

                root.querySelectorAll('.editable').forEach(function(span){
                  span.addEventListener('click', function(e){
                    if (!isEditMode) return;
                    e.preventDefault();
                    e.stopPropagation();
                    if (span.querySelector('.inline-editor')) return;
                    var isEmpty = span.getAttribute('data-empty') === '1';
                    var original = isEmpty ? '' : span.textContent;
                    var file = span.getAttribute('data-edit-file');
                    var expectedVersion = fileVersion(file);
                    var editPath = JSON.parse(span.getAttribute('data-edit-path'));
                    var isLong = original.length > 48 || original.indexOf('\n') !== -1;
                    var wrap = document.createElement('span');
                    wrap.className = 'inline-editor';
                    var input = document.createElement(isLong ? 'textarea' : 'input');
                    if (!isLong) input.type = 'text';
                    else input.rows = Math.max(3, Math.min(8, original.split('\n').length + 1));
                    input.value = original;
                    var save = document.createElement('button');
                    save.type = 'button'; save.className = 'save-btn'; save.textContent = '保存';
                    var cancel = document.createElement('button');
                    cancel.type = 'button'; cancel.textContent = '取消';
                    wrap.append(input, save, cancel);
                    wrap.addEventListener('click', function(ev){ ev.stopPropagation(); });
                    span.textContent = '';
                    span.classList.remove('is-empty');
                    span.appendChild(wrap);
                    input.focus();
                    function restore(val, skipFlush){
                      span.textContent = val;
                      if (!val){ span.classList.add('is-empty'); span.setAttribute('data-empty', '1'); }
                      else { span.classList.remove('is-empty'); span.removeAttribute('data-empty'); }
                      if (!skipFlush) flushPendingReload();
                    }
                    wrap._cancel = function(){ restore(original, false); };
                    function commit(ev){
                      if (ev) ev.stopPropagation();
                      if (save.disabled) return;
                      var next = input.value;
                      if (next === original){ restore(original, false); return; }
                      save.disabled = true;
                      fetch('/api/edit', {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json', 'X-BizSpec-Client': clientId },
                        body: JSON.stringify({ file: file, path: editPath, value: next, expectedVersion: expectedVersion })
                      }).then(function(r){ return r.json(); }).then(function(res){
                        if (!res.ok){
                          save.disabled = false;
                          alert('文言を保存できませんでした: ' + (res.error || '不明なエラー'));
                          if (res.conflict){
                            restore(original, true);
                            refreshSnapshot(true, function(){ showToast('最新の内容へ更新しました'); });
                          } else {
                            input.focus();
                          }
                        } else {
                          setFileVersion(file, res.version);
                          restore(next, true);
                          showToast('文言を保存しました');
                          if (isEditingActive()){
                            pendingReload = true;
                          } else {
                            refreshSnapshot(true);
                          }
                        }
                      }).catch(function(err){
                        save.disabled = false;
                        alert('通信エラー: ' + err);
                        input.focus();
                      });
                    }
                    save.addEventListener('click', commit);
                    cancel.addEventListener('click', function(ev){ ev.stopPropagation(); restore(original, false); });
                    input.addEventListener('keydown', function(ev){
                      if (ev.isComposing || ev.keyCode === 229) return;
                      if (ev.key === 'Escape'){ ev.stopPropagation(); restore(original, false); }
                      else if (ev.key === 'Enter' && (!isLong || ev.ctrlKey)){ ev.preventDefault(); ev.stopPropagation(); commit(); }
                    });
                  });
                });
              }
              fetch('/api/snapshot').then(function(r){ return r.json(); }).then(function(data){
                renderErrors(data.errors || []);
                renderWarnings(data.warnings || []);
              }).catch(function(){});
              var es = new EventSource('/events');
              es.onopen = function(){
                document.querySelectorAll('[data-dev-status]').forEach(function(el){ el.textContent = '● ライブ反映中'; });
              };
              es.onerror = function(){
                document.querySelectorAll('[data-dev-status]').forEach(function(el){ el.textContent = '● 再接続中...'; });
              };
              es.addEventListener('reload', function(ev){
                try {
                  var payload = ev && ev.data ? JSON.parse(ev.data) : null;
                  if (payload && payload.sourceClient === clientId) return;
                } catch (_err) {}
                if (isEditingActive()){
                  pendingReload = true;
                  showToast('仕様が変更されました（文言の編集を終えると反映します）');
                  return;
                }
                refreshSnapshot(false, function(){ showToast('仕様の変更を反映しました'); });
              });
              """
            : "function bindDevEditing(){}";

        return $$$"""
        <!doctype html>
        <html lang="ja">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{{SvgHelper.Esc(title)}}} — bizspec</title>
        <style>
        :root{
          --bg:#f8fafc;--ink:#0f172a;--muted:#475569;--line:#cbd5e1;
          --accent:#0f766e;--accent-soft:#f0fdfa;--warn:#d97706;--warn-soft:#fffbeb;
          --err:#dc2626;--err-soft:#fef2f2;--hi:#2563eb;--hi-soft:#eff6ff;
        }
        *{box-sizing:border-box}
        [hidden]{display:none !important}
        body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.65 "Segoe UI","Yu Gothic UI","Hiragino Sans",sans-serif}
        a{color:var(--accent);text-decoration:none}
        a:hover{text-decoration:underline}
        .app-shell{display:grid;grid-template-columns:280px 1fr;min-height:100vh}
        .sidebar{background:#fff;border-right:1px solid var(--line);padding:18px 12px;position:sticky;top:0;height:100vh;overflow-y:auto}
        .brand{padding:0 6px 12px;border-bottom:1px solid var(--line);margin-bottom:12px}
        .brand-name{display:block;font-size:19px;font-weight:800;color:var(--ink);margin-top:2px}
        .brand-summary{margin:6px 0 0;font-size:11.5px;line-height:1.5;color:var(--muted)}
        .dev-tools{display:flex;flex-direction:column;gap:6px;padding:10px;margin-bottom:12px;background:#f8fafc;border:1px solid var(--line);border-radius:8px}
        .dev-badge{font-size:11.5px;font-weight:700;color:var(--accent)}
        .edit-toggle{border:1px solid var(--line);background:#fff;color:var(--ink);border-radius:6px;padding:6px 10px;font-size:12px;font-weight:600;cursor:pointer;text-align:left}
        .edit-toggle:hover{border-color:#ca8a04}
        .edit-toggle.is-on{background:#fef9c3;border-color:#ca8a04;color:#854d0e}
        .export-btn{display:block;text-align:center;font-size:12px;font-weight:600;color:#fff;background:var(--accent);padding:6px 10px;border-radius:6px}
        .export-btn:hover{text-decoration:none;opacity:.92}
        .nav-search-wrap{margin-bottom:12px}
        .nav-search{width:100%;padding:6px 10px;border:1px solid var(--line);border-radius:6px;font:12.5px inherit;background:#f8fafc;color:var(--ink)}
        .nav-search:focus{outline:none;border-color:var(--accent);background:#fff}
        .nav-group{margin-bottom:10px}
        .nav-group + .nav-group{margin-top:6px;border-top:1px solid #e2e8f0;padding-top:8px}
        .nav-row{display:flex;align-items:center;gap:2px}
        .nav-toggle{flex:0 0 24px;width:24px;height:24px;border:none;background:transparent;color:#475569;cursor:pointer;padding:0;display:inline-flex;align-items:center;justify-content:center;border-radius:5px}
        .nav-toggle:hover{background:#e2e8f0;color:var(--ink)}
        .nav-chev{width:14px;height:14px;fill:none;stroke:currentColor;stroke-width:2.2;stroke-linecap:round;stroke-linejoin:round;transition:transform .14s ease}
        .nav-tree.is-open > .nav-row > .nav-toggle .nav-chev,.nav-tree.is-search-open > .nav-row > .nav-toggle .nav-chev{transform:rotate(90deg)}
        .nav-spacer{flex:0 0 24px;width:24px;display:inline-block}
        .nav-branch{display:none}
        .nav-tree.is-open > .nav-branch,.nav-tree.is-search-open > .nav-branch{display:block}
        .nav-link{display:block;flex:1;min-width:0;padding:5px 6px;border-radius:6px;color:var(--ink);font-size:13px;margin:1px 0;line-height:1.4;overflow-wrap:anywhere}
        .nav-link:hover{background:#f1f5f9;text-decoration:none}
        .nav-link.is-active{background:var(--accent-soft);color:var(--accent);font-weight:700}
        .nav-chapter{font-weight:700;font-size:13.5px;border-radius:6px}
        .nav-children{padding-left:8px;border-left:1px solid #e2e8f0;margin:2px 0 4px 11px}
        .nav-subchapter{font-weight:700;font-size:12.5px;color:#1e293b}
        .nav-subchildren{padding-left:8px;border-left:1px solid #e2e8f0;margin:2px 0 6px 11px}
        .nav-subheading{font-size:10.5px;font-weight:700;color:var(--muted);padding:8px 8px 2px 32px;letter-spacing:.03em}
        .nav-item-l1{font-size:12.5px;padding:4px 6px}
        .nav-item-l2{font-size:12px;padding:4px 6px;color:#334155}
        .nav-scenarios{padding-left:10px;border-left:1.5px solid #cbd5e1;margin:2px 0 6px 34px}
        .nav-item-scenario{font-size:12px;padding:3px 8px;color:#475569;line-height:1.4}
        .eyebrow a{color:var(--accent)}
        .content-area{padding:24px 28px 64px;max-width:1220px;width:100%}
        .view{display:none}
        .view.is-active{display:block}
        .hero{margin-bottom:20px}
        .eyebrow{font-size:11.5px;font-weight:700;letter-spacing:.04em;color:var(--accent);text-transform:uppercase}
        h1{margin:4px 0 8px;font-size:25px;line-height:1.3}
        h2{margin:26px 0 10px;font-size:17px;border-bottom:1px solid var(--line);padding-bottom:4px}
        h3{margin:16px 0 8px;font-size:15px}
        .lead{margin:0;color:var(--muted)}
        .note{margin:8px 0 14px;font-size:12.5px;color:var(--muted)}
        .nowrap{white-space:nowrap}
        .badge-warn{display:inline-block;background:var(--warn-soft);color:var(--warn);border:1px solid #fcd34d;border-radius:4px;padding:1px 6px;font-size:12px;font-weight:600}
        .section{margin-bottom:24px}
        /* Dedicated scenario page header & pager */
        .sc-top-nav{display:flex;align-items:center;justify-content:space-between;gap:12px;margin-bottom:14px;flex-wrap:wrap}
        .back-link{font-size:13.5px;font-weight:700;color:var(--accent)}
        .sc-pager{display:flex;align-items:center;gap:8px}
        .pager-btn{border:1px solid var(--line);background:#fff;color:var(--ink);border-radius:6px;padding:4px 10px;font-size:12.5px;font-weight:600}
        .pager-btn:hover{border-color:var(--accent);color:var(--accent);text-decoration:none}
        .pager-btn.is-disabled{color:#94a3b8;background:#f8fafc;pointer-events:none}
        .pager-pos{font-size:12.5px;color:var(--muted);font-variant-numeric:tabular-nums;min-width:42px;text-align:center}
        .sc-page-head{display:flex;align-items:flex-start;justify-content:space-between;gap:14px;margin-bottom:6px;flex-wrap:wrap}
        .end-badge{display:inline-block;background:var(--hi-soft);color:#1e40af;border:1px solid #bfdbfe;border-radius:99px;padding:4px 12px;font-size:12.5px;font-weight:700;white-space:nowrap;margin-top:4px}
        .sc-link{font-weight:600}
        .facts{display:grid;grid-template-columns:130px 1fr;gap:8px 16px;margin:0 0 18px}
        .facts dt{font-weight:700;color:var(--muted)}
        .facts dd{margin:0}
        .plain,.post-groups{margin:0;padding-left:18px}
        .post-groups>li{margin-bottom:4px}
        .post-sub{margin:3px 0 4px;padding-left:18px}
        .outcome-item{margin-bottom:4px}
        .outcome-item:last-child{margin-bottom:0}
        .state-meta{display:flex;flex-wrap:wrap;align-items:center;gap:4px;margin-top:4px;font-size:12px}
        .state-meta-label{font-weight:700;color:var(--muted);margin-right:2px}
        .state-chip{display:inline-block;background:var(--accent-soft);color:var(--accent);border:1px solid #99f6e4;border-radius:4px;padding:1px 6px;font-size:11.5px;font-weight:600;white-space:nowrap}
        .steps{margin:0;padding-left:20px}
        .facts dd .tbl{margin:0}
        .step-table .step-num{width:42px;text-align:center;color:var(--muted);font-variant-numeric:tabular-nums;white-space:nowrap}
        .step-table .step-col{width:calc(50% - 21px)}
        .step-empty{color:#94a3b8}
        .tbl{overflow-x:auto;margin:8px 0 14px}
        table{width:100%;border-collapse:collapse;font-size:13.5px;background:#fff}
        th,td{border:1px solid var(--line);padding:8px 10px;text-align:left;vertical-align:top}
        th{background:#f1f5f9;font-weight:700;white-space:nowrap}
        .col-name{min-width:185px}
        .screen-image{margin:8px 0 18px;padding:24px;border-radius:8px;background:#e2e8f0;text-align:center;overflow-x:auto}
        .screen-frame{display:inline-flex;flex-direction:column;max-width:100%;border:1px solid #94a3b8;border-radius:8px;overflow:hidden;background:#fff;box-shadow:0 10px 28px rgba(15,23,42,.22),0 2px 6px rgba(15,23,42,.12)}
        .screen-frame-bar{display:flex;align-items:center;gap:10px;height:28px;padding:0 12px;background:#334155;color:#e2e8f0;font-size:12px;text-align:left}
        .screen-frame-dots{display:inline-flex;gap:6px;flex:none}
        .screen-frame-dots i{width:10px;height:10px;border-radius:50%;background:#64748b}
        .screen-frame-title{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .screen-image img{display:block;max-width:100%;max-height:520px;width:auto;height:auto}
        .item-name{display:inline-block;min-width:9em}
        .item-short{display:inline-block;min-width:5em}
        .note-inline{font-size:12px;color:var(--muted)}
        details.ref-fold{margin-top:18px;border:1px solid var(--line);border-radius:8px;padding:10px 14px;background:#fff}
        details.ref-fold summary{cursor:pointer;font-weight:700;font-size:13.5px;color:var(--muted)}
        /* Error & warning overlays in dev mode */
        .banner-stack{position:sticky;top:0;z-index:5000}
        .error-banner{background:var(--err-soft);border-bottom:2px solid var(--err);color:#7f1d1d;padding:12px 20px;font-size:13px}
        .error-banner h4{margin:0 0 6px;font-size:14px;color:var(--err)}
        .error-banner ul{margin:0;padding-left:18px}
        .warning-banner{background:var(--warn-soft);border-bottom:2px solid var(--warn);color:#78350f;padding:10px 20px;font-size:13px}
        .warning-banner h4{margin:0 0 6px;font-size:13.5px;color:#b45309}
        .warning-banner ul{margin:0;padding-left:18px}
        /* Subtle inline editing cue */
        .edit-only{display:none}
        body.is-edit-mode .edit-only{display:inline}
        body.is-edit-mode .view-only{display:none}
        body.is-edit-mode .editable{border-bottom:1.5px dotted #94a3b8;cursor:text;padding-bottom:1px;transition:background .12s,border-color .12s}
        body.is-edit-mode .editable:hover{background:#fef9c3;border-bottom-color:#ca8a04;border-radius:3px}
        body.is-edit-mode .editable.is-empty::before{content:"（未入力）";color:#94a3b8;font-style:italic}
        .inline-editor{display:inline-flex;align-items:center;gap:6px;flex-wrap:wrap;width:100%;max-width:680px}
        .inline-editor input,.inline-editor textarea{font:inherit;padding:4px 8px;border:1.5px solid var(--accent);border-radius:6px;flex:1;min-width:220px;background:#fff;color:var(--ink)}
        .inline-editor button{border:1px solid var(--line);background:#fff;border-radius:6px;padding:4px 10px;font-size:12px;cursor:pointer}
        .inline-editor button.save-btn{background:var(--accent);color:#fff;border-color:var(--accent)}
        .toast{position:fixed;bottom:18px;right:18px;z-index:9999;background:#0f172a;color:#fff;padding:8px 14px;border-radius:8px;font-size:12.5px;box-shadow:0 4px 14px rgba(0,0,0,.2)}
        /* Interactive diagram frame (UML/BPMN frame with embedded controls) */
        .diagram-card{border:1.3px solid #64748b;border-radius:3px;background:#fff;overflow:hidden;margin:10px 0 18px}
        .diagram-frame-bar{display:flex;align-items:flex-start;justify-content:space-between;gap:12px;flex-wrap:wrap}
        .diagram-frame-tab{display:inline-flex;align-items:stretch;flex-shrink:0;height:28px}
        .diagram-frame-tab-label{display:inline-flex;align-items:center;padding:0 6px 0 12px;background:#f1f5f9;border-bottom:1.3px solid #64748b;font-size:12px;font-weight:700;color:#1e293b;white-space:nowrap}
        .diagram-frame-tab-corner{display:block;flex-shrink:0}
        .diagram-frame-actions{display:flex;align-items:center;gap:8px;padding:6px 8px 0 8px;flex-wrap:wrap;margin-left:auto}
        .diagram-controls{display:flex;align-items:center;gap:5px;flex-wrap:wrap}
        .diagram-controls button{border:1px solid var(--line);background:#fff;color:var(--ink);border-radius:5px;padding:3px 8px;font-size:12px;cursor:pointer}
        .diagram-controls button:hover{background:var(--accent-soft);border-color:var(--accent)}
        .diagram-zoom{min-width:42px;text-align:center;font-size:12px;font-variant-numeric:tabular-nums;color:var(--muted)}
        .diagram-status{display:inline-flex;align-items:center;gap:6px;font-size:12px}
        .cov-badge{font-weight:700;padding:2px 8px;border-radius:99px;font-size:11.5px;white-space:nowrap}
        .cov-ok{background:#dcfce7;color:#166534}
        .cov-warn{background:var(--warn-soft);color:var(--warn);border:1px solid #fcd34d}
        .cov-muted{background:#f1f5f9;color:#475569;border:1px solid #cbd5e1}
        .sub-h3{font-size:13.5px;margin:14px 0 6px;color:var(--ink)}
        .diagram-viewport{position:relative;overflow:hidden;background:#fff;min-height:180px;cursor:grab;user-select:none;touch-action:none}
        .diagram-viewport.is-dragging{cursor:grabbing}
        .diagram-stage{transform-origin:0 0;padding:6px 12px 12px;display:inline-block;min-width:100%}
        .diagram-svg{display:block;width:100%;height:auto}
        .diagram-card.is-fullscreen{position:fixed;inset:0;z-index:9999;margin:0;border-radius:0;display:flex;flex-direction:column}
        .diagram-card.is-fullscreen .diagram-viewport{flex:1;height:100%}
        /* SVG diagram styles */
        .pl{fill:#fff;stroke:#64748b;stroke-width:1.3}
        .ll{font-size:13px;font-weight:700;fill:#1e293b}
        .fb{fill:#fff;stroke:#1e293b;stroke-width:1.6}
        .fb-linked{stroke:#0f766e;stroke-width:1.8}
        .fbo{fill:#f8fafc;stroke:#cbd5e1;stroke-width:1.3}
        .task-link{cursor:pointer}
        .task-link:hover .fb{stroke:var(--accent);stroke-width:2.4;fill:var(--accent-soft)}
        .link-ind{font-size:10px;font-weight:700;fill:#0f766e}
        .fe{fill:#fff;stroke:#1e293b;stroke-width:3}
        .fk{fill:#1e293b}
        .fg{stroke:#1e293b;stroke-width:2;fill:none}
        .fy{font-size:10.5px;fill:#64748b;font-weight:600}
        .fn,.fna{font-size:12.5px;fill:#0f172a;font-weight:600}
        .fno{font-size:12.5px;fill:#94a3b8;font-weight:600}
        .fl{fill:none;stroke:#1e293b;stroke-width:1.7}
        .fl-local{stroke:#475569;stroke-width:1.5}
        .stm-menu rect{fill:#f1f5f9;stroke:#475569;stroke-width:1.2}
        .stm-menu path{fill:none;stroke:#475569;stroke-width:1.4;stroke-linecap:round}
        .stm-menu.is-out rect{fill:#f8fafc;stroke:#cbd5e1}
        .stm-menu.is-out path{stroke:#cbd5e1}
        .stm-menu-lg{font-size:11px;font-weight:500;fill:#475569}
        .fl-loop{stroke:#64748b;stroke-width:1.3;stroke-opacity:.65;stroke-dasharray:5 3}
        .fl2{fill:none;stroke:#0f766e;stroke-width:2.2}
        .fo{fill:none;stroke:#cbd5e1;stroke-width:1.3}
        .fl-uncovered{stroke:#d97706 !important;stroke-width:2.4 !important;stroke-opacity:1 !important}
        .is-dimmed{opacity:.18 !important}
        .is-highlighted{stroke:#2563eb !important;stroke-width:3.4 !important;stroke-opacity:1 !important;opacity:1 !important;stroke-dasharray:none !important}
        .fa{fill:#1e293b}
        .fmo{fill:none;stroke:#1e293b;stroke-width:1.6}
        .fmi{fill:none;stroke:#0f766e;stroke-width:2}
        .fmm{fill:none;stroke:#cbd5e1;stroke-width:1.4}
        .fmhi{fill:none;stroke:#2563eb;stroke-width:2.2}
        .fa2c{fill:#0f766e;stroke:#fff;stroke-width:2}
        .pill rect{fill:#ffffff;fill-opacity:.94;stroke:none}
        .ft{font-size:11px;fill:#0f172a;font-weight:600}
        .ft-eff{font-size:10.5px;fill:#475569;font-weight:500}
        .ft-hi{fill:#1d4ed8 !important;font-weight:700 !important}
        .ft-loop{fill:#64748b;font-weight:500}
        .fs{font-size:10.5px;fill:#94a3b8}
        .flg{fill:#f8fafc;stroke:#cbd5e1;stroke-width:1}
        .flt{font-size:11.5px;fill:#334155}
        .stm-comp{fill:#ffffff;stroke:#475569;stroke-width:1.5}
        .stm-comp-hdr{fill:#f1f5f9;stroke:none}
        .stm-comp-title{font-size:12.5px;font-weight:700;fill:#1e293b}
        .stm-comp-div{stroke:#94a3b8;stroke-width:1.2}
        .stm-sub-div{stroke:#cbd5e1;stroke-width:1.1}
        .stm-sub-ev{font-size:10.5px;font-weight:600;fill:#0f172a}
        .stm-sub-ef{font-size:10px;font-weight:500;fill:#475569}
        .stm-it-bg{fill:none;stroke:none}
        .stm-it-in{fill:#f0fdfa;stroke:#99f6e4;stroke-width:1}
        .stm-it-uncovered{fill:#fffbeb;stroke:#f59e0b;stroke-width:1.4}
        .stm-it-hi{fill:#eff6ff;stroke:#2563eb;stroke-width:1.6}
        .stm-it-ev{font-size:11.5px;font-weight:600;fill:#0f172a}
        .stm-it-ef{font-size:11.5px;font-weight:500;fill:#475569}
        .stm-it-txt-in{fill:#0f766e}
        .stm-it-txt-out{fill:#94a3b8;font-weight:500}
        .stm-it-txt-hi{fill:#1d4ed8;font-weight:700}
        .stm-ci-entry{font-size:10.5px;font-weight:700;fill:#0f766e}
        .uc-boundary{fill:#f8fafc;stroke:#64748b;stroke-width:1.4}
        .uc-boundary-title{font-size:13px;font-weight:700;fill:#1e293b}
        .uc-assoc{stroke:#475569;stroke-width:1.6}
        .uc-actor-line{fill:#fff;stroke:#1e293b;stroke-width:1.8;stroke-linecap:round}
        .uc-oval{fill:#fff;stroke:#0f766e;stroke-width:1.8}
        .uc-link{cursor:pointer}
        .cd-link{cursor:pointer}
        .cd-link:hover .cd-rect,.cd-link:focus .cd-rect{fill:var(--accent-soft);stroke:var(--accent);stroke-width:2}
        .uc-link:hover .uc-oval{fill:var(--accent-soft);stroke-width:2.4}
        /* Class diagram styles */
        .cd-band{fill:#f8fafc;stroke:#cbd5e1;stroke-width:1.2}
        .cd-band-ext{fill:#fcfcfd;stroke:#cbd5e1;stroke-dasharray:5 3}
        .cd-band-title{font-size:12.5px;font-weight:700;fill:#334155}
        .cd-rect{fill:#fff;stroke:#1e293b;stroke-width:1.5}
        .cd-box-ext .cd-rect{fill:#f8fafc;stroke:#94a3b8;stroke-dasharray:4 3}
        .cd-stereo{font-size:10.5px;fill:#64748b;font-weight:600}
        .cd-name{font-size:12.5px;font-weight:700;fill:#0f172a}
        .cd-name-abs{font-style:italic}
        .cd-box-ext .cd-name{fill:#475569;font-weight:600}
        .cd-sep{stroke:#cbd5e1;stroke-width:1}
        .cd-attr{font-size:11px;fill:#334155}
        .cd-state{font-size:10.5px;fill:#0f766e;font-weight:600}
        .cd-inh{fill:none;stroke:#334155;stroke-width:1.6}
        .cd-tri{fill:#fff;stroke:#334155;stroke-width:1.6}
        .cd-rel{fill:none;stroke:#1e293b;stroke-width:1.5}
        .cd-rel-dep{stroke:#475569}
        .cd-rel-cross{stroke:#64748b;stroke-opacity:.78}
        .cd-mk{fill:none;stroke:#1e293b;stroke-width:1.6}
        .cd-mk-cross{fill:none;stroke:#64748b;stroke-width:1.6}
        .cd-dia-comp{fill:#1e293b;stroke:#1e293b;stroke-width:1.2}
        .cd-dia-agg{fill:#fff;stroke:#1e293b;stroke-width:1.4}
        .toolbar-sep{display:inline-block;width:1px;height:18px;background:var(--line);margin:0 4px}
        .diagram-controls button.layout-btn.is-on{background:#fef9c3;border-color:#ca8a04;color:#854d0e;font-weight:700}
        .diagram-controls button.layout-save{background:var(--accent);border-color:var(--accent);color:#fff;font-weight:700}
        .diagram-controls button.layout-save:hover{background:#115e59;color:#fff}
        .is-layout-edit .cd-box[data-node-id]{cursor:move}
        .is-layout-edit .cd-box[data-node-id]:hover .cd-rect{stroke:var(--hi);stroke-width:2.2;fill:var(--hi-soft)}
        .is-layout-edit .cd-box.is-dragging-box .cd-rect{stroke:var(--hi);stroke-width:2.5;fill:var(--hi-soft)}
        /* Tabs & object list helpers */
        .tab-bar{display:flex;flex-wrap:wrap;gap:6px;margin:0 0 10px}
        .tab-btn{border:1px solid var(--line);background:#fff;color:var(--ink);border-radius:6px;padding:5px 12px;font-size:12.5px;font-weight:600;cursor:pointer}
        .tab-btn:hover{border-color:var(--accent);color:var(--accent)}
        .tab-btn.is-active{background:var(--accent);border-color:var(--accent);color:#fff}
        .obj-stereo{font-size:11px;color:var(--muted);font-weight:600}
        @media (max-width:860px){.app-shell{grid-template-columns:1fr}.sidebar{position:static;height:auto;border-right:none;border-bottom:1px solid var(--line)}.facts{grid-template-columns:1fr}.col-name{min-width:120px}}
        </style>
        </head>
        <body>
        <div class="banner-stack">
          <div id="error-banner" class="error-banner" hidden></div>
          <div id="warning-banner" class="warning-banner" hidden></div>
        </div>
        <div id="app" class="app-shell">{{{appHtml}}}</div>
        <div id="toast" class="toast" hidden></div>
        <script>
        (function(){
          function showToast(msg){
            var el = document.getElementById('toast');
            el.textContent = msg;
            el.hidden = false;
            clearTimeout(el._timer);
            el._timer = setTimeout(function(){ el.hidden = true; }, 2400);
          }

          function currentRoute(){
            var h = location.hash || '#/';
            return h.startsWith('#') ? h.slice(1) : '/';
          }

          function exitAllFullscreen(){
            document.querySelectorAll('.diagram-card.is-fullscreen').forEach(function(c){
              if (typeof c._exitFullscreen === 'function'){
                c._exitFullscreen();
              } else {
                c.classList.remove('is-fullscreen');
                var btn = c.querySelector('[data-action="fullscreen"]');
                if (btn) btn.textContent = '全画面';
              }
            });
            document.body.style.overflow = '';
          }

          function setTreeOpen(tree, open){
            if (!tree) return;
            tree.classList.toggle('is-open', open);
            var btn = tree.querySelector(':scope > .nav-row > [data-nav-toggle]');
            if (btn) btn.setAttribute('aria-expanded', open ? 'true' : 'false');
          }

          // 選んだ項目が見えるように外側の階層だけを開く。項目自身の下の階層は開閉ボタンでだけ開く
          function expandAncestors(el){
            var cur = el ? el.parentElement : null;
            while (cur){
              if (cur.matches && cur.matches('[data-nav-tree]')){
                var ownRow = cur.querySelector(':scope > .nav-row');
                if (!(ownRow && ownRow.contains(el))) setTreeOpen(cur, true);
              }
              cur = cur.parentElement;
            }
          }

          function applyRoute(preserveScroll){
            exitAllFullscreen();
            var route = currentRoute();
            var views = document.querySelectorAll('.view');
            var activeView = null;
            views.forEach(function(v){
              var active = v.getAttribute('data-route') === route;
              v.classList.toggle('is-active', active);
              if (active) activeView = v;
            });
            if (!activeView && views.length > 0){
              views[0].classList.add('is-active');
              activeView = views[0];
            }
            var targetRoute = activeView ? activeView.getAttribute('data-route') : '/';
            var activeLink = null;
            document.querySelectorAll('[data-nav-route]').forEach(function(a){
              if (a.getAttribute('data-nav-route') === targetRoute){
                activeLink = a;
              }
            });
            if (!activeLink && activeView){
              var fallbackRoute = activeView.getAttribute('data-parent-route');
              if (fallbackRoute){
                document.querySelectorAll('[data-nav-route]').forEach(function(a){
                  if (a.getAttribute('data-nav-route') === fallbackRoute){
                    activeLink = a;
                  }
                });
              }
            }
            document.querySelectorAll('[data-nav-route]').forEach(function(a){
              a.classList.toggle('is-active', a === activeLink);
            });
            if (activeLink){
              expandAncestors(activeLink);
            }
            if (!preserveScroll) window.scrollTo(0, 0);
          }

          function bindInteractions(root){
            root.querySelectorAll('[data-nav-toggle]').forEach(function(btn){
              btn.addEventListener('click', function(e){
                e.preventDefault();
                e.stopPropagation();
                var tree = btn.closest('[data-nav-tree]');
                if (!tree) return;
                setTreeOpen(tree, !tree.classList.contains('is-open'));
              });
            });

            // 表示中のページの項目をもう一度選ぶと、その下の階層を開閉する
            root.querySelectorAll('[data-nav-tree] > .nav-row > .nav-link').forEach(function(a){
              a.addEventListener('click', function(e){
                if (a.getAttribute('data-nav-route') !== currentRoute()) return;
                e.preventDefault();
                var tree = a.closest('[data-nav-tree]');
                setTreeOpen(tree, !tree.classList.contains('is-open'));
              });
            });

            var searchInput = root.querySelector('[data-nav-search]');
            if (searchInput){
              searchInput.addEventListener('input', function(){
                var q = searchInput.value.trim().toLowerCase();
                var nav = root.querySelector('[data-nav-list]');
                if (!nav) return;
                if (!q){
                  nav.querySelectorAll('[hidden]').forEach(function(el){ el.hidden = false; });
                  nav.querySelectorAll('.is-search-open').forEach(function(el){ el.classList.remove('is-search-open'); });
                  return;
                }
                nav.querySelectorAll('.nav-subheading').forEach(function(sh){ sh.hidden = true; });
                nav.querySelectorAll('.nav-row, .nav-item-scenario').forEach(function(el){
                  var link = el.matches('.nav-link') ? el : el.querySelector('.nav-link');
                  if (!link) return;
                  var match = link.textContent.toLowerCase().indexOf(q) !== -1;
                  el.hidden = !match;
                });
                var trees = Array.prototype.slice.call(nav.querySelectorAll('[data-nav-tree]')).reverse();
                trees.forEach(function(tree){
                  var ownRow = tree.querySelector(':scope > .nav-row');
                  var ownMatch = ownRow && !ownRow.hidden;
                  var branch = tree.querySelector(':scope > .nav-branch');
                  var childMatch = false;
                  if (branch){
                    branch.querySelectorAll('.nav-row, .nav-item-scenario').forEach(function(el){
                      if (!el.hidden) childMatch = true;
                    });
                  }
                  if (childMatch && ownRow) ownRow.hidden = false;
                  tree.hidden = !(ownMatch || childMatch);
                  tree.classList.toggle('is-search-open', childMatch);
                });
              });
            }

            root.querySelectorAll('[data-tab-group]').forEach(function(tg){
              var btns = tg.querySelectorAll('[data-tab-target]');
              var panels = tg.querySelectorAll('[data-tab-panel]');
              btns.forEach(function(btn){
                btn.addEventListener('click', function(){
                  var target = btn.getAttribute('data-tab-target');
                  btns.forEach(function(b){
                    var on = b === btn;
                    b.classList.toggle('is-active', on);
                    b.setAttribute('aria-selected', on ? 'true' : 'false');
                  });
                  panels.forEach(function(p){
                    var on = p.getAttribute('data-tab-panel') === target;
                    p.classList.toggle('is-active', on);
                    p.hidden = !on;
                  });
                });
              });
            });

            root.querySelectorAll('[data-nav]').forEach(function(el){
              function go(e){
                e.stopPropagation();
                exitAllFullscreen();
                location.hash = el.getAttribute('data-nav');
              }
              el.addEventListener('click', go);
              el.addEventListener('keydown', function(e){
                if (e.key === 'Enter' || e.key === ' '){ e.preventDefault(); go(e); }
              });
            });

            root.querySelectorAll('[data-diagram]').forEach(function(card){
              var vp = card.querySelector('[data-viewport]');
              var stage = card.querySelector('[data-stage]');
              var label = card.querySelector('[data-zoom-label]');
              var fsBtn = card.querySelector('[data-action="fullscreen"]');
              var scale = 1, tx = 0, ty = 0, dragging = false, sx = 0, sy = 0;

              function apply(){
                stage.style.transform = 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')';
                label.textContent = Math.round(scale * 100) + '%';
              }
              function zoomBy(factor, cx, cy){
                var next = Math.min(4, Math.max(0.3, scale * factor));
                var ratio = next / scale;
                tx = cx - (cx - tx) * ratio;
                ty = cy - (cy - ty) * ratio;
                scale = next;
                apply();
              }
              function reset(){ scale = 1; tx = 0; ty = 0; apply(); }
              card._getViewState = function(){ return { scale: scale, tx: tx, ty: ty }; };
              card._setViewState = function(st){
                if (!st) return;
                scale = Math.min(4, Math.max(0.3, Number(st.scale) || 1));
                tx = Number(st.tx) || 0;
                ty = Number(st.ty) || 0;
                apply();
              };
              function toggleFs(force){
                var active = typeof force === 'boolean' ? force : !card.classList.contains('is-fullscreen');
                card.classList.toggle('is-fullscreen', active);
                fsBtn.textContent = active ? '通常表示' : '全画面';
                document.body.style.overflow = active ? 'hidden' : '';
                if (!active) reset();
              }
              card._exitFullscreen = function(){ toggleFs(false); };

              card.querySelector('[data-action="zoom-in"]').addEventListener('click', function(){
                var r = vp.getBoundingClientRect(); zoomBy(1.25, r.width / 2, r.height / 2);
              });
              card.querySelector('[data-action="zoom-out"]').addEventListener('click', function(){
                var r = vp.getBoundingClientRect(); zoomBy(0.8, r.width / 2, r.height / 2);
              });
              card.querySelector('[data-action="reset"]').addEventListener('click', reset);
              fsBtn.addEventListener('click', function(){ toggleFs(); });

              vp.addEventListener('wheel', function(e){
                if (!card.classList.contains('is-fullscreen') && !e.ctrlKey) return;
                e.preventDefault();
                var r = vp.getBoundingClientRect();
                zoomBy(e.deltaY < 0 ? 1.15 : 0.87, e.clientX - r.left, e.clientY - r.top);
              }, { passive: false });

              vp.addEventListener('pointerdown', function(e){
                if (e.button !== 0) return;
                if (e.target.closest('[data-nav]')) return;
                if (card.classList.contains('is-layout-edit') && e.target.closest('.cd-box[data-node-id]')) return;
                dragging = true; sx = e.clientX - tx; sy = e.clientY - ty;
                vp.classList.add('is-dragging');
                vp.setPointerCapture(e.pointerId);
              });
              vp.addEventListener('pointermove', function(e){
                if (!dragging) return;
                tx = e.clientX - sx; ty = e.clientY - sy; apply();
              });
              vp.addEventListener('pointerup', function(){ dragging = false; vp.classList.remove('is-dragging'); });
              vp.addEventListener('pointercancel', function(){ dragging = false; vp.classList.remove('is-dragging'); });
            });

            bindDevEditing(root);
          }

          {{{devScript}}}

          document.addEventListener('keydown', function(e){
            if (e.key === 'Escape'){
              exitAllFullscreen();
            }
          });

          window.addEventListener('hashchange', function(){ applyRoute(false); });
          bindInteractions(document.getElementById('app'));
          applyRoute(false);
        })();
        </script>
        </body>
        </html>
        """;
    }
}
