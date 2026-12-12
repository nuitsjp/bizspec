using System.Text;
using System.Text.Json;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    private string RenderBusinessFlowWorkspace(
        HtmlRenderContext ctx,
        BusinessUseCase buc,
        UseCaseCoverageReport coverage,
        BpmnSvgRenderer.PreparedLayout prepared,
        Dictionary<string, BusinessNode> nodes)
    {
        var scenarios = buc.Scenarios.Select(sc => (Scenario: sc, Flow: ctx.Analysis.AnalyzeBusinessScenario(buc, sc))).ToList();
        var route = $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}";
        var tests = $"#/tests/business/{SvgHelper.Esc(buc.Id)}";
        var prefix = $"business-{SvgHelper.Esc(buc.Id)}";
        var tasks = nodes.Values
            .Where(n => n.Task is not null && ctx.Analysis.TasksById.ContainsKey(n.Task))
            .Select(n => ctx.Analysis.TasksById[n.Task!])
            .DistinctBy(t => t.Id)
            .ToList();
        var taskIds = tasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var rules = new DecisionRuleCoverageReport(ctx.DecisionRuleCoverage.Entries.Where(e => taskIds.Contains(e.Task.Id)).ToList());

        var sb = new StringBuilder("<section class=\"section business-workspace\" data-tab-group data-business-flow>");
        sb.Append("<div class=\"tab-bar\" role=\"tablist\" aria-label=\"ビジネスユースケースの詳細\">");
        string[] tabs = ["業務フロー", "シナリオ", "判断規則", "関連システム", "テスト"];
        for (var i = 0; i < tabs.Length; i++)
        {
            var selected = i == 0 ? " class=\"tab-btn is-active\" aria-selected=\"true\"" : " class=\"tab-btn\" aria-selected=\"false\" tabindex=\"-1\"";
            sb.Append($"<button type=\"button\" role=\"tab\" id=\"{prefix}-tab-{i}\" aria-controls=\"{prefix}-panel-{i}\" data-tab-target=\"{i}\"{selected}>{tabs[i]}</button>");
        }
        sb.Append("</div>");

        void OpenPanel(int i) => sb.Append(
            $"<div class=\"tab-panel{(i == 0 ? " is-active" : "")}\" role=\"tabpanel\" id=\"{prefix}-panel-{i}\" aria-labelledby=\"{prefix}-tab-{i}\" data-tab-panel=\"{i}\"{(i == 0 ? "" : " hidden")}>");

        OpenPanel(0);
        if (scenarios.Count > 0)
        {
            sb.Append("<div class=\"flow-controls\"><label>シナリオ<select data-flow-scenario><option value=\"\">すべての経路</option>");
            foreach (var (sc, flow) in scenarios)
            {
                // 反復と実行順を保つ。手順表の行とシナリオ本文は選択時に共有する。
                var path = SvgHelper.Esc(JsonSerializer.Serialize(flow.ExecutedTransitions));
                var ends = SvgHelper.Esc(JsonSerializer.Serialize(flow.EndNodes.Distinct(StringComparer.Ordinal)));
                sb.Append($"<option value=\"{SvgHelper.Esc(sc.Id)}\" data-flow-transitions=\"{path}\" data-flow-ends=\"{ends}\">{SvgHelper.Esc(sc.Name)}</option>");
            }
            sb.Append("</select></label>");
            if (scenarios.Count > 1)
            {
                sb.Append("<label>比較対象<select data-flow-compare disabled><option value=\"\">比較しない</option>");
                sb.Append("</select></label>");
            }
            sb.Append("<div class=\"flow-path-legend\" data-flow-legend hidden><span data-path-group=\"primary\">シナリオの経路</span><span data-path-group=\"shared\" hidden>共通の経路</span><span data-path-group=\"secondary\" hidden>比較対象の経路</span></div></div>");
        }

        sb.Append("<div class=\"flow-columns\"><div class=\"flow-content\">");
        sb.Append(RenderDiagramCard($"bpmn {buc.Name}", _bpmn.RenderPrepared(prepared, useSharedMarkers: true),
            RenderCoverageBadges(coverage, rules.Entries.Count > 0 ? rules : null)));
        sb.Append($"<div class=\"flow-scenarios\" data-flow-scenarios data-test-route=\"{tests}\" hidden></div>");
        if (prepared.FlowNodes is not null)
        {
            sb.Append("<section class=\"flow-steps\" data-flow-steps><h2>手順</h2>");
            sb.Append("<div class=\"flow-step-controls\"><button type=\"button\" data-flow-move=\"-1\">前の作業</button><button type=\"button\" data-flow-move=\"1\">次の作業</button></div>");
            sb.Append("<div class=\"tbl\"><table><thead><tr><th scope=\"col\">担当</th><th scope=\"col\">作業・地点</th><th scope=\"col\">結果</th><th scope=\"col\">次の作業・地点</th></tr></thead>");
            RenderFlowRows(sb, ctx, nodes, buc);
            sb.Append("</table></div></section>");
        }
        sb.Append("<details class=\"ref-fold\"><summary>業務フローの開始条件・終了条件</summary><dl class=\"flow-facts\">");
        AppendFlowFact(sb, "開始条件", Editable(buc.Trigger, buc.SourceFile, ["trigger"], ctx.IsDevMode));
        if (buc.Preconditions.Count > 0)
            AppendFlowFact(sb, "事前条件", RenderEditableList(buc.Preconditions, buc.SourceFile, ["preconditions"], ctx.IsDevMode));
        var endingConditions = new StringBuilder("<ul class=\"post-groups\">");
        foreach (var end in buc.Nodes.Where(n => n.Kind == "end"))
        {
            endingConditions.Append($"<li><b>{Editable(end.Name ?? "", buc.SourceFile, ["nodes", $"id={end.Id}", "name"], ctx.IsDevMode)}</b>");
            if (end.Terminate) endingConditions.Append("<span class=\"term-badge\">全体終了</span>");
            if (end.Postconditions.Count > 0)
                endingConditions.Append(RenderEditableList(end.Postconditions, buc.SourceFile, ["nodes", $"id={end.Id}", "postconditions"], ctx.IsDevMode));
            endingConditions.Append("</li>");
        }
        endingConditions.Append("</ul>");
        AppendFlowFact(sb, "終了条件", endingConditions.ToString());
        sb.Append("</dl></details>");
        sb.Append(RenderCoverageDetails(coverage, buc.SourceFile, ctx.IsDevMode, viaLabel: "経由する作業・地点"));
        sb.Append("</div>");

        if (prepared.FlowNodes is { } flowNodes)
        {
            sb.Append("<aside class=\"flow-inspector\" aria-label=\"選択した作業・地点の詳細\">");
            sb.Append("<h2>作業・地点の詳細</h2><p data-flow-empty>図または手順から作業や地点を選んでください。</p>");
            foreach (var node in buc.Nodes)
                RenderFlowNodeDetail(sb, ctx, node, flowNodes[node.Id]);
            sb.Append("</aside>");
        }
        sb.Append("</div></div>");

        OpenPanel(1);
        if (scenarios.Count == 0) sb.Append("<p class=\"note\">シナリオはまだ定義されていません。</p>");
        foreach (var (sc, _) in scenarios)
        {
            var id = SvgHelper.Esc(sc.Id);
            sb.Append($"<section class=\"flow-index-item\"><h2>{SvgHelper.Esc(sc.Name)}</h2>");
            if (!string.IsNullOrWhiteSpace(sc.Purpose)) sb.Append($"<p>{SvgHelper.Esc(sc.Purpose)}</p>");
            sb.Append($"<a href=\"{route}?scenario={Uri.EscapeDataString(sc.Id)}\">図で経路を見る</a> <a href=\"{route}/scenarios/{id}\">詳細仕様を開く</a></section>");
        }
        sb.Append("</div>");

        OpenPanel(2);
        var decisionTasks = tasks.Where(t => t.DecisionTable is not null).ToList();
        if (decisionTasks.Count == 0) sb.Append("<p class=\"note\">判断規則はまだ定義されていません。</p>");
        foreach (var task in decisionTasks)
            sb.Append(RenderDecisionTableSection(task, ctx.DecisionRuleCoverage.ForTask(task.Id), ctx.IsDevMode, includeTaskPrefixInHeading: true));
        sb.Append("</div>");

        OpenPanel(3);
        var relatedSystems = tasks.Select(t => (Task: t, Case: ctx.Analysis.SystemUseCaseByTaskId.GetValueOrDefault(t.Id)))
            .Where(pair => pair.Case is not null).ToList();
        if (relatedSystems.Count == 0) sb.Append("<p class=\"note\">関連システムはまだ定義されていません。</p>");
        else sb.Append(RenderTable(["作業", "システム", "システムユースケース"], relatedSystems.Select(pair =>
        {
            var useCase = pair.Case!;
            var name = ctx.SystemsById.GetValueOrDefault(useCase.SystemId)?.Name ?? useCase.SystemId;
            return new string[]
            {
                SvgHelper.Esc(pair.Task.Name), SvgHelper.Esc(name),
                $"<a href=\"{FlowSystemUseCaseLink(useCase)}\">{SvgHelper.Esc(useCase.Name)}</a>",
            };
        }), firstColName: true));

        var actorIds = tasks.Select(t => t.Actor).ToHashSet(StringComparer.Ordinal);
        var objectIds = tasks.SelectMany(t => t.Objects.Select(o => o.Object)).ToHashSet(StringComparer.Ordinal);
        sb.Append("<details class=\"ref-fold\"><summary>担当者と作業対象</summary>");
        sb.Append(RenderTable(["担当者", "役割"], ctx.Model.Actors.Where(a => actorIds.Contains(a.Id)).Select(a => new[]
        {
            Editable(a.Name, a.SourceFile, ["actors", $"id={a.Id}", "name"], ctx.IsDevMode),
            Editable(a.Role, a.SourceFile, ["actors", $"id={a.Id}", "role"], ctx.IsDevMode),
        }), firstColName: true));
        if (objectIds.Count > 0)
            sb.Append(RenderObjectTable(ctx.Model.Objects.Where(o => objectIds.Contains(o.Id)), ctx.Analysis.ObjectsById, ctx.IsDevMode));
        sb.Append("</details></div>");

        OpenPanel(4);
        sb.Append($"<p><a href=\"{tests}\">業務テストを開く</a></p>");
        if (scenarios.Count > 0)
        {
            sb.Append("<ul class=\"plain\">");
            foreach (var (sc, _) in scenarios)
                sb.Append($"<li><a href=\"{tests}?case={Uri.EscapeDataString(sc.Id)}\">{SvgHelper.Esc(sc.Name)}</a></li>");
            sb.Append("</ul>");
        }
        sb.Append("</div></section>");
        return sb.ToString();
    }

    private static void AppendFlowFact(StringBuilder sb, string label, string html) =>
        sb.Append($"<dt>{label}</dt><dd>{html}</dd>");

    private static string FlowSystemUseCaseLink(SystemUseCase useCase) =>
        $"#/systems/{SvgHelper.Esc(useCase.SystemId)}/use-cases/{SvgHelper.Esc(useCase.Id)}";

    private static string FlowNodeLabel(HtmlRenderContext ctx, BusinessNode node) => node.Kind switch
    {
        "task" when node.Task is { } task => ctx.Analysis.TasksById[task].Name,
        "start" => node.Name ?? "開始",
        "fork" => node.Name is { Length: > 0 } fork ? $"{fork}（並行開始）" : "並行して開始",
        "join" => node.Name is { Length: > 0 } join ? $"{join}（並行完了）" : "並行処理の完了を待つ",
        "end" => node.Name is { Length: > 0 } end ? $"{end}（{(node.Terminate ? "全体終了" : "終了")}）" : node.Terminate ? "全体終了" : "終了",
        _ => node.Name ?? node.Id,
    };

    private static void RenderFlowRows(
        StringBuilder sb,
        HtmlRenderContext ctx,
        Dictionary<string, BusinessNode> nodes,
        BusinessUseCase useCase)
    {
        sb.Append("<tbody data-flow-table=\"\">");
        foreach (var tr in useCase.Transitions)
        {
            if (!nodes.TryGetValue(tr.From, out var node) || !nodes.TryGetValue(tr.To, out var next)) continue;
            var task = node.Task is { } taskId ? ctx.Analysis.TasksById[taskId] : null;
            var actor = task is null ? "" : ctx.Analysis.ActorsById.GetValueOrDefault(task.Actor)?.Name ?? task.Actor;
            var result = task?.Outcomes.FirstOrDefault(o => o.Id == tr.Outcome)?.Name ?? "";
            sb.Append($"<tr data-flow-row=\"{SvgHelper.Esc(node.Id)}\" data-flow-transition=\"{SvgHelper.Esc(tr.Id)}\" data-flow-to=\"{SvgHelper.Esc(next.Id)}\"><td>{SvgHelper.Esc(actor)}</td><td>{FlowStepButton(ctx, node)}</td><td>{SvgHelper.Esc(result)}</td><td>{SvgHelper.Esc(FlowNodeLabel(ctx, next))}</td></tr>");
        }
        foreach (var end in useCase.Nodes.Where(n => n.Kind == "end"))
        {
            var result = string.Join("、", end.Postconditions.Select(SvgHelper.Esc));
            sb.Append($"<tr data-flow-row=\"{SvgHelper.Esc(end.Id)}\"><td></td><td>{FlowStepButton(ctx, end)}</td><td>{result}</td><td></td></tr>");
        }
        sb.Append("</tbody>");
    }

    private static string FlowStepButton(HtmlRenderContext ctx, BusinessNode node) =>
        $"<button type=\"button\" data-flow-step=\"{SvgHelper.Esc(node.Id)}\" aria-pressed=\"false\">{SvgHelper.Esc(FlowNodeLabel(ctx, node))}</button>";

    private static void RenderFlowNodeDetail(StringBuilder sb, HtmlRenderContext ctx, BusinessNode node, string diagramId)
    {
        var id = SvgHelper.Esc(node.Id);
        var name = FlowNodeLabel(ctx, node);
        sb.Append($"<section data-flow-detail=\"{id}\" data-flow-diagram-id=\"{SvgHelper.Esc(diagramId)}\" data-flow-label=\"{SvgHelper.Esc(name)}\" data-flow-kind=\"{SvgHelper.Esc(node.Kind)}\" hidden>");
        sb.Append($"<h3>{SvgHelper.Esc(name)}</h3>");
        if (node.Task is { } taskId && ctx.Analysis.TasksById.TryGetValue(taskId, out var task))
        {
            var actor = ctx.Analysis.ActorsById.GetValueOrDefault(task.Actor)?.Name ?? task.Actor;
            sb.Append($"<p>{Editable(task.Summary, task.SourceFile, ["summary"], ctx.IsDevMode)}</p><dl class=\"flow-facts\">");
            AppendFlowFact(sb, "担当", SvgHelper.Esc(actor));
            AppendFlowFact(sb, "作業の種類", SvgHelper.Esc(FormatTaskKind(task.Kind)));
            if (task.Preconditions.Count > 0)
                AppendFlowFact(sb, "事前条件", RenderEditableList(task.Preconditions, task.SourceFile, ["preconditions"], ctx.IsDevMode));
            if (task.Outcomes.Count > 0)
            {
                var results = new StringBuilder("<ul class=\"plain\">");
                foreach (var outcome in task.Outcomes)
                {
                    var path = new[] { "outcomes", $"id={outcome.Id}" };
                    results.Append($"<li><b>{Editable(outcome.Name, task.SourceFile, [.. path, "name"], ctx.IsDevMode)}</b>");
                    if (outcome.Postconditions.Count > 0)
                        results.Append($"<div class=\"flow-outcome-postconditions\">{RenderEditableList(outcome.Postconditions, task.SourceFile, [.. path, "postconditions"], ctx.IsDevMode)}</div>");
                    results.Append("</li>");
                }
                AppendFlowFact(sb, "作業結果", results.Append("</ul>").ToString());
            }
            if (ctx.Analysis.SystemUseCaseByTaskId.TryGetValue(task.Id, out var useCase))
                AppendFlowFact(sb, "関連システム", $"<a href=\"{FlowSystemUseCaseLink(useCase)}\">{SvgHelper.Esc(useCase.Name)}</a>");
            if (task.Process is not null)
                AppendFlowFact(sb, "作業の詳細", $"<a href=\"#/business/tasks/{SvgHelper.Esc(task.Id)}\">手作業の流れを開く</a>");
            sb.Append("</dl>");
        }
        if (node.Postconditions.Count > 0)
            sb.Append($"<ul class=\"plain\">{string.Concat(node.Postconditions.Select(p => $"<li>{SvgHelper.Esc(p)}</li>"))}</ul>");
        sb.Append("<div data-flow-related hidden><h4>関連シナリオとテスト</h4><ul class=\"plain\"></ul></div>");
        sb.Append("</section>");
    }
}
