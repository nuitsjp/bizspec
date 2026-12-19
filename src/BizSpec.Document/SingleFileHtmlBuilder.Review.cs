using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using static BizSpec.Drawing.SvgHelper;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    private sealed record Execution(string Label, string Tone, string? Note = null)
    {
        public string Badge => $"<span class=\"execution {Tone}\">{Label}</span>";
    }

    private static Dictionary<string, Execution> IndexResults(TestVerificationReport? report)
    {
        Dictionary<string, Execution> results = new(StringComparer.Ordinal);
        if (report is null) return results;
        foreach (var e in report.Passed) results[e.Id] = new("合格", "good", e.Note);
        foreach (var e in report.Failed) results[e.Id] = new("失敗", "bad", e.Note);
        foreach (var e in report.Skipped) results[e.Id] = new("未実行", "neutral", e.Note);
        foreach (var e in report.Missing) results[e.Id] = new("結果なし", "attention");
        foreach (var e in report.Stale) results[e.Id] = new("再確認が必要", "attention", e.Note);
        foreach (var id in report.DuplicateIds) results[id] = new("結果が重複", "bad");
        return results;
    }

    private static string CaseLink(TestSuite suite, TestCase test) =>
        $"<a href=\"#{Esc(suite.Route)}?case={Uri.EscapeDataString(test.Scenario.Id)}\">{Esc(test.Scenario.Name)}</a>";

    private static string RuleLink(HtmlRenderContext ctx, BusinessTask task, string id, string name)
    {
        var route = ctx.Analysis.SystemUseCaseByTaskId.TryGetValue(task.Id, out var useCase)
            ? $"/systems/{useCase.SystemId}/use-cases/{useCase.Id}"
            : task.Process is not null ? $"/business/tasks/{task.Id}" : "/business";
        return $"<a href=\"#{Esc(route)}?anchor=rule-{Uri.EscapeDataString(task.Id + "/" + id)}\">{Esc(name)}</a>";
    }

    private static string IssueLink(ReviewItem item)
    {
        var query = item.Kind switch
        {
            "単一遷移" => "?transition=" + Uri.EscapeDataString(item.Id),
            "連続2遷移" => "?path=" + Uri.EscapeDataString(item.Id.Replace('/', ',')),
            "判断規則" => "?anchor=rule-" + Uri.EscapeDataString(item.Id),
            "入力チェック" or "画面遷移なし" => "?anchor=item-" + Uri.EscapeDataString(item.Id.Split('/')[0]),
            "作業結果" => "?anchor=outcome-" + Uri.EscapeDataString(item.Id),
            "操作項目なし" when item.Route.Contains("/screens/", StringComparison.Ordinal) => "?anchor=op-" + Uri.EscapeDataString(item.Id),
            _ => ""
        };
        return $"<a href=\"#{Esc(item.Route)}{query}\">{Esc(item.Target)}</a>";
    }

    private static string RenderExecutions(HtmlRenderContext ctx, bool issuesOnly)
    {
        if (ctx.Results is not { } results) return "";
        var rows = new List<string[]>();
        foreach (var suite in ctx.Analysis.Tests.Suites)
        {
            foreach (var test in suite.Cases)
            {
                var e = ctx.Executions[test.Id];
                if (issuesOnly && e.Tone == "good") continue;
                rows.Add([Esc(suite.Name), CaseLink(suite, test), e.Badge, Esc(e.Note ?? "")]);
            }
        }
        foreach (var item in results.Unexpected)
        {
            var duplicate = ctx.Executions.TryGetValue(item.Id, out var issue);
            var status = "<span class=\"execution bad\">仕様にない結果</span>";
            if (duplicate) status += " " + issue!.Badge;
            rows.Add(["—", Esc(item.Id), status, duplicate ? "" : Esc(item.Note ?? "")]);
        }
        if (rows.Count == 0 && issuesOnly) return "";
        var title = issuesOnly ? "確認が必要な実テスト" : "実テストの結果";
        var sb = new StringBuilder($"<h2 data-anchor=\"executions\">{title}</h2>");
        if (results.Stale.Count != 0)
            sb.Append("<p>「再確認が必要」は、実行時と現在のテスト仕様が異なるケースです。現在の手順と期待結果でテストをやり直してください。</p>");
        sb.Append(RenderTable(["対象", "テストケース", "実テスト", "備考"], rows));
        return sb.ToString();
    }

    private string RenderDashboard(HtmlRenderContext ctx)
    {
        var model = ctx.Model;
        var review = ctx.Analysis.GetCoverageReview();
        var warnings = ctx.Analysis.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
        var results = ctx.Results;
        var open = review.Uncovered.Count;
        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\"><div class=\"eyebrow\">概要</div>");
        sb.Append($"<h1>{Editable(model.Manifest.Name, model.Manifest.SourceFile, ["name"], ctx.IsDevMode)}</h1>");
        if (ctx.IsDevMode || !string.IsNullOrWhiteSpace(model.Manifest.Summary))
            sb.Append($"<p class=\"lead\">{Editable(model.Manifest.Summary, model.Manifest.SourceFile, ["summary"], ctx.IsDevMode)}</p>");
        sb.Append("</header><div class=\"metrics\">");
        void Metric(string route, string name, string value, string note, string tone) =>
            sb.Append($"<a class=\"metric {tone}\" href=\"#{route}\"><span>{name}</span><strong>{value}</strong><small>{note}</small></a>");
        Metric("/review", "構造検証", warnings == 0 ? "問題なし" : $"警告 {warnings} 件",
            $"情報 {ctx.Analysis.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Info)} 件", warnings == 0 ? "good" : "attention");
        var systemCases = ctx.Analysis.Tests.Suites.OfType<SystemTests>().Sum(suite => suite.Cases.Count);
        Metric("/tests", "シナリオ", $"{review.Scenarios} 件", $"業務 {review.Scenarios - systemCases} 件 · システム {systemCases} 件", "");
        Metric("/review?anchor=uncovered", "通常検査で未確認", review.Product.TotalTransitions == 0 && open == 0 ? "評価対象なし" : $"{open} 件",
            $"対象外 {review.Excluded.Count} 件 · 省略 {review.Omissions.Count} 件", review.Complete ? "good" : "attention");
        if (ctx.Analysis.Concrete is { } concrete)
            Metric("/review?anchor=concrete", "具体的なテスト仕様", $"{concrete.Covered}/{concrete.Cases.Count} 件",
                $"未作成・確認漏れ {concrete.Cases.Count - concrete.Covered} 件", concrete.Complete ? "good" : "attention");
        if (results is null) Metric("/tests", "実テスト", "結果未取込", "テスト仕様を確認", "neutral");
        else Metric("/tests?anchor=executions", "実テスト",
            results.Expected.Count == 0 ? "対象なし" : $"{results.Passed.Count} / {results.Expected.Count} 件合格",
            results.IsSuccess ? "全件合格" : "結果の確認が必要です", results.IsSuccess ? "good" : "bad");
        sb.Append("</div>");
        sb.Append(RenderCoverageStrip(ctx, review));
        if (ctx.Changes is { } changes)
            sb.Append($"<a class=\"change-link\" href=\"#/review?anchor=changes\"><strong>前版からの変更</strong><span>{ChangeSummary(changes)}</span><span aria-hidden=\"true\">→</span></a>");
        if (warnings > 0 || !review.Complete || results is { IsSuccess: false } || ctx.Analysis.Concrete is { Complete: false })
        {
            sb.Append("<div class=\"review-callout\"><a href=\"#/review\">確認が必要な事項を見る →</a>");
            if (ctx.Analysis.Concrete is { Complete: false } gaps)
                sb.Append($"<p><a href=\"#/review?anchor=concrete\">具体的なテスト仕様に未作成・確認漏れが {gaps.Cases.Count - gaps.Covered} 件あります。</a></p>");
            if (open > 0) sb.Append($"<p>{IssueLink(review.Uncovered[0])} に未確認の項目があります。</p>");
            if (results is not null)
            {
                var issues = ctx.Analysis.Tests.Suites.SelectMany(s => s.Cases.Select(t => (Suite: s, Test: t)))
                    .Where(pair => ctx.Executions[pair.Test.Id].Tone != "good");
                foreach (var (suite, test) in issues.Take(3))
                    sb.Append($"<p>{ctx.Executions[test.Id].Badge} {CaseLink(suite, test)}</p>");
                if (results.Unexpected.Count > 0) sb.Append($"<p>仕様にない結果が {results.Unexpected.Count} 件あります。</p>");
            }
            sb.Append("</div>");
        }
        sb.Append("<section class=\"section\"><h2>業務一覧</h2>");
        if (ctx.OrderedBucs.Count == 0) sb.Append("<p>業務はまだ定義されていません。</p>");
        foreach (var b in ctx.OrderedBucs)
        {
            var href = $"#/business/use-cases/{Esc(b.Id)}";
            sb.Append($"<a class=\"business-row\" href=\"{href}\"><strong>{Esc(b.Name)}</strong><span>{Esc(b.Summary)}</span><small>{b.Scenarios.Count} シナリオ</small></a>");
        }
        sb.Append("</section><section class=\"section\"><h2>業務の全体像</h2>");
        sb.Append(RenderDiagramCard($"uc {model.Manifest.Name}", _useCaseDiagram.Render(model), ""));
        return sb.Append("</section>").ToString();
    }

    private static string PrimeStatus(PathEvaluation? paths) => paths switch
    {
        not { IncludesPrimePaths: true } => "未評価",
        { LimitReached: true } => "探索上限に到達",
        { PrimePaths.Count: 0 } => "対象なし",
        _ => $"{paths.PrimePaths.Count - paths.UncoveredPrimePaths} / {paths.PrimePaths.Count}",
    };

    private static string RenderCoverageStrip(HtmlRenderContext ctx, CoverageReview review)
    {
        var sb = new StringBuilder("<section class=\"coverage-strip\" aria-label=\"シナリオで確認した範囲\">");
        void Count(string label, int covered, int total)
        {
            var text = total == 0 ? "対象なし" : $"{covered} / {total}";
            var tone = total == 0 ? "neutral" : covered == total ? "good" : "attention";
            sb.Append($"<a class=\"{tone}\" href=\"#/tests\"><span>{label}</span><strong>{text}</strong></a>");
        }
        var product = review.Product;
        Count("遷移", product.CoveredTransitions, product.TotalTransitions);
        Count("連続する2遷移", product.CoveredPairs, product.EffectiveTotalPairs);
        Count("作業結果", review.CoveredOutcomes, review.TotalOutcomes);
        Count("入力チェック", review.CoveredChecks, review.TotalChecks);
        Count("判断規則", review.CoveredRules, review.TotalRules);
        var tone = ctx.Paths switch
        {
            not { IncludesPrimePaths: true } => "neutral",
            { LimitReached: true } or { UncoveredPrimePaths: > 0 } => "attention",
            { PrimePaths.Count: 0 } => "neutral",
            _ => "good",
        };
        sb.Append($"<a class=\"{tone}\" href=\"#/review?anchor=prime-paths\"><span>長い経路 ↗</span><strong>{PrimeStatus(ctx.Paths)}</strong></a>");
        return sb.Append("</section>").ToString();
    }

    private static string RenderPrimePaths(HtmlRenderContext ctx)
    {
        var sb = new StringBuilder($"<h2 data-anchor=\"prime-paths\">長い経路（プライムパス） · {PrimeStatus(ctx.Paths)}</h2>");
        if (ctx.Paths is not { IncludesPrimePaths: true } paths)
        {
            sb.Append("<p>通常検査を通っても、離れた分岐の組み合わせが抜けることがあります。</p>");
            if (ctx.IsDevMode)
                sb.Append("<a class=\"review-action\" href=\"/?prime-paths=1#/review?anchor=prime-paths\" target=\"_blank\" rel=\"noopener\">長い経路を検査する（別タブ） ↗</a>");
            else
                sb.Append("<p>確認するには、仕様書を書き出すときに <code>--prime-paths</code> を指定してください。</p>");
            return sb.ToString();
        }
        if (paths.LimitReached)
            return sb.Append("<p>検査を完了できませんでした。フローを分けて再度検査してください。</p>").ToString();
        else if (paths.PrimePaths.Count > 0 && paths.UncoveredPrimePaths == 0)
            sb.Append("<p class=\"coverage-complete\">対象の長い経路はすべてシナリオで確認済みです。</p>");
        var missing = paths.UncoveredPrimePaths;
        if (missing > 0) sb.Append($"<p>未確認の経路は {missing} 件です。経路を開くと、通る順に遷移を確認できます。</p>");
        foreach (var path in paths.PrimePaths.Where(p => !p.Covered))
        {
            var route = $"{path.Route}?path={Uri.EscapeDataString(string.Join(',', path.Path))}";
            var last = path.Labels[path.Path[^1]];
            sb.Append($"<details class=\"ref-fold prime-gap\"><summary>{Esc(path.Target)} · {Esc(last)}（{path.Path.Length} 遷移）</summary><ol>");
            foreach (var id in path.Path)
                sb.Append($"<li>{Esc(path.Labels[id])}</li>");
            sb.Append($"</ol><a href=\"#{Esc(route)}\">未確認の経路を図で確認する →</a></details>");
        }
        return sb.ToString();
    }

    private static string RenderReview(HtmlRenderContext ctx)
    {
        var review = ctx.Analysis.GetCoverageReview();
        var sb = new StringBuilder("<header class=\"hero\"><h1>確認事項</h1><nav class=\"review-links\" aria-label=\"確認事項の目次\">");
        if (ctx.Results is { } results && (ctx.Executions.Values.Any(e => e.Tone != "good") || results.Unexpected.Count > 0))
            sb.Append("<a href=\"#/review?anchor=executions\">実テストの問題</a>");
        if (ctx.Analysis.Concrete is { } tests)
            sb.Append($"<a href=\"#/review?anchor=concrete\">具体的なテスト仕様 · 未作成・確認漏れ {tests.Cases.Count - tests.Covered} 件</a>");
        if (ctx.Changes is not null) sb.Append("<a href=\"#/review?anchor=changes\">前版からの変更</a>");
        if (ctx.Analysis.Diagnostics.Count != 0) sb.Append("<a href=\"#/review?anchor=diagnostics\">構造検証の指摘</a>");
        sb.Append($"<a href=\"#/review?anchor=uncovered\">通常検査で未確認 {review.Uncovered.Count} 件</a>");
        sb.Append($"<a href=\"#/review?anchor=prime-paths\">長い経路 · {PrimeStatus(ctx.Paths)}</a>");
        sb.Append("<a href=\"#/review?anchor=exclusions\">対象外・省略理由</a></nav></header>");
        if (ctx.Analysis.Concrete is { } concrete)
        {
            sb.Append($"<h2 data-anchor=\"concrete\">具体化済み {concrete.Covered}/{concrete.Cases.Count} 件</h2>");
            var gaps = concrete.Cases.Values.Where(c => c.Missing.Length != 0).Select(c => new[]
            {
                $"<a href=\"{TestLink(c.Id)}\">{Esc(c.Id)}</a>", c.Status, string.Join("<br>", c.Missing.Select(Esc))
            }).ToList();
            if (gaps.Count != 0) sb.Append(RenderTable(["ケース", "状態", "不足している確認"], gaps));
        }
        sb.Append(RenderExecutions(ctx, issuesOnly: true));
        if (ctx.Changes is { } changes) sb.Append(RenderChanges(ctx, changes));
        var diagnostics = ctx.Analysis.Diagnostics.Select(d =>
        {
            var link = ProjectDiagnosticForUi(d, ctx.Model);
            var query = link.Anchor is null ? "" : "?anchor=" + Uri.EscapeDataString(link.Anchor);
            return new[] { d.Severity == DiagnosticSeverity.Warning ? "警告" : "情報",
                link.Route is null ? "" : $"<a href=\"#{Esc(link.Route)}{query}\">{Esc(link.Label ?? "仕様を開く")}</a>", Esc(link.Message) };
        }).ToList();
        if (diagnostics.Count != 0)
        {
            sb.Append("<h2 data-anchor=\"diagnostics\">構造検証の指摘</h2>");
            sb.Append(RenderTable(["種別", "対象", "内容"], diagnostics));
        }
        sb.Append($"<h2 data-anchor=\"uncovered\">通常検査で未確認の項目（{review.Uncovered.Count} 件）</h2>");
        if (review.Uncovered.Count == 0)
            sb.Append(review.Complete ? "<p class=\"coverage-complete\">通常検査の対象に未確認の項目はありません。</p>" : "<p>評価対象がありません。業務の流れとシナリオを記述してください。</p>");
        else
        {
            sb.Append(RenderTable(["種別", "対象", "確認する項目"], review.Uncovered.Select(e => new[] { Esc(e.Kind), IssueLink(e), Esc(e.Item) })));
        }
        sb.Append(RenderPrimePaths(ctx));
        if (ctx.Paths is { } paths) sb.Append(RenderSuggestions(ctx, review, paths));
        sb.Append("<h2 data-anchor=\"exclusions\">対象外・省略理由</h2>");
        sb.Append($"<p>網羅率の対象外 {review.Excluded.Count} 件、操作項目・画面遷移の省略 {review.Omissions.Count} 件</p>");
        if (review.Excluded.Count + review.Omissions.Count > 0)
            sb.Append(RenderTable(["種別", "対象", "項目", "理由"], review.Excluded.Concat(review.Omissions)
                .Select(e => new[] { Esc(e.Kind), IssueLink(e), Esc(e.Item), Esc(e.Reason ?? "") })));
        if (review.LocalExclusions.Count > 0)
        {
            sb.Append($"<details class=\"ref-fold\"><summary>ユースケース内だけで対象外にした組（{review.LocalExclusions.Count} 件）</summary>");
            sb.Append("<p>画面を共有する別のユースケースで通れることがあるため、全体の網羅率では画面遷移の定義に従って集計します。</p>");
            sb.Append(RenderTable(["ユースケース", "連続する2遷移", "理由"], review.LocalExclusions
                .Select(e => new[] { IssueLink(e), Esc(e.Item), Esc(e.Reason ?? "") })));
            sb.Append("</details>");
        }
        return sb.ToString();
    }

    private static string RenderSuggestions(HtmlRenderContext ctx, CoverageReview review, PathEvaluation paths)
    {
        var sb = new StringBuilder();
        if (paths.Suggestions.Count > 0)
            sb.Append("<h2>シナリオの経路候補</h2><p>業務上この経路を通れるか確認してください。候補はシナリオに追加するまで確認済みになりません。</p>");
        foreach (var suggestion in paths.Suggestions)
        {
            var ids = suggestion.Covered;
            var suite = suggestion.Suite;
            var outcome = review.Uncovered.FirstOrDefault(item => item.Kind == "作業結果" &&
                item.Route == suite.SpecRoute && item.Id == suggestion.Outcome);
            var link = $"{suite.SpecRoute}?path={Uri.EscapeDataString(string.Join(',', suggestion.Path))}";
            var target = suite is SystemTests ? suite.Target : suite is ManualTests ? "手作業" : "業務";
            sb.Append($"<section class=\"suggestion\"><div class=\"eyebrow\">{Esc(target)} · シナリオの経路候補</div>");
            sb.Append($"<h3>{Esc(suite.Name)}{(outcome is null ? "" : $"（{Esc(outcome.Item)}）")}</h3>");
            var covered = new List<string>();
            foreach (var group in ids.GroupBy(p => p.Length switch { 1 => "単一遷移", 2 => "連続する2遷移", _ => "長い経路" }))
                covered.Add($"{group.Key} {group.Count()} 件");
            sb.Append($"<p>この経路で確認できる項目は{string.Join("、", covered)}");
            if (outcome is not null) sb.Append("、作業結果 1 件");
            sb.Append($"です。</p><a href=\"#{Esc(link)}\">経路を図で確認する →</a>");
            if (ctx.IsDevMode)
            {
                sb.Append("<details class=\"ref-fold\"><summary>シナリオの記述例</summary>");
                sb.Append("<p>前提条件や入力値、期待結果を補ってください。</p>");
                sb.Append($"<pre>path: [{Esc(string.Join(", ", suggestion.Path))}]");
                if (suggestion.Outcome is not null) sb.Append($"\noutcome: {Esc(suggestion.Outcome)}");
                sb.Append("</pre></details>");
            }
            sb.Append("</section>");
        }
        if (paths.LimitReached) sb.Append("<p>探索の上限に達したため、一部の経路だけを表示しています。</p>");
        if (paths.Unresolved.Count != 0) sb.Append("<p>候補が見つからない項目があります。業務の範囲と対象外の理由を確認してください。</p>");
        return sb.ToString();
    }
}
