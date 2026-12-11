using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

public sealed partial class SingleFileHtmlBuilder
{
    // 「テスト」章のトップページ：網羅状況サマリー、ビジネス・システムテスト一覧、対象外理由の一覧（ADR-63）
    private string RenderTestsOverview(HtmlRenderContext ctx)
    {
        var model = ctx.Model;
        var productCov = ctx.Analysis.GetProductCoverage();
        var inputCov = ctx.InputCoverage;
        var ruleCov = ctx.DecisionRuleCoverage;

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<h1>テスト</h1>");
        sb.Append("<p class=\"lead\">合意した業務とシステムのモデルから決定論的に導出したテスト仕様と、テストの網羅状況・対象外理由の一覧です。</p>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");

        // 1. テスト十分性の集計
        sb.Append("<h2>全体の網羅状況</h2>");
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

        var crossRows = new List<string[]>();
        if (inputCov is { Entries.Count: > 0 })
        {
            var uncovered = inputCov.EffectiveTotal - inputCov.Covered;
            crossRows.Add([
                "入力チェック確認",
                FormatPairRatioBadge(inputCov.Covered, inputCov.EffectiveTotal, uncovered, inputCov.Excluded),
                $"全 {inputCov.Entries.Count} 件（確認済み {inputCov.Covered}・対象外 {inputCov.Excluded}・未確認 {uncovered}）",
            ]);
        }
        if (ruleCov.Entries.Count > 0)
        {
            crossRows.Add([
                "判断規則確認",
                FormatPairRatioBadge(ruleCov.Covered, ruleCov.EffectiveTotal, ruleCov.Uncovered, ruleCov.Excluded),
                $"全 {ruleCov.Entries.Count} 件（確認済み {ruleCov.Covered}・対象外 {ruleCov.Excluded}・未確認 {ruleCov.Uncovered}）",
            ]);
        }
        if (crossRows.Count > 0)
        {
            sb.Append(RenderTable(["横断指標", "確認状況", "内訳"], crossRows, firstColName: true));
        }

        // 2. ビジネスユースケーステスト一覧
        sb.Append("<h2>ビジネスユースケーステスト</h2>");
        if (ctx.OrderedBucs.Count == 0)
        {
            sb.Append("<p class=\"note\">ビジネスユースケースはまだ定義されていません。</p>");
        }
        else
        {
            sb.Append(RenderTable(
                ["ビジネスユースケース", "テストケース数", "網羅状況", "仕様ページ"],
                ctx.OrderedBucs.Select(b =>
                {
                    var (cov, _) = ctx.Analysis.GetBusinessCoverage(b);
                    return new[]
                    {
                        $"<a href=\"#/tests/business/{SvgHelper.Esc(b.Id)}\">{SvgHelper.Esc(b.Name)}</a>",
                        $"<span class=\"nowrap\">{b.Scenarios.Count} 件</span>",
                        FormatCoverageSummaryCell(cov, b.Scenarios.Count),
                        $"<a href=\"#/business/use-cases/{SvgHelper.Esc(b.Id)}\">仕様を開く →</a>",
                    };
                }),
                firstColName: true));
        }

        // 3. システムユースケーステスト一覧
        if (ctx.OrderedSystems.Count > 0)
        {
            sb.Append("<h2>システムユースケーステスト</h2>");
            var sucRows = new List<string[]>();
            foreach (var sys in ctx.OrderedSystems)
            {
                foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
                {
                    var (cov, _) = ctx.Analysis.GetSystemCoverage(sys, suc);
                    sucRows.Add([
                        SvgHelper.Esc(sys.Name),
                        $"<a href=\"#/tests/systems/{SvgHelper.Esc(sys.Id)}/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(suc.Name)}</a>",
                        $"<span class=\"nowrap\">{(suc.Kind == "service" ? "自動処理" : "ユーザー操作")}</span>",
                        $"<span class=\"nowrap\">{suc.Scenarios.Count} 件</span>",
                        FormatCoverageSummaryCell(cov, suc.Scenarios.Count),
                        $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}\">仕様を開く →</a>",
                    ]);
                }
            }
            if (sucRows.Count == 0)
            {
                sb.Append("<p class=\"note\">システムユースケースはまだ定義されていません。</p>");
            }
            else
            {
                sb.Append(RenderTable(["システム", "システムユースケース", "種別", "テストケース数", "網羅状況", "仕様ページ"], sucRows, firstColName: true));
            }
        }

