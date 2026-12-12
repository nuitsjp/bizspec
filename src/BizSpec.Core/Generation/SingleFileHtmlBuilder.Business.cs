using System.Text;
using BizSpec.Bpmn;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

public sealed partial class SingleFileHtmlBuilder
{
    private string RenderBusinessOverview(HtmlRenderContext ctx)
    {
        var model = ctx.Model;
        var actorsById = ctx.Analysis.ActorsById;
        var sucByTaskId = ctx.Analysis.SystemUseCaseByTaskId;
        var isDevMode = ctx.IsDevMode;

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<h1>ビジネス</h1>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        sb.Append(RenderDiagramCard($"uc {model.Manifest.Name}", _useCaseDiagram.Render(model), ""));

        sb.Append("<h2>ビジネスユースケース一覧</h2>");
        sb.Append(RenderTable(
            ["ビジネスユースケース", "概要", "網羅状況"],
            ctx.OrderedBucs.Select(b =>
            {
                var (cov, _) = ctx.Analysis.GetBusinessCoverage(b);
                return new[]
                {
                    $"<a href=\"#/business/use-cases/{SvgHelper.Esc(b.Id)}\">{SvgHelper.Esc(b.Name)}</a>",
                    Editable(b.Summary, b.SourceFile, ["summary"], isDevMode),
                    FormatCoverageSummaryCell(cov, b.Scenarios.Count),
                };
            }),
            firstColName: true));

        if (model.BpmnModels.Count > 0)
        {
            sb.Append("<h2>BPMN 図一覧</h2>");
            sb.Append(RenderTable(["図", "説明"], model.BpmnModels.Select(d => new[]
            {
                $"<a href=\"#/business/bpmn/{SvgHelper.Esc(d.Id)}\">{SvgHelper.Esc(d.Name.Length > 0 ? d.Name : d.Id)}</a>",
                SvgHelper.Esc(d.Documentation),
            }), firstColName: true));
        }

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
        sb.Append(RenderAnchoredTable(
            ["作業", "種類", "担い手", "概要", "システム詳細化"],
            model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t =>
            {
                var actorName = actorsById.TryGetValue(t.Actor, out var a) ? a.Name : t.Actor;
                var refinement = t.Kind == "manual"
                    ? t.Process is not null
                        ? $"<a href=\"#/business/tasks/{SvgHelper.Esc(t.Id)}\">独立プロセス</a>"
                        : "—"
                    : sucByTaskId.TryGetValue(t.Id, out var suc)
                        ? $"<a href=\"#/systems/{SvgHelper.Esc(suc.SystemId)}/use-cases/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(suc.Name)}</a>"
                        : "<span class=\"badge-warn\">未定義</span>";
                return ((string?)$"task-{t.Id}", new[]
                {
                    Editable(t.Name, t.SourceFile, ["name"], isDevMode),
                    $"<span class=\"nowrap\">{SvgHelper.Esc(FormatTaskKind(t.Kind))}</span>",
                    $"<span class=\"nowrap\">{SvgHelper.Esc(actorName)}</span>",
                    Editable(t.Summary, t.SourceFile, ["summary"], isDevMode),
                    refinement,
                });
            }),
            firstColName: true));

