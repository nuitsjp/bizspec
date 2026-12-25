using System.Reflection;
using System.Text;
using System.Text.Json;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using BizSpec.Uml;

namespace BizSpec.Document;

/// <summary>
/// 全仕様書と BPMN/UML 図を 1 つの自己完結 HTML にまとめるビルダー。Web に置く場合は、画像と動画だけを別ファイルにする。
/// 配布モード（export）と開発モード（serve）の双方で同じ描画エンジンを共有する。
/// </summary>
public sealed partial class SingleFileHtmlBuilder(bool primePaths = false, string? testPage = null)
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
        public required UmlClassDiagram ClassDiagram { get; init; }
        public required ModelAnalysisContext Analysis { get; init; }
        public Dictionary<string, string> Evidence { get; } = [];
        public TestVerificationReport? Results { get; init; }
        public required Dictionary<string, Execution> Executions { get; init; }
        public ModelChanges? Changes { get; init; }
        public PathEvaluation? Paths { get; init; }
        public required bool IsDevMode { get; init; }
        public required string? TestPage { get; init; }
        /// <summary>画像と動画を別ファイルに保存し、HTML からの相対パスを返す。null なら HTML に埋め込む。</summary>
        public Func<string, byte[], string>? SaveMedia { get; init; }
        public required IReadOnlyList<SystemDefinition> OrderedSystems { get; init; }
        public required Dictionary<string, SystemDefinition> SystemsById { get; init; }
        public required IReadOnlyList<BusinessUseCase> OrderedBucs { get; init; }
        public required IReadOnlyList<string> OrderedGroups { get; init; }
        public required Dictionary<string, List<BusinessObject>> ObjectsByGroup { get; init; }
        public required HashSet<string> ObjectsWithNeighbors { get; init; }
        public required ObjectUsageIndex ObjectUsages { get; init; }
        public Dictionary<string, List<(string? Attribute, string Html)>> ScreenItemRefs { get; } = new(StringComparer.Ordinal);
        public required Dictionary<string, List<BusinessUseCase>> BucsByTaskId { get; init; }
        public InputValidationCoverageReport? InputCoverage { get; init; }
        public required DecisionRuleCoverageReport DecisionRuleCoverage { get; init; }
        public Dictionary<(string Parent, string Transitions), string> ScenarioDiagrams { get; } = [];
        public Dictionary<(string Parent, string Transitions), string> BusinessStepTables { get; } = [];
        public Dictionary<UserInterface, UiPageIndex> UiIndices { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private sealed class UiPageIndex
    {
        public required Dictionary<string, Screen> ScreensById { get; init; }
        public required Dictionary<string, ScreenSpec> SpecsById { get; init; }
        public required Dictionary<string, Dictionary<string, List<string>>> PassingByScreen { get; init; }
        public required Dictionary<string, Dictionary<(string Item, string Validation), List<string>>> ConfirmationsByScreen { get; init; }
        public required Dictionary<(string Screen, string Item), List<string>> TestCasesByItem { get; init; }
        public required List<InputValidationEntry> CoverageEntries { get; init; }
    }

    public void ExportToFile(BizSpecModel model, string outputFilePath) =>
        ExportToFile(model, outputFilePath, analysis: null);

    internal void ExportToFile(BizSpecModel model, string outputFilePath, ModelAnalysisContext? analysis,
        TestVerificationReport? results = null, ModelAnalysisContext? baseline = null, Func<string, byte[], string>? saveMedia = null)
    {
        var fullPath = Path.GetFullPath(outputFilePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var parts = ExportParts(model, analysis, results, baseline, saveMedia);
        using var writer = new StreamWriter(fullPath, append: false, Utf8NoBom, bufferSize: 16 * 1024);
        foreach (var part in parts) writer.Write(part);
    }

    internal IEnumerable<string> ExportParts(BizSpecModel model, ModelAnalysisContext? analysis,
        TestVerificationReport? results = null, ModelAnalysisContext? baseline = null, Func<string, byte[], string>? saveMedia = null)
    {
        // 検証とページ生成をファイルの作成前に済ませ、タグの境界で区切って出力する。
        var pages = BuildPages(model, isDevMode: false, analysis, results, baseline, saveMedia: saveMedia);
        return WrapShell(model.Manifest.Name, pages, false, null).Select(part => part.Replace("\r\n", "\n"));
    }

    public string BuildDocument(BizSpecModel model, bool isDevMode) =>
        BuildDocument(model, isDevMode, analysis: null, diagnostics: null);

    internal string BuildDocument(
        BizSpecModel model,
        bool isDevMode,
        ModelAnalysisContext? analysis = null,
        ValidationResult? diagnostics = null,
        TestVerificationReport? results = null,
        ModelAnalysisContext? baseline = null)
    {
        var pages = BuildPages(model, isDevMode, analysis, results, baseline);
        return string.Concat(WrapShell(model.Manifest.Name, pages, isDevMode, diagnostics, model));
    }

    public string BuildAppMarkup(BizSpecModel model, bool isDevMode) =>
        BuildPages(model, isDevMode).Markup();

    internal ViewerDocument BuildPages(BizSpecModel model, bool isDevMode, ModelAnalysisContext? analysis = null,
        TestVerificationReport? results = null, ModelAnalysisContext? baseline = null, ViewerDocument? previous = null,
        Func<string, byte[], string>? saveMedia = null)
    {
        var ctx = BuildRenderContext(model, isDevMode, analysis, results, baseline, saveMedia);
        var document = new ViewerDocument(RenderSidebar(ctx), RenderToolbar(isDevMode), isDevMode ? model.FileVersions : null);
        document.Add("/", RenderDashboard(ctx));
        document.Add("/business", RenderBusinessOverview(ctx));
        document.Add("/review", RenderReview(ctx));

        // 1. Business -> Business objects (UML class diagram & table) + one page per object
        document.Add("/business/objects", RenderBusinessObjects(ctx));
        foreach (var obj in model.Objects)
        {
            document.Add(ObjectRoute(obj.Id), RenderBusinessObjectPage(ctx, obj), "/business/objects");
        }

        // 業務の概要には複数の業務にまたがる判断規則の確認状況がある。個別のシナリオとテストだけを一緒に再利用する。
        var unchanged = ctx.OrderedBucs.Count > 1 && ctx.Analysis.Concrete is { HasDefinitions: false, Report: null }
            ? previous?.UnchangedBusinessIds(model) : null;
        foreach (var buc in ctx.OrderedBucs)
        {
            var bucRoute = $"/business/use-cases/{buc.Id}";
            var (coverage, coveredSet) = ctx.Analysis.GetBusinessCoverage(buc);
            var preparedBpmn = _bpmn.Prepare(model, buc, coveredSet, ctx.Analysis);
            var nodesById = ctx.Analysis.GetBusinessGraph(buc).Nodes;

            document.Add(bucRoute, RenderBusinessUseCase(ctx, buc, coverage, preparedBpmn, nodesById));

            var reuse = unchanged?.Contains(buc.Id) == true;
            for (var i = 0; i < buc.Scenarios.Count; i++)
            {
                var sc = buc.Scenarios[i];
                var scRoute = $"{bucRoute}/scenarios/{sc.Id}";
                if (reuse)
                    document.CopyPage(previous!, scRoute);
                else
                    document.Add(scRoute, RenderBusinessScenarioPage(ctx, buc, i, preparedBpmn, nodesById), bucRoute);
            }
        }

        // 1. Business -> Manual task independent process pages (ADR-26, ADR-69)
        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.Kind != "manual" || task.Process is null) continue;
            var taskRoute = $"/business/tasks/{task.Id}";
            var (coverage, coveredSet) = ctx.Analysis.GetManualProcessCoverage(task);
            var preparedBpmn = _bpmn.PrepareManualProcess(model, task, coveredSet, ctx.Analysis);
            document.Add(taskRoute, RenderManualTaskProcessPage(ctx, task, coverage, preparedBpmn), "/business");
        }

        foreach (var definitions in model.BpmnModels)
        {
            document.Add($"/business/bpmn/{definitions.Id}", RenderBpmnPage(ctx.Analysis.GetBpmnDocument(definitions)), "/business");
        }

        // 2. Systems overview + each system
        if (ctx.OrderedSystems.Count > 0)
        {
            document.Add("/systems", RenderSystemsOverview(ctx));

            foreach (var sys in ctx.OrderedSystems)
            {
                var sysRoute = $"/systems/{sys.Id}";

                document.Add(sysRoute, RenderSystemOverview(ctx, sys));

                foreach (var ui in sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
                {
                    var uiIndex = ctx.UiIndices[ui];

                    document.Add($"{sysRoute}/ui/{ui.Id}", RenderUserInterface(ctx, sys, ui, uiIndex), sysRoute);

                    var uiRoute = $"{sysRoute}/ui/{ui.Id}";
                    foreach (var screen in ui.Screens)
                    {
                        document.Add(ScreenRoute(sys, ui, screen.Id), RenderScreenSpecPage(ctx, sys, ui, screen, uiIndex), uiRoute);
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

                    document.Add(sucRoute, RenderSystemUseCase(ctx, sys, suc, coverage, coveredSet, targetUi, scopeSet, preparedActivity, preparedStm));

                    for (var i = 0; i < suc.Scenarios.Count; i++)
                    {
                        var sc = suc.Scenarios[i];
                        var scRoute = $"{sucRoute}/scenarios/{sc.Id}";
                        document.Add(scRoute, RenderSystemScenarioPage(ctx, sys, suc, i, coveredSet, targetUi, scopeSet, preparedActivity, preparedStm), sucRoute);
                    }
                }
            }
        }

        // 3. Tests (overview + business use case tests + system use case tests) (ADR-63)
        document.Add("/tests", RenderTestsOverview(ctx));
        foreach (var suite in ctx.Analysis.Tests.Suites)
        {
            if (suite is BusinessTests business && unchanged?.Contains(business.UseCase.Id) == true)
            {
                document.CopyPage(previous!, suite.Route);
                continue;
            }
            var (header, cases) = RenderTestSuite(ctx, suite);
            document.Add(suite.Route, header, "/tests", cases);
        }

        document.Evidence = [.. ctx.Evidence.Select(file => EmbedEvidence(ctx, file.Key, file.Value))];
        return document;
    }

    private HtmlRenderContext BuildRenderContext(BizSpecModel model, bool isDevMode, ModelAnalysisContext? analysis,
        TestVerificationReport? results, ModelAnalysisContext? baseline, Func<string, byte[], string>? saveMedia)
    {
        if (analysis is null)
        {
            var validation = new ModelValidator().Validate(model);
            if (!validation.IsValid)
                throw new ArgumentException(string.Join(Environment.NewLine, validation.Errors), nameof(model));
            analysis = validation.Analysis!;
        }
        analysis.Concrete ??= new ConcreteReview(analysis, null);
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

        var inputCoverage = orderedSystems.Count > 0 ? analysis.GetInputValidationCoverage() : null;
        var decisionRuleCoverage = analysis.GetDecisionRuleCoverage();

        var context = new HtmlRenderContext
        {
            Model = model,
            ClassDiagram = UmlMapper.ToClassDiagram(model),
            Results = results,
            Executions = IndexResults(results),
            Changes = baseline is null ? null : new ModelChanges(baseline, analysis),
            Paths = primePaths || analysis.GetCoverageReview().Uncovered.Any(i => i.Kind is "単一遷移" or "連続2遷移")
                ? PathEvaluation.Evaluate(analysis, primePaths, suggest: true) : null,
            Analysis = analysis,
            IsDevMode = isDevMode,
            TestPage = isDevMode ? testPage : null,
            SaveMedia = saveMedia,
            OrderedSystems = orderedSystems,
            SystemsById = orderedSystems.ToFirstById(s => s.Id),
            OrderedBucs = orderedBucs,
            OrderedGroups = orderedGroups,
            ObjectsByGroup = objectsByGroup,
            ObjectsWithNeighbors = objectsWithNeighbors,
            ObjectUsages = new(analysis),
            BucsByTaskId = bucsByTaskId,
            InputCoverage = inputCoverage,
            DecisionRuleCoverage = decisionRuleCoverage,
        };
        foreach (var system in orderedSystems)
            foreach (var ui in system.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                var index = BuildUiPageIndex(context, system, ui);
                context.UiIndices.Add(ui, index);
                IndexScreenItemReferences(context, system, ui, index);
            }
        return context;
    }

    private string RenderToolbar(bool isDevMode)
    {
        const string search = """
            <header class="topbar">
              <button type="button" class="menu-toggle" data-menu aria-label="目次を開閉" aria-controls="sidebar" aria-expanded="false">目次</button>
              <div class="nav-search-wrap">
                <svg viewBox="0 0 24 24" width="18" height="18" stroke="currentColor" fill="none" stroke-width="2" aria-hidden="true"><circle cx="10" cy="10" r="7"/><path d="m15 15 6 6"/></svg>
                <input type="search" class="nav-search" data-nav-search placeholder="仕様・テストを検索" aria-label="仕様・テストを検索" aria-expanded="false" aria-controls="search-results" autocomplete="off">
                <kbd>Ctrl K</kbd>
                <div id="search-results" data-results hidden></div>
              </div>
            """;
        var controls = $$"""
            <button type="button" class="tools-toggle" data-tools aria-controls="dev-tools" aria-expanded="false">操作</button>
            <div class="dev-tools" id="dev-tools">
              <span class="dev-badge" data-dev-status role="status">接続中</span>
              <button type="button" data-retry hidden>再取得</button>
              <button type="button" data-resume hidden>編集中の場所</button>
              <button type="button" class="edit-toggle" data-edit-toggle aria-pressed="false">文言を編集</button>
              <a class="export-btn" href="/api/export-tests" download>テストCSV</a>
              <a class="export-btn primary" href="/api/export{{(primePaths ? "?prime-paths=1" : "")}}" download>仕様書を書き出す</a>
            </div>
            """;
        return search + (isDevMode ? controls : "") + "</header>";
    }

    private static string RenderSidebar(HtmlRenderContext ctx)
    {
        var model = ctx.Model;
        var sb = new StringBuilder(4096);
        sb.Append("""
            <aside class="sidebar" id="sidebar">
            <div class="brand">
              <a class="logotype" href="#/" aria-label="bizspec 概要">
                <svg width="28" height="28" viewBox="0 0 28 28" aria-hidden="true">
                  <rect width="28" height="28" rx="8" fill="currentColor"/>
                  <path d="M8 6v16h7a5 5 0 1 0 0-10H8m4 5 3 3 6-9" stroke="white" stroke-width="2.2" stroke-linejoin="round" stroke-linecap="round" fill="none"/>
                </svg>bizspec
              </a>
            </div>
            """);
        sb.Append($"<div class=\"brand-name\">{SvgHelper.Esc(model.Manifest.Name)}</div>");

        const string toggleChevron = "<svg class=\"nav-chev\" viewBox=\"0 0 16 16\" aria-hidden=\"true\"><path d=\"M5.5 3.5L10.5 8L5.5 12.5\"/></svg>";

        sb.Append("<nav class=\"nav\" data-nav-list aria-label=\"仕様書の目次\">");
        sb.Append("<div class=\"nav-group\"><div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-chapter\" data-nav-route=\"/\" href=\"#/\">概要</a></div></div>");

        // 1. Business (level 1: open by default -> shows level 2 items)
        sb.Append("<div class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"business\">");
        sb.Append("<div class=\"nav-row\">");
        sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"true\" aria-label=\"業務を開閉\">{toggleChevron}</button>");
        sb.Append("<a class=\"nav-link nav-chapter\" data-nav-route=\"/business\" href=\"#/business\">業務</a>");
        sb.Append("</div>");
        sb.Append("<div class=\"nav-children nav-branch\">");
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

        if (model.Objects.Count > 0)
        {
            // ビジネスオブジェクトを開くと、一覧と同じ順に各ビジネスオブジェクトのページへのリンクを表示する
            sb.Append("<div class=\"nav-group nav-tree\" data-nav-group data-nav-tree=\"objects\">");
            sb.Append("<div class=\"nav-row\">");
            sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"ビジネスオブジェクト を開閉\">{toggleChevron}</button>");
            sb.Append("<a class=\"nav-link nav-chapter\" data-nav-route=\"/business/objects\" href=\"#/business/objects\">業務データ</a>");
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
            sb.Append("<div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-chapter\" data-nav-route=\"/business/objects\" href=\"#/business/objects\">業務データ</a></div>");
        }

        // 3. Tests (ADR-63)
        sb.Append("<div class=\"nav-group nav-tree\" data-nav-group data-nav-tree=\"tests\">");
        sb.Append("<div class=\"nav-row\">");
        sb.Append($"<button type=\"button\" class=\"nav-toggle\" data-nav-toggle aria-expanded=\"false\" aria-label=\"テストを開閉\">{toggleChevron}</button>");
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

        sb.Append("<div class=\"nav-group\"><div class=\"nav-row\"><span class=\"nav-spacer\"></span><a class=\"nav-link nav-chapter\" data-nav-route=\"/review\" href=\"#/review\">確認事項</a></div></div>");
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
        if (normalized == "bizspec.yaml") return ("/", "概要");
        if (normalized is "business/actors.yaml" or "layouts/bpmn.yaml")
        {
            return ("/business", "業務");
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
                return ("/business", $"業務（作業「{t.Name}」）");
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

    internal static IEnumerable<string> WrapShell(string title, ViewerDocument pages, bool isDevMode, ValidationResult? diagnostics, BizSpecModel? model = null, string? revision = null)
    {
        yield return "<!doctype html>\n<html lang=\"ja\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>";
        yield return SvgHelper.Esc(title);
        yield return " — bizspec</title>\n<style>\n";
        yield return isDevMode ? DevCss : ViewerCss;
        yield return "</style>\n</head>\n<body>\n";
        yield return SharedMarkerDefsHtml;
        yield return "\n";
        if (isDevMode)
        {
            yield return "<div class=\"banner-stack\">\n  <div id=\"error-banner\" class=\"error-banner\" role=\"alert\" hidden></div>\n  <div id=\"warning-banner\" class=\"warning-banner\" role=\"status\" hidden></div>\n  <div id=\"info-banner\" class=\"info-banner\" aria-live=\"polite\" hidden></div>\n</div>\n";
            if (diagnostics is not null && (diagnostics.Errors.Count > 0 || diagnostics.Warnings.Count > 0 || diagnostics.Infos.Count > 0))
            {
                var diagModel = diagnostics.Model ?? model;
                var diagJson = JsonSerializer.Serialize(new
                {
                    errors = diagnostics.Errors.Select(e => ProjectDiagnosticForUi(e, diagModel)),
                    warnings = diagnostics.Warnings.Select(w => ProjectDiagnosticForUi(w, diagModel)),
                    infos = diagnostics.Infos.Select(i => ProjectDiagnosticForUi(i, diagModel)),
                }, CamelJsonOptions);
                yield return $"<span hidden data-initial-diagnostics=\"{SvgHelper.Esc(diagJson)}\"></span>\n";
            }
        }
        yield return $"<div id=\"app\" class=\"app-shell\" data-revision=\"{revision}\">";
        foreach (var part in pages.Parts()) yield return part;
        yield return "</div>\n";
        if (isDevMode)
        {
            yield return "<div id=\"toast\" class=\"toast\" role=\"status\" aria-live=\"polite\" hidden></div>\n";
        }
        yield return "<script>\n";
        yield return isDevMode ? DevJs : ViewerJs;
        yield return "\n</script>\n</body>\n</html>\n";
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
        var resourceName = $"BizSpec.Document.Assets.{fileName}";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"埋め込みリソース '{resourceName}' が見つかりません。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }
}