        // 4. 対象外・省略理由の一覧（モデル全体を集約して関係者が一箇所で合意できるようにする）
        sb.Append("<h2 data-anchor=\"sec-exclusions\">対象外・省略理由の一覧</h2>");
        var exclusionRows = CollectExclusionRows(ctx);
        if (exclusionRows.Count == 0)
        {
            sb.Append("<p class=\"note\">対象外または省略理由が宣言された項目はありません。</p>");
        }
        else
        {
            sb.Append("<p class=\"note\">シナリオで確かめない経路・入力チェック・判断規則、および画面項目・画面遷移の省略理由の一覧です。</p>");
            sb.Append(RenderTable(["種別", "対象", "項目", "理由"], exclusionRows, firstColName: true));
        }

        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderBusinessTestsPage(HtmlRenderContext ctx, BusinessUseCase buc)
    {
        var graph = ctx.Analysis.GetBusinessGraph(buc);
        var (coverage, _) = ctx.Analysis.GetBusinessCoverage(buc);

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append("<div class=\"eyebrow\"><a href=\"#/tests\">テスト</a> / ビジネスユースケーステスト</div>");
        sb.Append($"<h1>{SvgHelper.Esc(buc.Name)}</h1>");
        sb.Append($"<p class=\"lead\">仕様ページ：<a href=\"#/business/use-cases/{SvgHelper.Esc(buc.Id)}\">{SvgHelper.Esc(buc.Name)}</a> ／ {RenderCoverageBadges(coverage)}</p>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        if (buc.Scenarios.Count == 0)
        {
            sb.Append("<p class=\"note\">このビジネスユースケースにはテストケース（シナリオ）がまだ定義されていません。</p>");
        }
        else
        {
            foreach (var sc in buc.Scenarios)
            {
                var analysis = ctx.Analysis.AnalyzeBusinessScenario(buc, sc);
                var caseId = $"business/{buc.Id}/{sc.Id}";
                var scHref = $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}";
                var distinctEnds = analysis.EndNodes
                    .Distinct(StringComparer.Ordinal)
                    .Select(id => graph.Nodes.TryGetValue(id, out var n) ? n : null)
                    .Where(n => n is not null)
                    .ToList();

                sb.Append("<div class=\"tc-card\">");
                sb.Append("<div class=\"tc-head\">");
                sb.Append($"<h2 class=\"tc-title\"><a href=\"{scHref}\">{SvgHelper.Esc(sc.Name)}</a></h2>");
                sb.Append($"<span class=\"tc-id\">{SvgHelper.Esc(caseId)}</span>");
                sb.Append("</div>");

                sb.Append("<dl class=\"facts\">");
                sb.Append($"<dt>目的</dt><dd>{(string.IsNullOrWhiteSpace(sc.Purpose) ? "—" : SvgHelper.Esc(sc.Purpose))}</dd>");
                sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(sc.Preconditions, "", [], isDevMode: false)}</dd>");
                if (sc.Rules.Count > 0)
                {
                    sb.Append($"<dt>確認する判断規則</dt><dd>{RenderBusinessScenarioRuleSummary(ctx, sc)}</dd>");
                }
                sb.Append("</dl>");

                sb.Append(RenderBusinessScenarioStepsTable(ctx, buc, analysis));

                sb.Append("<dl class=\"facts\">");
                sb.Append($"<dt>期待結果</dt><dd>{(string.IsNullOrWhiteSpace(sc.Expected) ? "—" : SvgHelper.Esc(sc.Expected))}</dd>");
                sb.Append($"<dt>終わり方</dt><dd>{RenderBusinessEndingWithPostconditions(distinctEnds!)}</dd>");
                sb.Append("</dl>");
                sb.Append("</div>");
            }
        }
        sb.Append("</section>");
        return sb.ToString();
    }

    private string RenderSystemTestsPage(HtmlRenderContext ctx, SystemDefinition sys, SystemUseCase suc)
    {
        var task = ctx.Analysis.TasksById[suc.Refines];
        var (coverage, _) = ctx.Analysis.GetSystemCoverage(sys, suc);
        var taskRuleCov = task.DecisionTable is not null ? ctx.DecisionRuleCoverage.ForTask(task.Id) : null;
        var targetUi = ctx.Analysis.ResolveUi(sys, suc);

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append($"<div class=\"eyebrow\"><a href=\"#/tests\">テスト</a> / システムユースケーステスト / {SvgHelper.Esc(sys.Name)}</div>");
        sb.Append($"<h1>{SvgHelper.Esc(suc.Name)}</h1>");
        sb.Append($"<p class=\"lead\">仕様ページ：<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(suc.Name)}</a> ／ {RenderCoverageBadges(coverage, taskRuleCov)}</p>");
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        if (suc.Scenarios.Count == 0)
        {
            sb.Append("<p class=\"note\">このシステムユースケースにはテストケース（シナリオ）がまだ定義されていません。</p>");
        }
        else
        {
            foreach (var sc in suc.Scenarios)
            {
                var caseId = $"{sys.Id}/{suc.Id}/{sc.Id}";
                var scHref = $"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}";
                var outcomeObj = task.Outcomes.FirstOrDefault(o => string.Equals(o.Id, sc.Outcome, StringComparison.Ordinal));
                var ocName = outcomeObj?.Name ?? sc.Outcome;

                sb.Append("<div class=\"tc-card\">");
                sb.Append("<div class=\"tc-head\">");
                sb.Append($"<h2 class=\"tc-title\"><a href=\"{scHref}\">{SvgHelper.Esc(sc.Name)}</a></h2>");
                sb.Append($"<span class=\"tc-id\">{SvgHelper.Esc(caseId)}</span>");
                sb.Append("</div>");

                sb.Append("<dl class=\"facts\">");
                sb.Append($"<dt>目的</dt><dd>{(string.IsNullOrWhiteSpace(sc.Purpose) ? "—" : SvgHelper.Esc(sc.Purpose))}</dd>");
                sb.Append($"<dt>事前条件</dt><dd>{RenderEditableList(sc.Preconditions, "", [], isDevMode: false)}</dd>");
                if (sc.Rules.Count > 0 && task.DecisionTable is not null)
                {
                    sb.Append($"<dt>確認する判断規則</dt><dd>{RenderSystemScenarioRuleSummary(task, sc)}</dd>");
                }
                sb.Append("</dl>");

                if (suc.Kind == "user" && targetUi is not null)
                {
                    sb.Append(RenderScenarioScreenStepsTable(ctx, sys, targetUi, sc, suc.SourceFile, isDevMode: false));
                }
                else if (suc.Kind == "service")
                {
                    sb.Append(RenderServiceScenarioStepsTable(ctx, suc, task, sc));
                }

                sb.Append("<dl class=\"facts\">");
                sb.Append($"<dt>期待結果</dt><dd>{(string.IsNullOrWhiteSpace(sc.Expected) ? "—" : SvgHelper.Esc(sc.Expected))}</dd>");
                sb.Append($"<dt>終わり方</dt><dd>{RenderSystemEndingWithPostconditions(outcomeObj, ocName)}</dd>");
                sb.Append("</dl>");
                sb.Append("</div>");
            }
        }
        sb.Append("</section>");
        return sb.ToString();
    }

    private static List<string[]> CollectExclusionRows(HtmlRenderContext ctx)
    {
        var rows = new List<string[]>();

        // 1. ビジネスユースケースの連続2遷移対象外
        foreach (var buc in ctx.OrderedBucs)
        {
            var (cov, _) = ctx.Analysis.GetBusinessCoverage(buc);
            var route = $"#/business/use-cases/{SvgHelper.Esc(buc.Id)}";
            foreach (var p in cov.Pairs)
            {
                if (p.Status != PairCoverageStatus.Excluded) continue;
                rows.Add([
                    "<span class=\"nowrap\">連続2遷移（ビジネス）</span>",
                    $"<a href=\"{route}\">{SvgHelper.Esc(buc.Name)}</a>",
                    SvgHelper.Esc($"{p.FirstLabel} → {p.SecondLabel}"),
                    SvgHelper.Esc(p.ExclusionReason ?? ""),
                ]);
            }
        }

        // 2. システムユースケースの連続2遷移対象外
        foreach (var sys in ctx.OrderedSystems)
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                var (cov, _) = ctx.Analysis.GetSystemCoverage(sys, suc);
                var route = $"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}";
                foreach (var p in cov.Pairs)
                {
                    if (p.Status != PairCoverageStatus.Excluded) continue;
                    rows.Add([
                        "<span class=\"nowrap\">連続2遷移（システム）</span>",
                        $"<a href=\"{route}\">{SvgHelper.Esc(suc.Name)}</a>",
                        SvgHelper.Esc($"{p.FirstLabel} → {p.SecondLabel}"),
                        SvgHelper.Esc(p.ExclusionReason ?? ""),
                    ]);
                }
            }

            // 3. UI全体の連続2遷移対象外（UI定義に明示されたもの）と画面遷移の no_operation_item / 画面項目の no_transition
            foreach (var ui in sys.UserInterfaces.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                var uiRoute = $"#/systems/{SvgHelper.Esc(sys.Id)}/ui/{SvgHelper.Esc(ui.Id)}";
                var (uiCov, _) = ctx.Analysis.GetUiCoverage(sys, ui);
                foreach (var p in uiCov.Coverage.Pairs)
                {
                    if (p.Status != PairCoverageStatus.Excluded || !p.ExclusionIndex.HasValue) continue;
                    rows.Add([
                        "<span class=\"nowrap\">連続2遷移（UI全体）</span>",
                        $"<a href=\"{uiRoute}\">{SvgHelper.Esc(ui.Name)}</a>",
                        SvgHelper.Esc($"{p.FirstLabel} → {p.SecondLabel}"),
                        SvgHelper.Esc(p.ExclusionReason ?? ""),
                    ]);
                }

                var screensById = ui.Screens.ToFirstById(s => s.Id);
                foreach (var tr in ui.Transitions)
                {
                    if (string.IsNullOrWhiteSpace(tr.NoOperationItem)) continue;
                    var screenLink = screensById.TryGetValue(tr.From, out var sc)
                        ? ScreenLink(sys, ui, sc)
                        : $"<a href=\"{uiRoute}\">{SvgHelper.Esc(ui.Name)}</a>";
                    rows.Add([
                        "<span class=\"nowrap\">操作項目なし</span>",
                        screenLink,
                        SvgHelper.Esc(tr.Event),
                        SvgHelper.Esc(tr.NoOperationItem!),
                    ]);
                }

                foreach (var spec in ui.ScreenSpecs)
                {
                    var screenLink = screensById.TryGetValue(spec.Id, out var sc)
                        ? ScreenLink(sys, ui, sc)
                        : SvgHelper.Esc(spec.Id);
                    foreach (var item in ModelValidator.FlattenItems(spec.Items))
                    {
                        if (string.IsNullOrWhiteSpace(item.NoTransition)) continue;
                        rows.Add([
                            "<span class=\"nowrap\">画面遷移なし</span>",
                            screenLink,
                            SvgHelper.Esc(item.Name),
                            SvgHelper.Esc(item.NoTransition!),
                        ]);
                    }
                }
            }
        }

        // 4. 入力チェックの対象外
        if (ctx.InputCoverage is { } inputCov)
        {
            foreach (var e in inputCov.Entries)
            {
                if (e.Status != PairCoverageStatus.Excluded) continue;
                rows.Add([
                    "<span class=\"nowrap\">入力チェック</span>",
                    ScreenLink(e.System, e.Ui, e.Screen),
                    SvgHelper.Esc($"{e.Item.Name}：{e.Validation.Rule}"),
                    SvgHelper.Esc(e.Validation.Excluded ?? ""),
                ]);
            }
        }

        // 5. 判断規則の対象外
        foreach (var e in ctx.DecisionRuleCoverage.Entries)
        {
            if (e.Status != PairCoverageStatus.Excluded) continue;
            var targetHtml = ctx.Analysis.SystemUseCaseByTaskId.TryGetValue(e.Task.Id, out var suc)
                ? $"<a href=\"#/systems/{SvgHelper.Esc(suc.SystemId)}/use-cases/{SvgHelper.Esc(suc.Id)}\">{SvgHelper.Esc(suc.Name)}</a>"
                : SvgHelper.Esc(e.Task.Name);
            rows.Add([
                "<span class=\"nowrap\">判断規則</span>",
                targetHtml,
                SvgHelper.Esc(TestCaseCsvBuilder.FormatRuleSummary(e.Table, e.Rule, e.OutcomeName)),
                SvgHelper.Esc(e.Rule.Excluded ?? ""),
            ]);
        }

        return rows;
    }
}
