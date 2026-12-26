using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    // 「テスト」章：網羅状況サマリー、全テストケースの一覧、対象外理由の一覧（ADR-63、ADR-125）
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
        sb.Append(ctx.Results is null ? "<p class=\"note\">実テストの結果は取り込まれていません。</p>"
            : "<p><a href=\"#/tests?anchor=executions\">実テストの結果を見る</a></p>");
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

        sb.Append(RenderTestCases(ctx));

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

    private static string RenderTestCases(HtmlRenderContext ctx)
    {
        var results = ctx.Results;
        List<string> headers = ["テストケース", "対象", .. TestStatusHeaders(ctx)];
        if (results is not null) headers.Add("備考");
        var rows = new List<string[]>();
        foreach (var suite in ctx.Analysis.Tests.Suites)
            foreach (var test in suite.Cases)
            {
                List<string> row = [
                    $"{CaseLink(test)}<br><span class=\"tc-id\">{SvgHelper.Esc(test.Id)}</span>",
                    $"<span class=\"note-inline\">{SvgHelper.Esc(suite is SystemTests ? suite.Target : suite is ManualTests ? "マニュアル作業" : "業務")}</span><br><a href=\"#{SvgHelper.Esc(suite.SpecRoute)}\">{SvgHelper.Esc(suite.Name)}</a>",
                    .. TestStatusCells(ctx, test)];
                if (results is not null) row.Add(SvgHelper.Esc(ctx.Executions[test.Id].Note ?? ""));
                rows.Add([.. row]);
            }
        if (results is not null)
            foreach (var (id, status, note) in UnexpectedResults(ctx, results))
            {
                List<string> row = [id, "—"];
                if (ctx.Analysis.Concrete is { HasDefinitions: true }) row.Add("—");
                rows.Add([.. row, status, note]);
            }
        var anchor = results is null ? "" : " data-anchor=\"executions\"";
        return $"<h2{anchor}>テストケース一覧</h2>" + (results is { Stale.Count: > 0 } ? StaleResultNote : "") +
            (rows.Count == 0 ? "<p class=\"note\">シナリオはまだ定義されていません。</p>" : RenderTable(headers, rows, firstColName: true, cards: true));
    }
}
