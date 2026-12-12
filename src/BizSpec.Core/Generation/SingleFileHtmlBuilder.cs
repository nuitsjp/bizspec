using System.Reflection;
using System.Text;
using System.Text.Json;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

/// <summary>
/// 全仕様書と BPMN/UML 図を 1 つの自己完結 HTML にまとめるビルダー。
/// 配布モード（export）と開発モード（serve）の双方で同じ描画エンジンを共有する。
/// </summary>
public sealed partial class SingleFileHtmlBuilder
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions CamelJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly string ViewerCss = LoadAsset("spec-viewer.css");
    private static readonly string DevCss = LoadAsset("spec-dev.css");
    private static readonly string ViewerJs = LoadAsset("spec-viewer.js");
    private static readonly string DevJs = LoadAsset("spec-dev.js");
    private static readonly string SharedMarkerDefsHtml = BuildSharedMarkerDefsHtml();

    private readonly BpmnSvgRenderer _bpmn = new();
    private readonly ActivitySvgRenderer _activity = new();
    private readonly StateMachineSvgRenderer _stateMachine = new();
    private readonly UseCaseDiagramSvgRenderer _useCaseDiagram = new();
    private readonly ClassDiagramSvgRenderer _classDiagram = new();

    private sealed class HtmlRenderContext
    {
        public required BizSpecModel Model { get; init; }
        public required ModelAnalysisContext Analysis { get; init; }
        public required bool IsDevMode { get; init; }
        public required IReadOnlyList<SystemDefinition> OrderedSystems { get; init; }
        public required Dictionary<string, SystemDefinition> SystemsById { get; init; }
        public required IReadOnlyList<BusinessUseCase> OrderedBucs { get; init; }
        public required IReadOnlyList<string> OrderedGroups { get; init; }
        public required Dictionary<string, List<BusinessObject>> ObjectsByGroup { get; init; }
        public required HashSet<string> ObjectsWithNeighbors { get; init; }
        public required Dictionary<string, List<(string? Attribute, string Html)>> ScreenItemRefs { get; init; }
        public required Dictionary<string, List<BusinessUseCase>> BucsByTaskId { get; init; }
        public InputValidationCoverageReport? InputCoverage { get; init; }
        public required DecisionRuleCoverageReport DecisionRuleCoverage { get; init; }
        public Dictionary<(string Parent, string Transitions), int> ScenarioDiagrams { get; } = [];
        public Dictionary<UserInterface, UiPageIndex> UiIndices { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private sealed class UiPageIndex
    {
        public required Dictionary<string, Screen> ScreensById { get; init; }
        public required Dictionary<string, ScreenSpec> SpecsById { get; init; }
        public required Dictionary<string, Dictionary<string, List<string>>> PassingByScreen { get; init; }
        public required Dictionary<string, Dictionary<(string Item, string Validation), List<string>>> ConfirmationsByScreen { get; init; }
        public required List<InputValidationEntry> CoverageEntries { get; init; }
    }

    public void ExportToFile(BizSpecModel model, string outputFilePath) =>
        ExportToFile(model, outputFilePath, analysis: null);

    internal void ExportToFile(BizSpecModel model, string outputFilePath, ModelAnalysisContext? analysis)
    {
        var fullPath = Path.GetFullPath(outputFilePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var html = BuildDocument(model, isDevMode: false, analysis: analysis);
        var normalized = html.Contains('\r') ? html.Replace("\r\n", "\n") : html;
        File.WriteAllText(fullPath, normalized, Utf8NoBom);
    }

    public string BuildDocument(BizSpecModel model, bool isDevMode) =>
        BuildDocument(model, isDevMode, analysis: null, diagnostics: null);

    internal string BuildDocument(
        BizSpecModel model,
        bool isDevMode,
        ModelAnalysisContext? analysis = null,
        ValidationResult? diagnostics = null)
    {
        var appHtml = BuildAppMarkup(model, isDevMode, analysis);
        return WrapShell(model.Manifest.Name, appHtml, isDevMode, diagnostics, model);
    }

    public string BuildAppMarkup(BizSpecModel model, bool isDevMode) =>
        BuildAppMarkup(model, isDevMode, analysis: null);

    internal string BuildAppMarkup(BizSpecModel model, bool isDevMode, ModelAnalysisContext? analysis = null)
    {
        var ctx = BuildRenderContext(model, isDevMode, analysis);
        var sb = new StringBuilder(65536);

        if (isDevMode)
        {
            sb.Append($"<span hidden data-file-versions=\"{SvgHelper.Esc(JsonSerializer.Serialize(model.FileVersions))}\"></span>");
        }
        sb.Append(RenderSidebar(ctx));
        sb.Append("<main class=\"content-area\" tabindex=\"-1\">");

        // 1. Business overview (top page)
        sb.Append("<article class=\"view\" data-route=\"/\">");
        sb.Append(RenderBusinessOverview(ctx));
        sb.Append("</article>");

        // 1. Business -> Business objects (UML class diagram & table) + one page per object
        sb.Append("<article class=\"view\" data-route=\"/business/objects\">");
        sb.Append(RenderBusinessObjects(ctx));
        sb.Append("</article>");
        foreach (var obj in model.Objects)
        {
            sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(ObjectRoute(obj.Id))}\" data-parent-route=\"/business/objects\">");
            sb.Append(RenderBusinessObjectPage(ctx, obj));
            sb.Append("</article>");
        }

        // 1. Business -> Business use cases + dedicated scenario pages
        foreach (var buc in ctx.OrderedBucs)
        {
            var bucRoute = $"/business/use-cases/{buc.Id}";
            var (coverage, coveredSet) = ctx.Analysis.GetBusinessCoverage(buc);
            var preparedBpmn = _bpmn.Prepare(model, buc, coveredSet, ctx.Analysis);
            var nodesById = ctx.Analysis.GetBusinessGraph(buc).Nodes;

            sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(bucRoute)}\">");
            sb.Append(RenderBusinessUseCase(ctx, buc, coverage, preparedBpmn, nodesById));
            sb.Append("</article>");

            for (var i = 0; i < buc.Scenarios.Count; i++)
            {
                var sc = buc.Scenarios[i];
                var scRoute = $"{bucRoute}/scenarios/{sc.Id}";
                sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(scRoute)}\" data-parent-route=\"{SvgHelper.Esc(bucRoute)}\">");
                sb.Append(RenderBusinessScenarioPage(ctx, buc, i, preparedBpmn, nodesById));
                sb.Append("</article>");
            }
        }

        // 1. Business -> Manual task independent process pages (ADR-26, ADR-69)
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.Kind != "manual" || task.Process is null) continue;
            var taskRoute = $"/business/tasks/{task.Id}";
            var (coverage, coveredSet) = ctx.Analysis.GetManualProcessCoverage(task);
            var preparedBpmn = _bpmn.PrepareManualProcess(model, task, coveredSet, ctx.Analysis);
            sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(taskRoute)}\" data-parent-route=\"/\">");
            sb.Append(RenderManualTaskProcessPage(ctx, task, coverage, preparedBpmn));
            sb.Append("</article>");
        }

        foreach (var definitions in model.BpmnModels)
        {
            sb.Append($"<article class=\"view\" data-route=\"/business/bpmn/{SvgHelper.Esc(definitions.Id)}\" data-parent-route=\"/\">");
            sb.Append(RenderBpmnPage(ctx.Analysis.GetBpmnDocument(definitions)));
            sb.Append("</article>");
        }

        // 2. Systems overview + each system
        if (ctx.OrderedSystems.Count > 0)
        {
            sb.Append("<article class=\"view\" data-route=\"/systems\">");
            sb.Append(RenderSystemsOverview(ctx));
            sb.Append("</article>");

            foreach (var sys in ctx.OrderedSystems)
            {
                var sysRoute = $"/systems/{sys.Id}";

                sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(sysRoute)}\">");
                sb.Append(RenderSystemOverview(ctx, sys));
                sb.Append("</article>");

                foreach (var ui in sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
                {
                    var uiIndex = BuildUiPageIndex(ctx, sys, ui);
                    ctx.UiIndices[ui] = uiIndex;

                    sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(sysRoute)}/ui/{SvgHelper.Esc(ui.Id)}\">");
                    sb.Append(RenderUserInterface(ctx, sys, ui, uiIndex));
                    sb.Append("</article>");

                    var uiRoute = $"{sysRoute}/ui/{ui.Id}";
                    foreach (var screen in ui.Screens)
                    {
                        sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(ScreenRoute(sys, ui, screen.Id))}\" data-parent-route=\"{SvgHelper.Esc(uiRoute)}\">");
                        sb.Append(RenderScreenSpecPage(ctx, sys, ui, screen, uiIndex));
                        sb.Append("</article>");
                    }
                }

                foreach (var suc in sys.SystemUseCases.OrderBy(s => s.Id, StringComparer.Ordinal))
                {
                    var sucRoute = $"{sysRoute}/use-cases/{suc.Id}";
                    var (coverage, coveredSet) = ctx.Analysis.GetSystemCoverage(sys, suc);
                    var targetUi = ctx.Analysis.ResolveUi(sys, suc);
                    ActivitySvgRenderer.PreparedLayout? preparedActivity = suc.Kind == "service"
                        ? _activity.Prepare(model, suc, coveredSet, ctx.Analysis)
                        : null;
                    StateMachineSvgRenderer.PreparedLayout? preparedStm = targetUi is not null
                        ? _stateMachine.Prepare(targetUi, isScoped: true, entryTransitionId: suc.Entry)
                        : null;
                    HashSet<string>? scopeSet = targetUi is not null
                        ? suc.Scope.ToHashSet(StringComparer.Ordinal)
                        : null;

                    sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(sucRoute)}\">");
                    sb.Append(RenderSystemUseCase(ctx, sys, suc, coverage, coveredSet, targetUi, scopeSet, preparedActivity, preparedStm));
                    sb.Append("</article>");

                    for (var i = 0; i < suc.Scenarios.Count; i++)
                    {
                        var sc = suc.Scenarios[i];
                        var scRoute = $"{sucRoute}/scenarios/{sc.Id}";
                        sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(scRoute)}\" data-parent-route=\"{SvgHelper.Esc(sucRoute)}\">");
                        sb.Append(RenderSystemScenarioPage(ctx, sys, suc, i, coveredSet, targetUi, scopeSet, preparedActivity, preparedStm));
                        sb.Append("</article>");
                    }
                }
            }
        }

        // 3. Tests (overview + business use case tests + system use case tests) (ADR-63)
        sb.Append("<article class=\"view\" data-route=\"/tests\">");
        sb.Append(RenderTestsOverview(ctx));
        sb.Append("</article>");
        foreach (var suite in ctx.Analysis.Tests.Suites)
        {
            sb.Append($"<article class=\"view\" data-route=\"{SvgHelper.Esc(suite.Route)}\" data-parent-route=\"/tests\">");
            sb.Append(RenderTestSuite(ctx, suite));
            sb.Append("</article>");
        }

        sb.Append("</main>");
        return sb.ToString();
    }

    private static HtmlRenderContext BuildRenderContext(BizSpecModel model, bool isDevMode, ModelAnalysisContext? analysis)
    {
        if (analysis is null)
        {
            var validation = new ModelValidator().Validate(model);
            if (!validation.IsValid)
                throw new ArgumentException(string.Join(Environment.NewLine, validation.Errors), nameof(model));
            analysis = validation.Analysis!;
        }
        var orderedSystems = model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var orderedBucs = model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal).ToList();

        // グループ順とグループ別一覧を 1 パスで構築
        var orderedGroups = new List<string>();
        var objectsByGroup = new Dictionary<string, List<BusinessObject>>(StringComparer.Ordinal);
        foreach (var obj in model.Objects)
        {
            var g = ClassDiagramSvgRenderer.GroupOf(obj);
            if (!objectsByGroup.TryGetValue(g, out var list))
            {
                orderedGroups.Add(g);
                list = [];
                objectsByGroup[g] = list;
            }
            list.Add(obj);
        }

        // 継承・関連で他オブジェクトとつながるオブジェクト集合を O(N + R) で事前計算
        var objectsWithNeighbors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var obj in model.Objects)
        {
            if (!string.IsNullOrEmpty(obj.Extends) && !string.Equals(obj.Extends, obj.Id, StringComparison.Ordinal)
                && analysis.ObjectsById.ContainsKey(obj.Extends))
            {
                objectsWithNeighbors.Add(obj.Id);
                objectsWithNeighbors.Add(obj.Extends);
            }
            foreach (var rel in obj.Relations)
            {
                if (!string.Equals(rel.To, obj.Id, StringComparison.Ordinal) && analysis.ObjectsById.ContainsKey(rel.To))
                {
                    objectsWithNeighbors.Add(obj.Id);
                    objectsWithNeighbors.Add(rel.To);
                }
            }
        }

        // 作業 ID → 参照元ビジネスユースケース一覧（ID 昇順）
        var bucsByTaskId = new Dictionary<string, List<BusinessUseCase>>(StringComparer.Ordinal);
        foreach (var buc in orderedBucs)
        {
            var seenTasks = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in buc.Nodes)
            {
                if (n.Kind != "task" || n.Task is null || !seenTasks.Add(n.Task)) continue;
                if (!bucsByTaskId.TryGetValue(n.Task, out var list))
                {
                    list = [];
                    bucsByTaskId[n.Task] = list;
                }
                list.Add(buc);
            }
        }

        var screenItemRefs = ScreenItemRefsByObject(orderedSystems, analysis.ObjectsById);
        var inputCoverage = orderedSystems.Count > 0 ? analysis.GetInputValidationCoverage() : null;
        var decisionRuleCoverage = analysis.GetDecisionRuleCoverage();

        return new HtmlRenderContext
        {
            Model = model,
            Analysis = analysis,
            IsDevMode = isDevMode,
            OrderedSystems = orderedSystems,
            SystemsById = orderedSystems.ToFirstById(s => s.Id),
            OrderedBucs = orderedBucs,
            OrderedGroups = orderedGroups,
            ObjectsByGroup = objectsByGroup,
            ObjectsWithNeighbors = objectsWithNeighbors,
            ScreenItemRefs = screenItemRefs,
            BucsByTaskId = bucsByTaskId,
            InputCoverage = inputCoverage,
            DecisionRuleCoverage = decisionRuleCoverage,
        };
    }

    private static string RenderSidebar(HtmlRenderContext ctx)
    {
        var model = ctx.Model;
        var isDevMode = ctx.IsDevMode;
        var sb = new StringBuilder(4096);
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
            sb.Append("<a class=\"export-btn\" href=\"/api/export-tests\" download>テストCSVを書き出す</a>");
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
            foreach (var g in ctx.OrderedGroups)
            {
                if (!ctx.ObjectsByGroup.TryGetValue(g, out var groupObjs)) continue;
                foreach (var obj in groupObjs)
                {
                    var objRoute = ObjectRoute(obj.Id);
                    sb.Append($"<a class=\"nav-link nav-item-scenario\" data-nav-route=\"{SvgHelper.Esc(objRoute)}\" href=\"#{SvgHelper.Esc(objRoute)}\">{SvgHelper.Esc(obj.Name)}</a>");
                }
            }
            sb.Append("</div></div>");
        }
        else
        {
            sb.Append("<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-item-l1\" data-nav-route=\"/business/objects\" href=\"#/business/objects\">ビジネスオブジェクト</a></div>");
        }
        foreach (var buc in ctx.OrderedBucs)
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
        foreach (var definitions in model.BpmnModels)
        {
            var route = $"/business/bpmn/{SvgHelper.Esc(definitions.Id)}";
            var name = definitions.Name.Length > 0 ? definitions.Name : definitions.Id;
            sb.Append($"<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-item-l1\" data-nav-route=\"{route}\" href=\"#{route}\">{SvgHelper.Esc(name)}（BPMN）</a></div>");
        }
        sb.Append("</div></div>");

        // 2. Systems (level 1: open by default -> shows level 2 systems; level 2 systems collapsed by default)
        if (ctx.OrderedSystems.Count > 0)
        {
            sb.Append("<div class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"systems\">");
            sb.Append("<div class=\"nav-row\">");
            sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"true\" aria-label=\"システム を開閉\">{toggleChevron}</button>");
            sb.Append("<a class=\"nav-link nav-chapter\" data-nav-route=\"/systems\" href=\"#/systems\">システム</a>");
            sb.Append("</div>");
            sb.Append("<div class=\"nav-children nav-branch\">");
            foreach (var sys in ctx.OrderedSystems)
            {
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

        // 3. Tests (ADR-63)
        sb.Append("<div class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"tests\">");
        sb.Append("<div class=\"nav-row\">");
        sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"true\" aria-label=\"テスト を開閉\">{toggleChevron}</button>");
        sb.Append("<a class=\"nav-link nav-chapter\" data-nav-route=\"/tests\" href=\"#/tests\">テスト</a>");
        sb.Append("</div>");
        sb.Append("<div class=\"nav-children nav-branch\">");
        foreach (var section in ctx.Analysis.Tests.Suites.GroupBy(s => s.Heading))
        {
            sb.Append($"<div class=\"nav-subheading\">{SvgHelper.Esc(section.Key)}</div>");
            foreach (var suite in section)
            {
                var route = SvgHelper.Esc(suite.Route);
                var label = suite is SystemTests && ctx.OrderedSystems.Count > 1 ? $"{suite.Target}：{suite.Name}" : suite.Name;
                sb.Append($"<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-item-l1\" data-nav-route=\"{route}\" href=\"#{route}\">{SvgHelper.Esc(label)}</a></div>");
            }
        }
        sb.Append("</div></div>");

        sb.Append("</nav></aside>");
        return sb.ToString();
    }

    internal sealed record UiDiagnosticDto(
        string FilePath,
        string Element,
        string Message,
        string? Route,
        string? Label,
        string? Anchor);

    internal static UiDiagnosticDto ProjectDiagnosticForUi(Diagnostic d, BizSpecModel? model)
    {
        var route = d.TargetRoute;
        var label = d.TargetLabel;
        if (string.IsNullOrEmpty(route))
        {
            (route, label) = ResolveRouteFromFilePath(d.FilePath, model);
        }
        return new UiDiagnosticDto(
            d.FilePath,
            d.Element,
            d.DisplayMessage,
            route,
            string.IsNullOrWhiteSpace(label) ? null : label,
            string.IsNullOrWhiteSpace(d.TargetAnchor) ? null : d.TargetAnchor);
    }

    private static (string? Route, string? Label) ResolveRouteFromFilePath(string? filePath, BizSpecModel? model)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return (null, null);
        var normalized = filePath.Replace('\\', '/');
        if (normalized is "bizspec.yaml" or "business/actors.yaml" or "layouts/bpmn.yaml")
        {
            return ("/", "ビジネス");
        }
        if (normalized == "business/objects.yaml")
        {
            return ("/business/objects", "ビジネスオブジェクト");
        }
        if (normalized == "layouts/class-diagram.yaml")
        {
            return ("/business/objects", "ビジネスオブジェクト（クラス図）");
        }
        if (model is null) return (null, null);

        foreach (var definitions in model.BpmnModels)
        {
            if (normalized == $"business/bpmn/{definitions.Id}.yaml")
                return ($"/business/bpmn/{definitions.Id}", $"BPMN「{definitions.Name}」");
        }
        foreach (var t in model.Tasks)
        {
            if (string.Equals(t.SourceFile, normalized, StringComparison.Ordinal))
                return ("/", $"ビジネス（作業「{t.Name}」）");
        }
        foreach (var b in model.BusinessUseCases)
        {
            if (string.Equals(b.SourceFile, normalized, StringComparison.Ordinal))
                return ($"/business/use-cases/{b.Id}", $"ビジネスユースケース「{b.Name}」");
        }
        foreach (var sys in model.Systems)
        {
            if (string.Equals(sys.SourceFile, normalized, StringComparison.Ordinal))
                return ($"/systems/{sys.Id}", $"システム「{sys.Name}」");
            foreach (var ui in sys.UserInterfaces)
            {
                if (string.Equals(ui.SourceFile, normalized, StringComparison.Ordinal))
                    return ($"/systems/{sys.Id}/ui/{ui.Id}", $"画面遷移「{ui.Name}」");
                var screensById = ui.Screens.ToFirstById(s => s.Id);
                foreach (var spec in ui.ScreenSpecs)
                {
                    if (string.Equals(spec.SourceFile, normalized, StringComparison.Ordinal))
                    {
                        var scName = screensById.TryGetValue(spec.Id, out var sc) ? sc.Name : spec.Id;
                        return ($"/systems/{sys.Id}/ui/{ui.Id}/screens/{spec.Id}", $"画面仕様「{scName}」");
                    }
                }
            }
            foreach (var suc in sys.SystemUseCases)
            {
                if (string.Equals(suc.SourceFile, normalized, StringComparison.Ordinal))
                    return ($"/systems/{sys.Id}/use-cases/{suc.Id}", $"システムユースケース「{suc.Name}」");
            }
        }
        return (null, null);
    }

    private static string WrapShell(string title, string appHtml, bool isDevMode, ValidationResult? diagnostics, BizSpecModel? model = null)
    {
        var sb = new StringBuilder(appHtml.Length + ViewerCss.Length + ViewerJs.Length + (isDevMode ? DevCss.Length + DevJs.Length : 0) + 1024);
        sb.Append("<!doctype html>\n<html lang=\"ja\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>");
        sb.Append(SvgHelper.Esc(title));
        sb.Append(" — bizspec</title>\n<style>\n");
        sb.Append(ViewerCss);
        if (isDevMode)
        {
            sb.Append(DevCss);
        }
        sb.Append("</style>\n</head>\n<body>\n");
        sb.Append(SharedMarkerDefsHtml);
        sb.Append('\n');
        if (isDevMode)
        {
            sb.Append("<div class=\"banner-stack\">\n  <div id=\"error-banner\" class=\"error-banner\" role=\"alert\" hidden></div>\n  <div id=\"warning-banner\" class=\"warning-banner\" role=\"status\" hidden></div>\n  <div id=\"info-banner\" class=\"info-banner\" aria-live=\"polite\" hidden></div>\n</div>\n");
            if (diagnostics is not null && (diagnostics.Errors.Count > 0 || diagnostics.Warnings.Count > 0 || diagnostics.Infos.Count > 0))
            {
                var diagModel = diagnostics.Model ?? model;
                var diagJson = JsonSerializer.Serialize(new
                {
                    errors = diagnostics.Errors.Select(e => ProjectDiagnosticForUi(e, diagModel)),
                    warnings = diagnostics.Warnings.Select(w => ProjectDiagnosticForUi(w, diagModel)),
                    infos = diagnostics.Infos.Select(i => ProjectDiagnosticForUi(i, diagModel)),
                }, CamelJsonOptions);
                sb.Append($"<span hidden data-initial-diagnostics=\"{SvgHelper.Esc(diagJson)}\"></span>\n");
            }
        }
        sb.Append("<div id=\"app\" class=\"app-shell\">");
        sb.Append(appHtml);
        sb.Append("</div>\n");
        if (isDevMode)
        {
            sb.Append("<div id=\"toast\" class=\"toast\" role=\"status\" aria-live=\"polite\" hidden></div>\n");
        }
        sb.Append("<script>\n(function(){\n");
        sb.Append(ViewerJs);
        sb.Append('\n');
        sb.Append(isDevMode ? DevJs : "function bindDevEditing(){}\n");
        sb.Append("\ndocument.addEventListener('keydown', function(e){\n  if (e.key === 'Escape'){ exitAllFullscreen(); }\n});\nwindow.addEventListener('hashchange', function(){ applyRoute(false); });\nbindInteractions(appRoot);\napplyRoute(false);\n})();\n</script>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static string BuildSharedMarkerDefsHtml()
    {
        var sb = new StringBuilder(1024);
        SvgHelper.AppendSharedMarkerDefs(sb);
        return sb.ToString();
    }

    private static string LoadAsset(string fileName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = $"BizSpec.Core.Generation.Assets.{fileName}";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"埋め込みリソース '{resourceName}' が見つかりません。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }
}
