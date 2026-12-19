using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    // 「テスト」章のトップページ：網羅状況サマリー、ビジネス・システムテスト一覧、対象外理由の一覧（ADR-63）
    private string RenderTestsOverview(HtmlRenderContext ctx)
    {
        var review = ctx.Analysis.GetCoverageReview();
        var productCov = review.Product;
        var diagnostics = ctx.Analysis.Diagnostics;

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<h1>テスト</h1>");
        sb.Append($"<p class=\"lead\">ビジネスユースケース {review.BusinessUseCases} 件、作業 {review.Tasks} 件、システムユースケース {review.SystemUseCases} 件、テストケース {review.Scenarios} 件</p>");
        sb.Append($"<p>構造検証　エラー {diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error)} 件、警告 {diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning)} 件、情報 {diagnostics.Count(d => d.Severity == DiagnosticSeverity.Info)} 件</p>");
        sb.Append("</header><section class=\"section\">");
        sb.Append(ctx.Results is null ? "<p class=\"note\">実テストの結果は取り込まれていません。</p>" : RenderExecutions(ctx, issuesOnly: false));
        if (ctx.Analysis.Concrete is { } concrete)
            sb.Append($"<p><a href=\"#/review?anchor=concrete\">具体化済み {concrete.Covered}/{concrete.Cases.Count} 件</a></p>");
        sb.Append("<h2>全体の網羅状況</h2>");
        if (review.Scenarios == 0)
            sb.Append("<p class=\"note\">テストケースがありません。シナリオを追加してください。</p>");
        sb.Append("<p>シナリオに記述した範囲を示します。実テストの合否は別に確認してください。</p>");
        var summaryRows = new List<string[]>
        {
            new[]
            {
                "全体（ビジネス＋システム）",
                FormatRatioBadge(productCov.CoveredTransitions, productCov.TotalTransitions),
                FormatPairRatioBadge(productCov.CoveredPairs, productCov.EffectiveTotalPairs, productCov.UncoveredPairs, productCov.ExcludedPairs),
            },
            new[]
            {
                "ビジネスレイヤー",
                FormatRatioBadge(productCov.BusinessLayer.CoveredTransitions, productCov.BusinessLayer.TotalTransitions),
                FormatPairRatioBadge(productCov.BusinessLayer.CoveredPairs, productCov.BusinessLayer.EffectiveTotalPairs, productCov.BusinessLayer.UncoveredPairs, productCov.BusinessLayer.ExcludedPairs),
            },
        };
        if (ctx.OrderedSystems.Count > 0)
        {
            summaryRows.Add([
                "システムレイヤー",
                FormatRatioBadge(productCov.SystemLayer.CoveredTransitions, productCov.SystemLayer.TotalTransitions),
                FormatPairRatioBadge(productCov.SystemLayer.CoveredPairs, productCov.SystemLayer.EffectiveTotalPairs, productCov.SystemLayer.UncoveredPairs, productCov.SystemLayer.ExcludedPairs),
            ]);
        }
        sb.Append(RenderTable(["対象", "単一遷移（0-switch）", "連続する2遷移（1-switch）"], summaryRows, firstColName: true));

        sb.Append(RenderTable(["横断指標", "確認状況", "未確認"], [
            Metric("作業結果網羅", review.CoveredOutcomes, review.TotalOutcomes, 0),
            Metric("入力チェック確認", review.CoveredChecks, review.TotalChecks, review.ExcludedChecks),
            Metric("判断規則確認", review.CoveredRules, review.TotalRules, review.ExcludedRules),
        ], firstColName: true));

        sb.Append($"<p><a href=\"#/review?anchor=prime-paths\">長い経路（プライムパス） · {PrimeStatus(ctx.Paths)} →</a></p>");
        sb.Append($"<h2>通常検査で未確認の項目（{review.Uncovered.Count} 件）</h2>");
        if (review.Uncovered.Count > 0)
        {
            sb.Append(RenderTable(["種別", "対象", "確認する項目"], review.Uncovered.Select(e => new[]
            {
                SvgHelper.Esc(e.Kind), IssueLink(e), SvgHelper.Esc(e.Item),
            }), firstColName: true));
        }
        else
        {
            sb.Append(review.Complete ? "<p>通常検査の対象に未確認の項目はありません。</p>" : "<p>評価対象がありません。</p>");
        }

        foreach (var group in ctx.Analysis.Tests.Suites.GroupBy(s => s.Heading))
        {
            sb.Append($"<h2>{SvgHelper.Esc(group.Key)}</h2>");
            sb.Append(RenderTable(["対象", "テストケース数", "網羅状況", "仕様ページ"], group.Select(suite => new[]
            {
                $"<a href=\"#{SvgHelper.Esc(suite.Route)}\">{SvgHelper.Esc(suite is SystemTests ? $"{suite.Target}：{suite.Name}" : suite.Name)}</a>",
                $"<span class=\"nowrap\">{suite.Cases.Count} 件</span>",
                FormatCoverageSummaryCell(suite.Coverage(ctx.Analysis), suite.Cases.Count),
                $"<a href=\"#{SvgHelper.Esc(suite.SpecRoute)}\">仕様を開く →</a>",
            }), firstColName: true));
        }

        sb.Append("<h2 data-anchor=\"sec-exclusions\">対象外・省略理由の一覧</h2>");
        sb.Append($"<p>網羅率の対象外 {review.Excluded.Count} 件、操作項目・画面遷移の省略 {review.Omissions.Count} 件</p>");
        if (review.Excluded.Count + review.Omissions.Count > 0)
        {
            sb.Append(RenderTable(["種別", "対象", "項目", "理由"],
                review.Excluded.Concat(review.Omissions).Select(e => new[]
                {
                    SvgHelper.Esc(e.Kind), IssueLink(e), SvgHelper.Esc(e.Item), SvgHelper.Esc(e.Reason!),
                }), firstColName: true));
        }
        if (review.LocalExclusions.Count > 0)
        {
            sb.Append("<details class=\"ref-fold\"><summary>ユーザーユースケースごとの対象外理由</summary>");
            sb.Append("<p>複数のユースケースが共有する遷移は、画面全体の確認状況に基づいて一度だけ集計します。</p>");
            sb.Append(RenderTable(["ユースケース", "連続する2遷移", "理由"],
                review.LocalExclusions.Select(e => new[] { IssueLink(e), SvgHelper.Esc(e.Item), SvgHelper.Esc(e.Reason!) })));
            sb.Append("</details>");
        }
        sb.Append("</section>");
        return sb.ToString();

        static string[] Metric(string name, int covered, int total, int excluded) =>
            [name, FormatPairRatioBadge(covered, total, total - covered, excluded), $"{total - covered} 件"];
    }

    private (string Header, string Cases) RenderTestSuite(HtmlRenderContext ctx, TestSuite suite)
    {
        var system = suite as SystemTests;
        var manual = suite as ManualTests;
        var task = system is null ? manual?.Task : ctx.Analysis.TasksById[system.UseCase.Refines];
        var ui = system is null ? null : ctx.Analysis.ResolveUi(system.System, system.UseCase);
        var rules = task?.DecisionTable is null ? null : ctx.DecisionRuleCoverage.ForTask(task.Id);
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append($"<div class=\"eyebrow\"><a href=\"#/tests\">テスト</a> / {SvgHelper.Esc(suite.Heading)}");
        if (system is not null) sb.Append($" / {SvgHelper.Esc(system.System.Name)}");
        sb.Append($"</div><h1>{SvgHelper.Esc(suite.Name)}</h1>");
        sb.Append($"<p class=\"lead\">仕様ページ：<a href=\"#{SvgHelper.Esc(suite.SpecRoute)}\">{SvgHelper.Esc(suite.Name)}</a> ／ {RenderCoverageBadges(suite.Coverage(ctx.Analysis), rules)}</p>");
        var header = sb.Append("</header>").ToString();
        sb.Clear().Append("<section class=\"section\">");
        if (suite.Cases.Count == 0)
            sb.Append("<p class=\"note\">テストケース（シナリオ）がまだ定義されていません。</p>");
        foreach (var test in suite.Cases)
        {
            var sc = test.Scenario;
            var route = ScenarioRoute(suite, test);
            sb.Append($"<div class=\"tc-card\" data-case=\"{SvgHelper.Esc(sc.Id)}\"><div class=\"tc-head\">");
            if (ctx.Executions.TryGetValue(test.Id, out var execution)) sb.Append(execution.Badge);
            sb.Append($"<h2 class=\"tc-title\"><a href=\"#{SvgHelper.Esc(route)}\">{SvgHelper.Esc(sc.Name)}</a></h2>");
            sb.Append($"<span class=\"tc-id\">{SvgHelper.Esc(test.Id)}</span></div>");
            if (!string.IsNullOrWhiteSpace(execution?.Note))
                sb.Append($"<p class=\"execution-note\">実行時の備考　{SvgHelper.Esc(execution.Note)}</p>");
            sb.Append("<dl class=\"facts\">");
            sb.Append($"<dt>目的</dt><dd>{(string.IsNullOrWhiteSpace(sc.Purpose) ? "—" : SvgHelper.Esc(sc.Purpose))}</dd>");
            sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(test.Preconditions, "", [], isDevMode: false)}</dd>");
            string ending;
            if (suite is BusinessTests business)
            {
                var scenario = (BusinessScenario)sc;
                if (scenario.Rules.Count > 0)
                    sb.Append($"<dt>確認する判断規則</dt><dd>{RenderBusinessScenarioRuleSummary(ctx, scenario)}</dd>");
                sb.Append("</dl>");
                var analysis = ctx.Analysis.AnalyzeBusinessScenario(business.UseCase, scenario);
                sb.Append(RenderBusinessScenarioStepsTable(ctx, business.UseCase, analysis));
                var graph = ctx.Analysis.GetBusinessGraph(business.UseCase);
                ending = RenderBusinessEndingWithPostconditions(analysis.EndNodes.Distinct(StringComparer.Ordinal)
                    .Select(id => graph.Nodes[id]).ToList());
            }
            else
            {
                var scenario = (SystemScenario)sc;
                if (scenario.Rules.Count > 0)
                    sb.Append($"<dt>確認する判断規則</dt><dd>{RenderSystemScenarioRuleSummary(ctx, task!, scenario)}</dd>");
                sb.Append("</dl>");
                if (ui is not null)
                    sb.Append(RenderScenarioScreenStepsTable(ctx, system!.System, ui, scenario, suite.SourceFile, isDevMode: false));
                else
                    sb.Append(RenderServiceScenarioStepsTable(manual is null
                        ? ctx.Analysis.GetServiceGraph(system!.UseCase)
                        : ctx.Analysis.GetManualProcessGraph(manual.Task), task!, scenario));
                var outcome = task!.Outcomes.First(o => o.Id == scenario.Outcome);
                ending = RenderSystemEndingWithPostconditions(outcome, outcome.Name);
            }
            sb.Append("<dl class=\"facts\">");
            sb.Append($"<dt>期待結果</dt><dd>{(string.IsNullOrWhiteSpace(sc.Expected) ? "—" : SvgHelper.Esc(sc.Expected))}</dd>");
            sb.Append($"<dt>終わり方</dt><dd>{ending}</dd></dl>");
            if (ctx.Analysis.Concrete is { } concrete)
                RenderConcrete(sb, ctx, test, concrete.Cases[test.Id]);
            sb.Append("</div>");
        }
        sb.Append("</section>");
        return (header, sb.ToString());
    }
}
