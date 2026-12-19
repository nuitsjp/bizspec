using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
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
            return $"{head}<br><span class=\"note-inline\">事後条件：{SvgHelper.Esc(outcome.Postconditions[0].Text)}</span>";
        }
        var items = string.Concat(outcome.Postconditions.Select(p => $"<li>{SvgHelper.Esc(p.Text)}</li>"));
        return $"{head}<div class=\"note-inline\">事後条件：</div><ul class=\"post-sub\">{items}</ul>";
    }
}