        var productCov = ctx.Analysis.GetProductCoverage();
        sb.Append(RenderProductCoverageDetails(productCov, model.Systems.Count > 0));
        sb.Append("</section>");
        return sb.ToString();
    }

    private static string RenderBpmnPage(BpmnDocument document)
    {
        var model = document.Model;
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\"><div class=\"eyebrow\"><a href=\"#/\">ビジネス</a> / BPMN</div>");
        sb.Append($"<h1>{SvgHelper.Esc(model.Name.Length > 0 ? model.Name : model.Id)}</h1>");
        if (!string.IsNullOrWhiteSpace(model.Documentation))
            sb.Append($"<p class=\"lead\">{SvgHelper.Esc(model.Documentation)}</p>");
        sb.Append("</header>");
        foreach (var diagram in document.Diagrams)
        {
            var name = diagram.Name.Length > 0 ? diagram.Name : diagram.Root;
            var svg = new BpmnRenderer(model, diagram).RenderInline(name, useSharedMarkers: true);
            sb.Append("<section class=\"section\">");
            sb.Append(RenderDiagramCard($"bpmn {name}", svg, ""));
            sb.Append("</section>");
        }
        var notes = new List<string[]>();
        foreach (var element in model.Elements().Skip(1))
        {
            var content = element switch
            {
                BpmnNode { Event: BpmnEvent.Timer } timer => ("タイマー", timer.Expression),
                BpmnNode { Event: BpmnEvent.Conditional } conditional => ("条件", conditional.Expression),
                BpmnNode { Event: BpmnEvent.Link } link => ("リンク名", link.Expression),
                BpmnFlow flow => ("分岐条件", flow.Condition),
                _ => ("", null),
            };
            var label = SvgHelper.Esc(element.Name.Length > 0 ? element.Name : element.Id);
            if (content.Item2 is { Length: > 0 } expression)
                notes.Add([label, content.Item1, SvgHelper.Esc(expression)]);
            if (element.Documentation is { Length: > 0 } description)
                notes.Add([label, "説明", SvgHelper.Esc(description)]);
        }
        if (notes.Count > 0)
        {
            sb.Append("<section class=\"section\"><h2>図の補足</h2>");
            sb.Append(RenderTable(["要素", "項目", "内容"], notes, firstColName: true));
            sb.Append("</section>");
        }
        return sb.ToString();
    }

    private string RenderManualTaskProcessPage(
        HtmlRenderContext ctx,
        BusinessTask task,
        UseCaseCoverageReport coverage,
        BpmnSvgRenderer.PreparedLayout preparedBpmn)
    {
        var proc = task.Process!;
        var actorsById = ctx.Analysis.ActorsById;
        var actorName = actorsById.TryGetValue(task.Actor, out var a) ? a.Name : task.Actor;
        var outcomesById = task.Outcomes.ToFirstById(o => o.Id);
        var graph = ctx.Analysis.GetManualProcessGraph(task);

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/\">ビジネス</a> / マニュアル作業（独立プロセス）</div>");
        sb.Append($"<h1>{SvgHelper.Esc(task.Name)}</h1>");
        if (!string.IsNullOrWhiteSpace(task.Summary))
            sb.Append($"<p class=\"lead\">{SvgHelper.Esc(task.Summary)}</p>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        var metaRows = new List<string[]>
        {
            new[] { "担い手", SvgHelper.Esc(actorName) },
            new[] { "事前条件", task.Preconditions.Count > 0 ? string.Join("<br>", task.Preconditions.Select(SvgHelper.Esc)) : "—" },
            new[] { "作業結果", string.Join("<br>", task.Outcomes.Select(o => SvgHelper.Esc(o.Name))) },
        };
        sb.Append(RenderTable(["項目", "内容"], metaRows, firstColName: true));

        sb.Append("<h2>独立プロセス図（BPMN）</h2>");
        sb.Append(RenderDiagramCard(
            $"bpmn {task.Name}",
            _bpmn.RenderPrepared(preparedBpmn, highlightTransitions: null, markerSuffix: $"manual-{task.Id}", useSharedMarkers: true),
            RenderCoverageBadges(coverage, ctx.DecisionRuleCoverage.ForTask(task.Id))));
        sb.Append(RenderCoverageDetails(coverage, task.SourceFile, false, "経由する処理・節点"));
        if (task.DecisionTable is not null)
            sb.Append(RenderDecisionTableSection(task, ctx.DecisionRuleCoverage.ForTask(task.Id), ctx.IsDevMode, includeTaskPrefixInHeading: false));

        sb.Append("<h2>シナリオと手順</h2>");
        sb.Append($"<p><a href=\"#/tests/business/tasks/{SvgHelper.Esc(task.Id)}\">テストケースと期待結果を開く</a></p>");
        if (proc.Scenarios.Count == 0)
        {
            sb.Append("<p class=\"note\">この独立プロセスにはシナリオがまだ定義されていません。</p>");
        }
        else
        {
            foreach (var sc in proc.Scenarios)
            {
                var endingName = outcomesById.TryGetValue(sc.Outcome, out var oc) ? oc.Name : sc.Outcome;
                sb.Append($"<h3>{SvgHelper.Esc(sc.Name)}</h3>");
                if (!string.IsNullOrWhiteSpace(sc.Purpose))
                    sb.Append($"<p>{SvgHelper.Esc(sc.Purpose)}</p>");
                if (sc.Preconditions.Count != 0)
                    sb.Append($"<p>事前条件：{string.Join("<br>", sc.Preconditions.Select(SvgHelper.Esc))}</p>");
                if (sc.Rules.Count != 0)
                    sb.Append($"<p>確認する判断規則：{RenderSystemScenarioRuleSummary(task, sc)}</p>");
                var steps = TestCaseCsvBuilder.DeriveServiceSteps(graph, outcomesById, sc);
                sb.Append(RenderTable(
                    ["#", "処理・分岐", "条件・内容", "次へ"],
                    steps.Select((st, idx) => new[]
                    {
                        (idx + 1).ToString(),
                        SvgHelper.Esc(st.FromName),
                        SvgHelper.Esc(st.ActionOrGuard),
                        SvgHelper.Esc(st.NextName),
                    })));
                if (!string.IsNullOrWhiteSpace(sc.Expected))
                    sb.Append($"<p><strong>期待結果：</strong>{SvgHelper.Esc(sc.Expected)}（終わり方：{SvgHelper.Esc(endingName)}）</p>");
            }
        }

        sb.Append("<h2>網羅状況</h2>");
        sb.Append(RenderTable(
            ["単一遷移（0-switch）", "連続する2遷移（1-switch）", "作業結果網羅"],
            [new[]
            {
                FormatRatioBadge(coverage.CoveredTransitions, coverage.TotalTransitions),
                FormatPairRatioBadge(coverage.CoveredPairs, coverage.EffectiveTotalPairs, coverage.UncoveredPairs, coverage.ExcludedPairs),
                FormatRatioBadge(coverage.CoveredOutcomes, coverage.TotalOutcomes),
            }]));

        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderBusinessObjects(HtmlRenderContext ctx)
    {
        var model = ctx.Model;
        var objectsById = ctx.Analysis.ObjectsById;
        var isDevMode = ctx.IsDevMode;
        var groups = ctx.OrderedGroups;

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/\">ビジネス</a></div>");
        sb.Append("<h1>ビジネスオブジェクト</h1>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");

        if (model.Objects.Count == 0)
        {
            sb.Append("<p class=\"note\">ビジネスオブジェクトはまだ定義されていません。</p>");
        }
        else if (groups.Count <= 1)
        {
            sb.Append(RenderDiagramCard(
                $"class {model.Manifest.Name}",
                _classDiagram.RenderCore(model, groupFilter: null, markerSuffix: "all", includeLayoutHandles: isDevMode, useSharedMarkers: true, objectsById: objectsById),
                "",
                layoutViewKey: isDevMode ? ClassDiagramSvgRenderer.AllViewKey : null,
                layoutViewLabel: "全体"));
        }
        else
        {
            sb.Append("<div class=\"diagram-tabs\" data-tab-group>");
            sb.Append("<div class=\"tab-bar\" role=\"tablist\" aria-label=\"クラス図の表示範囲\">");
            sb.Append("<button type=\"button\" class=\"tab-btn is-active\" role=\"tab\" id=\"tab-all\" aria-controls=\"panel-all\" aria-selected=\"true\" data-tab-target=\"all\" data-tab-key=\"all\">全体</button>");
            for (var i = 0; i < groups.Count; i++)
            {
                sb.Append($"<button type=\"button\" class=\"tab-btn\" role=\"tab\" id=\"tab-g{i}\" aria-controls=\"panel-g{i}\" tabindex=\"-1\" aria-selected=\"false\" data-tab-target=\"g{i}\" data-tab-key=\"{SvgHelper.Esc(ClassDiagramSvgRenderer.GroupViewKey(groups[i]))}\">{SvgHelper.Esc(groups[i])}</button>");
            }
            sb.Append("</div>");

            sb.Append("<div class=\"tab-panel is-active\" role=\"tabpanel\" id=\"panel-all\" aria-labelledby=\"tab-all\" data-tab-panel=\"all\">");
            sb.Append(RenderDiagramCard(
                $"class {model.Manifest.Name}",
                _classDiagram.RenderCore(model, groupFilter: null, markerSuffix: "all", includeLayoutHandles: isDevMode, useSharedMarkers: true, objectsById: objectsById),
                "",
                layoutViewKey: isDevMode ? ClassDiagramSvgRenderer.AllViewKey : null,
                layoutViewLabel: "全体"));
            sb.Append("</div>");

            for (var i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                sb.Append($"<div class=\"tab-panel\" role=\"tabpanel\" id=\"panel-g{i}\" aria-labelledby=\"tab-g{i}\" data-tab-panel=\"g{i}\" hidden>");
                sb.Append(RenderDiagramCard(
                    $"class {g}",
                    _classDiagram.RenderCore(model, groupFilter: g, markerSuffix: $"g{i}", includeLayoutHandles: isDevMode, useSharedMarkers: true, objectsById: objectsById),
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
                if (!ctx.ObjectsByGroup.TryGetValue(g, out var groupObjs) || groupObjs.Count == 0) continue;
                sb.Append($"<h3>{SvgHelper.Esc(g)}</h3>");
                sb.Append(RenderObjectTable(groupObjs, objectsById, isDevMode));
            }
        }

        sb.Append("</section>");
        return sb.ToString();
    }

    private static string ObjectRoute(string objectId) => $"/business/objects/{objectId}";

    private static string ObjectLink(string objectId, Dictionary<string, BusinessObject> objectsById) =>
        $"<a href=\"#{SvgHelper.Esc(ObjectRoute(objectId))}\">{SvgHelper.Esc(objectsById.TryGetValue(objectId, out var o) ? o.Name : objectId)}</a>";

    // ビジネスオブジェクトごとのページ。一覧では 1 行に収まらない属性の説明などを表で表示する
    private string RenderBusinessObjectPage(HtmlRenderContext ctx, BusinessObject obj)
    {
        var model = ctx.Model;
        var objectsById = ctx.Analysis.ObjectsById;
        var isDevMode = ctx.IsDevMode;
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
        if (ctx.ObjectsWithNeighbors.Contains(obj.Id))
        {
            sb.Append("<h2>関係</h2>");
            sb.Append(RenderDiagramCard(
                $"class {obj.Name}",
                _classDiagram.RenderCore(model, markerSuffix: $"obj-{obj.Id}", focusObjectId: obj.Id, useSharedMarkers: true, objectsById: objectsById),
                ""));
        }

        if (ctx.ScreenItemRefs.TryGetValue(obj.Id, out var refs))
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

    // 画面項目が指すビジネスオブジェクトと属性から、画面項目への逆引きを作る。
    // 継承元で定義した属性は、その属性を定義したビジネスオブジェクトに集める。
    private static Dictionary<string, List<(string? Attribute, string Html)>> ScreenItemRefsByObject(
        IReadOnlyList<SystemDefinition> orderedSystems,
        Dictionary<string, BusinessObject> objectsById)
    {
        var result = new Dictionary<string, List<(string? Attribute, string Html)>>(StringComparer.Ordinal);
        foreach (var sys in orderedSystems)
        {
            foreach (var ui in sys.UserInterfaces.OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                var screensById = ui.Screens.ToFirstById(x => x.Id);
                foreach (var spec in ui.ScreenSpecs)
                {
                    if (!screensById.TryGetValue(spec.Id, out var screen)) continue;
                    var screenLink = ScreenLink(sys, ui, screen);
                    foreach (var item in ModelValidator.FlattenItems(spec.Items))
                    {
                        if (string.IsNullOrEmpty(item.Object)) continue;
                        var owner = item.Object;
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
                        refs.Add((item.Attribute, $"{screenLink}「{SvgHelper.Esc(item.Name)}」（{FormatItemKind(item.Kind)}）"));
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
        List<(string? Attribute, string Html)> refs)
    {
        var attrIndex = new Dictionary<string, int>(obj.Attributes.Count, StringComparer.Ordinal);
        for (var i = 0; i < obj.Attributes.Count; i++) attrIndex.TryAdd(obj.Attributes[i].Name, i);
        return refs
            .GroupBy(r => r.Attribute ?? "")
            .OrderBy(g => g.Key.Length == 0 ? 1 : 0)
            .ThenBy(g => attrIndex.TryGetValue(g.Key, out var idx) ? idx : -1)
            .Select(g => (g.Key.Length == 0 ? "（属性の指定なし）" : SvgHelper.Esc(g.Key), g.Select(r => r.Html)));
    }

    private string RenderBusinessUseCase(
        HtmlRenderContext ctx,
        BusinessUseCase buc,
        UseCaseCoverageReport coverage,
        BpmnSvgRenderer.PreparedLayout preparedBpmn,
        Dictionary<string, BusinessNode> nodesById)
    {
        var model = ctx.Model;
        var actorsById = ctx.Analysis.ActorsById;
        var tasksById = ctx.Analysis.TasksById;
        var objectsById = ctx.Analysis.ObjectsById;
        var sucByTaskId = ctx.Analysis.SystemUseCaseByTaskId;
        var isDevMode = ctx.IsDevMode;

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
            var termBadge = end.Terminate ? "<span class=\"term-badge\">全体終了</span>" : "";
            sb.Append($"<li><b>{Editable(end.Name ?? "", buc.SourceFile, ["nodes", $"id={end.Id}", "name"], isDevMode)}</b>{termBadge}");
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
            sb.Append("</li>");
        }
        sb.Append("</ul></dd></dl>");

        var bucTasks = buc.Nodes
            .Where(n => n.Kind == "task" && n.Task is not null && tasksById.ContainsKey(n.Task))
            .Select(n => tasksById[n.Task!])
            .ToList();
        var bucTaskIds = bucTasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var bucRuleCov = new DecisionRuleCoverageReport(
            ctx.DecisionRuleCoverage.Entries.Where(e => bucTaskIds.Contains(e.Task.Id)).ToList());

        var statusBar = RenderCoverageBadges(coverage, bucRuleCov.Entries.Count > 0 ? bucRuleCov : null);
        sb.Append(RenderDiagramCard($"bpmn {buc.Name}", _bpmn.RenderPrepared(preparedBpmn, useSharedMarkers: true), statusBar));

        // Clean scenario index table -> navigates to dedicated scenario page
        sb.Append("<h2>シナリオ一覧</h2>");
        sb.Append(RenderTable(
            ["シナリオ", "目的", "終わり方"],
            buc.Scenarios.Select(sc =>
            {
                var scEnds = ctx.Analysis.AnalyzeBusinessScenario(buc, sc).EndNodes;
                var endName = scEnds.Count > 0
                    ? string.Join("、", scEnds.Distinct(StringComparer.Ordinal).Select(id => nodesById.TryGetValue(id, out var n) ? (n.Name ?? "—") + (n.Terminate ? "（全体終了）" : "") : "—"))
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
        sb.Append("<h2>作業</h2>");
        sb.Append(RenderTable(
            ["作業", "種類", "担い手", "概要", "事前条件", "作業結果と事後条件"],
            bucTasks.Select(t =>
            {
                var nameHtml = sucByTaskId.TryGetValue(t.Id, out var suc)
                    ? $"<a href=\"#/systems/{SvgHelper.Esc(suc.SystemId)}/use-cases/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(t.Name)} ↗</a>"
                    : Editable(t.Name, t.SourceFile, ["name"], isDevMode);
                var actorName = actorsById.TryGetValue(t.Actor, out var a) ? a.Name : t.Actor;
                var preCellHtml = t.Preconditions.Count == 0
                    ? "—"
                    : RenderEditableList(t.Preconditions, t.SourceFile, ["preconditions"], isDevMode);

                var outcomesHtml = string.Concat(t.Outcomes.Select(o =>
                {
                    var condHtml = o.Postconditions.Count switch
                    {
                        0 => "—",
                        1 => Editable(o.Postconditions[0], t.SourceFile, ["outcomes", $"id={o.Id}", "postconditions", "0"], isDevMode),
                        _ => "<ul class=\"post-sub\">" + string.Concat(o.Postconditions.Select((p, i) => $"<li>{Editable(p, t.SourceFile, ["outcomes", $"id={o.Id}", "postconditions", i.ToString()], isDevMode)}</li>")) + "</ul>",
                    };
                    var headHtml = condHtml == "—"
                        ? $"<b>{Editable(o.Name, t.SourceFile, ["outcomes", $"id={o.Id}", "name"], isDevMode)}</b>"
                        : $"<b>{Editable(o.Name, t.SourceFile, ["outcomes", $"id={o.Id}", "name"], isDevMode)}</b>：{condHtml}";
                    return $"<div class=\"outcome-item\">{headHtml}</div>";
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

        // 業務に紐づく判断規則（決定表）を表示（ADR-64）
        foreach (var t in bucTasks)
        {
            if (t.DecisionTable is null) continue;
            var tRules = ctx.DecisionRuleCoverage.ForTask(t.Id);
            sb.Append(RenderDecisionTableSection(t, tRules, isDevMode, includeTaskPrefixInHeading: true));
        }

        // Actors & Objects (collapsible secondary reference)
        var usedActorIds = bucTasks.Select(t => t.Actor).ToHashSet(StringComparer.Ordinal);
        var usedObjIds = bucTasks.SelectMany(t => t.Objects.Select(o => o.Object))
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
                ["ビジネスオブジェクト", "説明"],
                model.Objects.Where(o => usedObjIds.Contains(o.Id)).Select(o => new[]
                {
                    ObjectLink(o.Id, objectsById),
                    Editable(o.Description, o.SourceFile, ["objects", $"id={o.Id}", "description"], isDevMode),
                }),
                firstColName: true));
        }
        sb.Append("</details>");

        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderBusinessScenarioPage(
        HtmlRenderContext ctx,
        BusinessUseCase buc,
        int index,
        BpmnSvgRenderer.PreparedLayout preparedBpmn,
        Dictionary<string, BusinessNode> nodesById)
    {
        var sc = buc.Scenarios[index];
        var isDevMode = ctx.IsDevMode;
        var parentHref = $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}";
        var prevHref = index > 0 ? $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}/scenarios/{SvgHelper.Esc(buc.Scenarios[index - 1].Id)}" : null;
        var nextHref = index + 1 < buc.Scenarios.Count ? $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}/scenarios/{SvgHelper.Esc(buc.Scenarios[index + 1].Id)}" : null;
        var analysis = ctx.Analysis.AnalyzeBusinessScenario(buc, sc);
        var distinctEnds = analysis.EndNodes
            .Distinct(StringComparer.Ordinal)
            .Select(id => nodesById.TryGetValue(id, out var n) ? n : null)
            .Where(n => n is not null)
            .ToList();
        var endName = distinctEnds.Count > 0
            ? string.Join("、", distinctEnds.Select(n => (n!.Name ?? "—") + (n.Terminate ? "（全体終了）" : "")))
            : "—";
        var pathSet = analysis.ExecutedTransitions.ToHashSet(StringComparer.Ordinal);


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
        if (sc.Rules.Count > 0)
        {
            sb.Append($"<dt>確認する判断規則</dt><dd>{RenderBusinessScenarioRuleSummary(ctx, sc)}</dd>");
        }
        sb.Append($"<dt>テスト仕様</dt><dd><a href=\"#/tests/business/{SvgHelper.Esc(buc.Id)}\">{SvgHelper.Esc(buc.Name)}のビジネスユースケーステストを開く →</a></dd>");
        sb.Append("</dl>");

        sb.Append(RenderScenarioDiagram(ctx, parentHref, pathSet, () =>
            RenderDiagramCard($"bpmn {buc.Name}", _bpmn.RenderPrepared(preparedBpmn, pathSet, useSharedMarkers: true), "")));

        sb.Append("<h2>手順（作業の流れ）</h2>");
        sb.Append(RenderBusinessScenarioStepsTable(ctx, buc, analysis));

        sb.Append("<h2>期待結果と終わり方</h2>");
        sb.Append("<dl class=\"facts\">");
        sb.Append($"<dt>期待結果</dt><dd>{Editable(sc.Expected, buc.SourceFile, ["scenarios", $"id={sc.Id}", "expected"], isDevMode)}</dd>");
        sb.Append($"<dt>終わり方</dt><dd>{RenderBusinessEndingWithPostconditions(distinctEnds!)}</dd>");
        sb.Append("</dl>");
        sb.Append("</section>");
        return sb.ToString();
    }

    private static string RenderBusinessScenarioStepsTable(
        HtmlRenderContext ctx,
        BusinessUseCase buc,
        ScenarioFlowAnalysis analysis)
    {
        var graph = ctx.Analysis.GetBusinessGraph(buc);
        var steps = TestCaseCsvBuilder.DeriveBusinessSteps(ctx.Analysis, graph, ctx.SystemsById, analysis);
        if (steps.Count == 0) return "<p class=\"note\">手順を導出できませんでした。</p>";

        var rows = steps.Select((step, idx) =>
        {
            var workHtml = step.RefinedSuc is not null
                ? $"<a href=\"#/systems/{SvgHelper.Esc(step.RefinedSuc.SystemId)}/use-cases/{SvgHelper.Esc(step.RefinedSuc.Id)}\">{SvgHelper.Esc(step.TaskName)} ↗</a><br><span class=\"note-inline\">{SvgHelper.Esc(step.TaskKindLabel)}（{SvgHelper.Esc(step.SystemName ?? "")}）</span>"
                : $"{SvgHelper.Esc(step.TaskName)}<br><span class=\"note-inline\">{SvgHelper.Esc(step.TaskKindLabel)}</span>";
            var postHtml = step.Postconditions.Count == 0
                ? "—"
                : "<ul class=\"plain\">" + string.Concat(step.Postconditions.Select(p => $"<li>{SvgHelper.Esc(p)}</li>")) + "</ul>";
            return new[]
            {
                $"<span class=\"nowrap\">{idx + 1}</span>",
                $"<span class=\"nowrap\">{SvgHelper.Esc(step.ActorName)}</span>",
                workHtml,
                $"<span class=\"nowrap\"><b>{SvgHelper.Esc(step.OutcomeLabel)}</b></span>",
                postHtml,
                $"<span class=\"nowrap\">{SvgHelper.Esc(step.NextNodeLabel)}</span>",
            };
        });
        return RenderTable(["#", "担い手", "作業", "作業結果", "事後条件", "次へ"], rows);
    }

    private static string RenderBusinessScenarioRuleSummary(HtmlRenderContext ctx, BusinessScenario sc)
    {
        var items = new List<string>(sc.Rules.Count);
        foreach (var rref in sc.Rules)
        {
            if (!ctx.Analysis.TasksById.TryGetValue(rref.Task, out var task) || task.DecisionTable is not { } table) continue;
            var rule = table.Rules.FirstOrDefault(r => string.Equals(r.Id, rref.Rule, StringComparison.Ordinal));
            if (rule is null) continue;
            var ocName = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, rule.Outcome, StringComparison.Ordinal))?.Name ?? rule.Outcome;
            items.Add($"<li><b>{SvgHelper.Esc(task.Name)}</b>：{SvgHelper.Esc(table.Describe(rule, ocName))}</li>");
        }
        return items.Count == 0 ? "—" : $"<ul class=\"plain\">{string.Concat(items)}</ul>";
    }

    private static string RenderBusinessEndingWithPostconditions(IReadOnlyList<BusinessNode> ends)
    {
        if (ends.Count == 0) return "—";
        var sb = new StringBuilder("<ul class=\"post-groups\">");
        foreach (var end in ends)
        {
            var termBadge = end.Terminate ? "<span class=\"term-badge\">全体終了</span>" : "";
            sb.Append($"<li><b>{SvgHelper.Esc(end.Name ?? end.Id)}</b>{termBadge}");
            if (end.Postconditions.Count == 1)
            {
                sb.Append($"：{SvgHelper.Esc(end.Postconditions[0])}");
            }
            else if (end.Postconditions.Count > 1)
            {
                sb.Append("<ul class=\"post-sub\">");
                foreach (var p in end.Postconditions) sb.Append($"<li>{SvgHelper.Esc(p)}</li>");
                sb.Append("</ul>");
            }
            sb.Append("</li>");
        }
        sb.Append("</ul>");
        return sb.ToString();
    }
}
