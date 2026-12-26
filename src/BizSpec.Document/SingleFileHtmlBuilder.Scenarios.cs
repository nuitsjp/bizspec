using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    // 業務、マニュアル作業、システムのシナリオページに共通する部分（ADR-125）。
    private static string[] ScenarioEditPath(TestSuite suite, Scenario scenario, string property) => suite is ManualTests
        ? ["process", "scenarios", $"id={scenario.Id}", property]
        : ["scenarios", $"id={scenario.Id}", property];

    private static BusinessTask TaskOf(HtmlRenderContext ctx, TestSuite suite) =>
        suite is ManualTests manual ? manual.Task : ctx.Analysis.TasksById[((SystemTests)suite).UseCase.Refines];

    private static List<BusinessNode> BusinessEndNodes(HtmlRenderContext ctx, BusinessUseCase useCase, BusinessScenario scenario)
    {
        var nodes = ctx.Analysis.GetBusinessGraph(useCase).Nodes;
        return ctx.Analysis.AnalyzeBusinessScenario(useCase, scenario).EndNodes
            .Distinct(StringComparer.Ordinal).Select(id => nodes[id]).ToList();
    }

    private static string ScenarioEnding(HtmlRenderContext ctx, TestSuite suite, Scenario scenario)
    {
        if (suite is not BusinessTests business)
            return TaskOf(ctx, suite).Outcomes.First(o => o.Id == ((SystemScenario)scenario).Outcome).Name;
        var ends = BusinessEndNodes(ctx, business.UseCase, (BusinessScenario)scenario);
        return string.Join("、", ends.Select(n => (n.Name ?? "—") + (n.Terminate ? "（全体終了）" : "")).DefaultIfEmpty("—"));
    }

    private static void AppendScenarioHeader(StringBuilder sb, HtmlRenderContext ctx, TestSuite suite, int index, string kind)
    {
        var test = suite.Cases[index];
        var sc = test.Scenario;
        string Edit(string text, string property) => Editable(text, suite.SourceFile, ScenarioEditPath(suite, sc, property), ctx.IsDevMode);

        sb.Append(RenderScenarioTopNav($"#{SvgHelper.Esc(suite.SpecRoute)}", ctx.IsDevMode ? null : suite.Name, index + 1, suite.Cases.Count,
            index > 0 ? $"#{SvgHelper.Esc(suite.Cases[index - 1].Route)}" : null,
            index + 1 < suite.Cases.Count ? $"#{SvgHelper.Esc(suite.Cases[index + 1].Route)}" : null));

        ctx.Executions.TryGetValue(test.Id, out var execution);
        sb.Append("<header class=\"hero\"><div class=\"sc-page-head\">");
        sb.Append($"<div><div class=\"eyebrow\">{SvgHelper.Esc(kind)}</div><h1>{Edit(sc.Name, "name")}</h1></div>");
        sb.Append($"<span class=\"end-badge\">{(suite is BusinessTests ? "終わり方" : "作業結果")}：{SvgHelper.Esc(ScenarioEnding(ctx, suite, sc))}</span></div>");
        sb.Append($"<div class=\"sc-test\"><span class=\"tc-id\">{SvgHelper.Esc(test.Id)}</span>{execution?.Badge}</div>");
        if (!string.IsNullOrWhiteSpace(execution?.Note))
            sb.Append($"<p class=\"execution-note\">実行時の備考　{SvgHelper.Esc(execution.Note)}</p>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\"><dl class=\"facts\">");
        sb.Append($"<dt>目的</dt><dd>{Edit(sc.Purpose, "purpose")}</dd>");
        sb.Append($"<dt>事前条件</dt><dd>{RenderScenarioPreconditions(suite, test, ctx.IsDevMode)}</dd>");
        var rules = sc switch
        {
            BusinessScenario { Rules.Count: > 0 } business => RenderBusinessScenarioRuleSummary(ctx, business),
            SystemScenario { Rules.Count: > 0 } system => RenderSystemScenarioRuleSummary(ctx, TaskOf(ctx, suite), system),
            _ => null
        };
        if (rules is not null) sb.Append($"<dt>確認する判断規則</dt><dd>{rules}</dd>");
        sb.Append("</dl>");
    }

    // 共通の事前条件は参照元のページで編集する。固有の条件は、元の並びの番号を編集先に使う。同じ文は編集できる固有の側だけを示す。
    private static string RenderScenarioPreconditions(TestSuite suite, TestCase test, bool isDevMode)
    {
        if (!isDevMode) return RenderEditableList(test.Preconditions, "", [], isDevMode: false);
        var path = ScenarioEditPath(suite, test.Scenario, "preconditions");
        var items = suite.CommonPreconditions.Except(test.Scenario.Preconditions, StringComparer.Ordinal).Select(SvgHelper.Esc)
            .Concat(test.Scenario.Preconditions.Select((text, i) => Editable(text, suite.SourceFile, [.. path, i.ToString()], true)))
            .ToList();
        return items.Count switch
        {
            0 => "—",
            1 => items[0],
            _ => $"<ul class=\"plain\">{string.Concat(items.Select(item => $"<li>{item}</li>"))}</ul>",
        };
    }

    private static void AppendScenarioResult(StringBuilder sb, HtmlRenderContext ctx, TestSuite suite, TestCase test)
    {
        var sc = test.Scenario;
        string ending;
        if (suite is BusinessTests business)
            ending = RenderBusinessEndingWithPostconditions(BusinessEndNodes(ctx, business.UseCase, (BusinessScenario)sc));
        else
        {
            var outcome = TaskOf(ctx, suite).Outcomes.First(o => o.Id == ((SystemScenario)sc).Outcome);
            ending = RenderSystemEndingWithPostconditions(outcome, outcome.Name);
        }
        sb.Append("<h2>期待結果と終わり方</h2><dl class=\"facts\">");
        sb.Append($"<dt>期待結果</dt><dd>{Editable(sc.Expected, suite.SourceFile, ScenarioEditPath(suite, sc, "expected"), ctx.IsDevMode)}</dd>");
        sb.Append($"<dt>終わり方</dt><dd>{ending}</dd></dl>");
        // 定義を渡していないときの不足は、確認事項にまとめて示す。
        if (ctx.Analysis.Concrete is { HasDefinitions: true } concrete)
        {
            sb.Append($"<section class=\"concrete-test\" data-case=\"{SvgHelper.Esc(sc.Id)}\">");
            RenderConcrete(sb, ctx, suite, sc, concrete.Cases[test.Id]);
            sb.Append("</section>");
        }
        sb.Append("</section>");
    }

    private static string RenderScenarioList(HtmlRenderContext ctx, TestSuite suite)
    {
        if (suite.Cases.Count == 0) return "<p class=\"note\">シナリオはまだ定義されていません。</p>";
        var business = suite is BusinessTests;
        return RenderTable(["シナリオ", "目的", business ? "終わり方" : "終わり方（作業結果）", .. TestStatusHeaders(ctx)],
            suite.Cases.Select(test =>
            {
                var sc = test.Scenario;
                var link = $"<a class=\"sc-link\" href=\"#{SvgHelper.Esc(test.Route)}\">{SvgHelper.Esc(sc.Name)} →</a>";
                if (business)
                    link += $"<br><a class=\"note-inline\" href=\"#{SvgHelper.Esc(suite.SpecRoute)}?scenario={SvgHelper.Esc(sc.Id)}\">図で経路を見る</a>";
                return (string[])[
                    link,
                    Editable(sc.Purpose, suite.SourceFile, ScenarioEditPath(suite, sc, "purpose"), ctx.IsDevMode),
                    $"<span class=\"nowrap\">{SvgHelper.Esc(ScenarioEnding(ctx, suite, sc))}</span>",
                    .. TestStatusCells(ctx, test)
                ];
            }), firstColName: true, cards: true);
    }

    private static IEnumerable<string> TestStatusHeaders(HtmlRenderContext ctx)
    {
        if (ctx.Analysis.Concrete is { HasDefinitions: true }) yield return "具体化";
        if (ctx.Results is not null) yield return "実テスト";
    }

    private static IEnumerable<string> TestStatusCells(HtmlRenderContext ctx, TestCase test)
    {
        if (ctx.Analysis.Concrete is { HasDefinitions: true } concrete)
            yield return $"<span class=\"nowrap\">{concrete.Cases[test.Id].Status}</span>";
        if (ctx.Results is not null) yield return ctx.Executions[test.Id].Badge;
    }
}
