using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

public sealed partial class SingleFileHtmlBuilder
{
    // 値がなければ「—」と表示する。ライブ UI の文言編集モードでは、空の値も書き込めるようにする
    private static string EditableOrDash(string? text, string file, string[] pathSegments, bool isDevMode)
    {
        if (!string.IsNullOrWhiteSpace(text)) return Editable(text, file, pathSegments, isDevMode);
        if (!isDevMode) return "—";
        return $"<span class=\"view-only\">—</span><span class=\"edit-only\">{Editable("", file, pathSegments, true)}</span>";
    }

    private static string RenderScenarioTopNav(string parentHref, string parentName, int position, int total, string? prevHref, string? nextHref)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"sc-top-nav\">");
        sb.Append($"<a class=\"back-link\" href=\"{parentHref}\">← {SvgHelper.Esc(parentName)} に戻る</a>");
        sb.Append("<div class=\"sc-pager\">");
        if (prevHref is not null)
        {
            sb.Append($"<a class=\"pager-btn\" href=\"{prevHref}\">← 前のシナリオ</a>");
        }
        else
        {
            sb.Append("<span class=\"pager-btn is-disabled\">← 前のシナリオ</span>");
        }
        sb.Append($"<span class=\"pager-pos\">{position} / {total}</span>");
        if (nextHref is not null)
        {
            sb.Append($"<a class=\"pager-btn\" href=\"{nextHref}\">次のシナリオ →</a>");
        }
        else
        {
            sb.Append("<span class=\"pager-btn is-disabled\">次のシナリオ →</span>");
        }
        sb.Append("</div></div>");
        return sb.ToString();
    }

    private static string FormatLayerCoverageCell(LayerCoverageSummary cov)
    {
        if (cov.TotalTransitions == 0 && cov.EffectiveTotalPairs == 0 && cov.ExcludedPairs == 0) return "—";
        var parts = new List<string>(2) { $"遷移 {cov.CoveredTransitions}/{cov.TotalTransitions}" };
        if (cov.EffectiveTotalPairs > 0 || cov.ExcludedPairs > 0)
        {
            var exText = cov.ExcludedPairs > 0 ? $"・対象外 {cov.ExcludedPairs}" : "";
            parts.Add($"連続2遷移 {cov.CoveredPairs}/{cov.EffectiveTotalPairs}{exText}");
        }
        return $"<span class=\"nowrap\">{SvgHelper.Esc(string.Join(" / ", parts))}</span>";
    }

    private static string FormatUiCoverageSummaryCell(UseCaseCoverageReport cov, int ucCount, int unscopedCount)
    {
        var parts = new List<string>(3) { $"遷移 {cov.CoveredTransitions}/{cov.TotalTransitions}" };
        if (cov.Pairs.Count > 0)
        {
            var exText = cov.ExcludedPairs > 0 ? $"・対象外 {cov.ExcludedPairs}" : "";
            parts.Add($"連続2遷移 {cov.CoveredPairs}/{cov.EffectiveTotalPairs}{exText}");
        }
        if (unscopedCount > 0)
        {
            parts.Add($"UC未割当 {unscopedCount}");
        }
        return $"<span class=\"nowrap\">{SvgHelper.Esc(string.Join(" / ", parts))}（UC {ucCount}）</span>";
    }

    private static string RenderProductCoverageDetails(ProductCoverageSummary product, bool hasSystems)
    {
        if (product.TotalTransitions == 0 && product.EffectiveTotalPairs == 0 && product.ExcludedPairs == 0) return "";
        var hasGap = product.CoveredTransitions < product.TotalTransitions || product.UncoveredPairs > 0;
        var openAttr = hasGap ? " open" : "";
        var totalExText = product.ExcludedPairs > 0 ? $"・対象外 {product.ExcludedPairs}" : "";
        var summary = $"全体の網羅状況（遷移 {product.CoveredTransitions}/{product.TotalTransitions} / 連続2遷移 {product.CoveredPairs}/{product.EffectiveTotalPairs}{totalExText}）";

        var rows = new List<string[]>
        {
            new[]
            {
                "全体（ビジネス＋システム）",
                FormatRatioBadge(product.CoveredTransitions, product.TotalTransitions),
                FormatPairRatioBadge(product.CoveredPairs, product.EffectiveTotalPairs, product.UncoveredPairs, product.ExcludedPairs),
            },
            new[]
            {
                "ビジネス",
                FormatRatioBadge(product.BusinessLayer.CoveredTransitions, product.BusinessLayer.TotalTransitions),
                FormatPairRatioBadge(product.BusinessLayer.CoveredPairs, product.BusinessLayer.EffectiveTotalPairs, product.BusinessLayer.UncoveredPairs, product.BusinessLayer.ExcludedPairs),
            },
        };
        if (hasSystems)
        {
            rows.Add(new[]
            {
                "システム",
                FormatRatioBadge(product.SystemLayer.CoveredTransitions, product.SystemLayer.TotalTransitions),
                FormatPairRatioBadge(product.SystemLayer.CoveredPairs, product.SystemLayer.EffectiveTotalPairs, product.SystemLayer.UncoveredPairs, product.SystemLayer.ExcludedPairs),
            });
        }

        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\"{openAttr}><summary>{SvgHelper.Esc(summary)}</summary>");
        sb.Append(RenderTable(["対象", "単一遷移（0-switch）", "連続する2遷移（1-switch）"], rows, firstColName: true));
        sb.Append("</details>");
        return sb.ToString();
    }

    private static string FormatRatioBadge(int covered, int total)
    {
        if (total == 0) return "—";
        var pct = (int)Math.Round(covered * 100.0 / total);
        var cls = covered == total ? "cov-badge cov-ok" : "cov-badge cov-warn";
        return $"<span class=\"{cls}\">{covered}/{total} ({pct}%)</span>";
    }

    private static string FormatPairRatioBadge(int covered, int effectiveTotal, int uncovered, int excluded)
    {
        if (effectiveTotal == 0 && excluded == 0) return "—";
        var pct = effectiveTotal > 0 ? (int)Math.Round(covered * 100.0 / effectiveTotal) : 100;
        var cls = uncovered == 0 ? "cov-badge cov-ok" : "cov-badge cov-warn";
        var exText = excluded > 0 ? $"・対象外 {excluded}" : "";
        return $"<span class=\"{cls}\">{covered}/{effectiveTotal} ({pct}%{exText})</span>";
    }

    private static string FormatCoverageLinks(IReadOnlyList<CoverageLinkRef>? links, IReadOnlyList<string> fallbackNames)
    {
        if (links is { Count: > 0 })
        {
            return string.Join("、", links.Select(l => $"<a href=\"#{SvgHelper.Esc(l.Route)}\">{SvgHelper.Esc(l.Name)}</a>"));
        }
        return fallbackNames.Count > 0 ? SvgHelper.Esc(string.Join("、", fallbackNames)) : "—";
    }

    private static string RenderUiCoverageDetails(UiCoverageReport uiCov, SystemDefinition sys, UserInterface ui, bool isDevMode)
    {
        var report = uiCov.Coverage;
        if (report.Pairs.Count == 0 && uiCov.UnscopedTransitions.Count == 0 && uiCov.UnscopedScreens.Count == 0) return "";
        var hasGap = report.CoveredTransitions < report.TotalTransitions
            || report.UncoveredPairs > 0
            || uiCov.UnscopedTransitions.Count > 0
            || uiCov.UnscopedScreens.Count > 0;
        var openAttr = hasGap ? " open" : "";
        var summaryParts = new List<string>(4)
        {
            $"遷移 {report.CoveredTransitions}/{report.TotalTransitions}",
        };
        if (report.Pairs.Count > 0)
        {
            summaryParts.Add($"連続する2遷移 {report.CoveredPairs}/{report.EffectiveTotalPairs}（対象外 {report.ExcludedPairs}・未確認 {report.UncoveredPairs}）");
        }
        if (uiCov.UnscopedTransitions.Count > 0)
        {
            summaryParts.Add($"UC未割当遷移 {uiCov.UnscopedTransitions.Count}");
        }
        if (uiCov.UnscopedScreens.Count > 0)
        {
            summaryParts.Add($"UC未参照画面 {uiCov.UnscopedScreens.Count}");
        }

        var screensById = ui.Screens.ToFirstById(s => s.Id);
        var sourceFile = ui.SourceFile;
        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\" data-anchor=\"sec-ui-coverage\"{openAttr}><summary>UI 全体の網羅状況（{SvgHelper.Esc(string.Join(" / ", summaryParts))}）</summary>");
        if (uiCov.UnscopedScreens.Count > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">どのユーザーユースケースの範囲からも参照されていない画面</h3>");
            sb.Append(RenderTable(
                ["画面", "説明"],
                uiCov.UnscopedScreens.Select(s => new[]
                {
                    ScreenLink(sys, ui, s),
                    string.IsNullOrWhiteSpace(s.Description) ? "—" : SvgHelper.Esc(s.Description),
                }),
                firstColName: true));
        }
        if (uiCov.UnscopedTransitions.Count > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">どのユーザーユースケースの範囲にも含まれていない画面遷移</h3>");
            sb.Append(RenderTable(
                ["操作・イベント", "システムの振る舞い"],
                uiCov.UnscopedTransitions.Select(t => new[]
                {
                    Editable(t.Event, sourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode),
                    string.IsNullOrWhiteSpace(t.Effect) ? "—" : SvgHelper.Esc(t.Effect),
                }),
                firstColName: true));
        }
        if (report.Pairs.Count > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">画面間遷移の連続する2遷移（1-switch）</h3>");
            var ordered = report.Pairs
                .OrderBy(p => p.Status switch
                {
                    PairCoverageStatus.Uncovered => 0,
                    PairCoverageStatus.Excluded => 1,
                    _ => 2,
                });
            sb.Append(RenderTable(
                ["経由画面", "前の遷移", "次の遷移", "状態", "確認シナリオ・対象外理由"],
                ordered.Select(p =>
                {
                    var badge = p.Status switch
                    {
                        PairCoverageStatus.Covered => "<span class=\"cov-badge cov-ok\">確認済み</span>",
                        PairCoverageStatus.Excluded => "<span class=\"cov-badge cov-muted\">対象外</span>",
                        _ => "<span class=\"cov-badge cov-warn\">未確認</span>",
                    };
                    var detail = p.Status switch
                    {
                        PairCoverageStatus.Covered => FormatCoverageLinks(p.CoveredByLinks, p.CoveredByScenarios),
                        PairCoverageStatus.Excluded => p.ExclusionIndex.HasValue
                            ? Editable(p.ExclusionReason ?? "", sourceFile, ["excluded_pairs", p.ExclusionIndex.Value.ToString(), "reason"], isDevMode)
                            : SvgHelper.Esc(p.ExclusionReason ?? ""),
                        _ => "<span class=\"step-empty\">シナリオ追加または理由付き対象外宣言が必要</span>",
                    };
                    var viaHtml = !string.IsNullOrEmpty(p.ViaNodeId) && screensById.TryGetValue(p.ViaNodeId, out var viaScreen)
                        ? ScreenLink(sys, ui, viaScreen)
                        : SvgHelper.Esc(p.ViaNodeLabel);
                    return new[]
                    {
                        $"<span class=\"nowrap\">{viaHtml}</span>",
                        SvgHelper.Esc(p.FirstLabel),
                        SvgHelper.Esc(p.SecondLabel),
                        badge,
                        detail,
                    };
                }),
                firstColName: true));
        }
        sb.Append("</details>");
        return sb.ToString();
    }

    private static string FormatCoverageSummaryCell(UseCaseCoverageReport cov, int scenarioCount)
    {
        var parts = new List<string>(2) { $"遷移 {cov.CoveredTransitions}/{cov.TotalTransitions}" };
        if (cov.Pairs.Count > 0)
        {
            var exText = cov.ExcludedPairs > 0 ? $"・対象外 {cov.ExcludedPairs}" : "";
            parts.Add($"連続2遷移 {cov.CoveredPairs}/{cov.EffectiveTotalPairs}{exText}");
        }
        return $"<span class=\"nowrap\">{SvgHelper.Esc(string.Join(" / ", parts))}（シナリオ {scenarioCount}）</span>";
    }

    private static string RenderCoverageBadges(UseCaseCoverageReport report)
    {
        if (report.TotalTransitions == 0 && report.Pairs.Count == 0 && report.TotalOutcomes == 0) return "";
        var sb = new StringBuilder();
        sb.Append("<span class=\"diagram-status\" data-diagram-status>");
        if (report.TotalTransitions > 0)
        {
            var pct = (int)Math.Round(report.CoveredTransitions * 100.0 / report.TotalTransitions);
            var cls = report.CoveredTransitions == report.TotalTransitions ? "cov-badge cov-ok" : "cov-badge cov-warn";
            sb.Append($"<span class=\"{cls}\" title=\"単一遷移網羅（0-switch）：シナリオで確認済みの遷移数 / 全遷移数\">遷移 {report.CoveredTransitions}/{report.TotalTransitions} ({pct}%)</span>");
        }
        if (report.Pairs.Count > 0)
        {
            var eff = report.EffectiveTotalPairs;
            var pct = eff > 0 ? (int)Math.Round(report.CoveredPairs * 100.0 / eff) : 100;
            var cls = report.UncoveredPairs == 0 ? "cov-badge cov-ok" : "cov-badge cov-warn";
            var exText = report.ExcludedPairs > 0 ? $"・対象外 {report.ExcludedPairs}" : "";
            sb.Append($"<span class=\"{cls}\" title=\"連続する2遷移網羅（1-switch）：確認済み / 対象（理由付き対象外を除く）\">連続2遷移 {report.CoveredPairs}/{eff} ({pct}%{exText})</span>");
        }
        if (report.TotalOutcomes > 0)
        {
            var cls = report.CoveredOutcomes == report.TotalOutcomes ? "cov-badge cov-ok" : "cov-badge cov-warn";
            sb.Append($"<span class=\"{cls}\" title=\"詳細化先作業の全作業結果に対するシナリオ到達数\">作業結果 {report.CoveredOutcomes}/{report.TotalOutcomes}</span>");
        }
        sb.Append("</span>");
        return sb.ToString();
    }

    private static string RenderCoverageDetails(
        UseCaseCoverageReport report,
        string sourceFile,
        bool isDevMode,
        string viaLabel,
        Func<string, string?>? viaRouteResolver = null)
    {
        if (report.Pairs.Count == 0 && report.Outcomes.Count == 0) return "";
        var hasGap = report.UncoveredPairs > 0 || report.CoveredOutcomes < report.TotalOutcomes;
        var openAttr = hasGap ? " open" : "";
        var summaryParts = new List<string>(2);
        if (report.Pairs.Count > 0)
        {
            summaryParts.Add($"連続する2遷移 {report.CoveredPairs}/{report.EffectiveTotalPairs}（対象外 {report.ExcludedPairs}・未確認 {report.UncoveredPairs}）");
        }
        if (report.TotalOutcomes > 0)
        {
            summaryParts.Add($"作業結果 {report.CoveredOutcomes}/{report.TotalOutcomes}");
        }

        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\" data-anchor=\"sec-coverage\"{openAttr}><summary>網羅状況の詳細（{SvgHelper.Esc(string.Join(" / ", summaryParts))}）</summary>");
        if (report.Pairs.Count > 0)
        {
            var ordered = report.Pairs
                .OrderBy(p => p.Status switch
                {
                    PairCoverageStatus.Uncovered => 0,
                    PairCoverageStatus.Excluded => 1,
                    _ => 2,
                });
            sb.Append(RenderTable(
                [viaLabel, "前の遷移", "次の遷移", "状態", "確認シナリオ・対象外理由"],
                ordered.Select(p =>
                {
                    var badge = p.Status switch
                    {
                        PairCoverageStatus.Covered => "<span class=\"cov-badge cov-ok\">確認済み</span>",
                        PairCoverageStatus.Excluded => "<span class=\"cov-badge cov-muted\">対象外</span>",
                        _ => "<span class=\"cov-badge cov-warn\">未確認</span>",
                    };
                    var detail = p.Status switch
                    {
                        PairCoverageStatus.Covered => FormatCoverageLinks(p.CoveredByLinks, p.CoveredByScenarios),
                        PairCoverageStatus.Excluded => p.ExclusionIndex.HasValue
                            ? Editable(p.ExclusionReason ?? "", sourceFile, ["excluded_pairs", p.ExclusionIndex.Value.ToString(), "reason"], isDevMode)
                            : SvgHelper.Esc(p.ExclusionReason ?? ""),
                        _ => "<span class=\"step-empty\">シナリオ追加または理由付き対象外宣言が必要</span>",
                    };
                    var viaRoute = viaRouteResolver is not null && !string.IsNullOrEmpty(p.ViaNodeId) ? viaRouteResolver(p.ViaNodeId) : null;
                    var viaHtml = !string.IsNullOrEmpty(viaRoute)
                        ? $"<a href=\"#{SvgHelper.Esc(viaRoute)}\">{SvgHelper.Esc(p.ViaNodeLabel)}</a>"
                        : SvgHelper.Esc(p.ViaNodeLabel);
                    return new[]
                    {
                        $"<span class=\"nowrap\">{viaHtml}</span>",
                        SvgHelper.Esc(p.FirstLabel),
                        SvgHelper.Esc(p.SecondLabel),
                        badge,
                        detail,
                    };
                })));
        }
        if (report.TotalOutcomes > 0 && report.CoveredOutcomes < report.TotalOutcomes)
        {
            sb.Append("<h3 class=\"sub-h3\">作業結果の網羅</h3>");
            sb.Append(RenderTable(
                ["作業結果", "状態", "確認シナリオ"],
                report.Outcomes.Select(o => new[]
                {
                    SvgHelper.Esc(o.OutcomeName),
                    o.Covered ? "<span class=\"cov-badge cov-ok\">確認済み</span>" : "<span class=\"cov-badge cov-warn\">未確認</span>",
                    o.Covered ? FormatCoverageLinks(o.CoveredByLinks, o.CoveredByScenarios) : "—",
                }),
                firstColName: true));
        }
        sb.Append("</details>");
        return sb.ToString();
    }

    private static string RenderBusinessCrossCoverageDetails(
        BusinessCrossCoverageReport cross,
        Dictionary<string, BusinessObject> objectsById)
    {
        if (cross.TotalDefUse == 0 && cross.TotalStates == 0) return "";
        var parts = new List<string>(2);
        if (cross.TotalDefUse > 0) parts.Add($"変更→参照ペア {cross.CoveredDefUse}/{cross.TotalDefUse}");
        if (cross.TotalStates > 0) parts.Add($"状態到達 {cross.CoveredStates}/{cross.TotalStates}");
        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\"><summary>ビジネスレイヤー横断の網羅状況（{SvgHelper.Esc(string.Join(" / ", parts))}）</summary>");
        if (cross.TotalDefUse > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">ビジネスオブジェクトの変更 → 参照ペア</h3>");
            sb.Append(RenderTable(
                ["オブジェクト", "変更作業 → 参照作業", "ビジネスユースケース", "状態", "確認シナリオ"],
                cross.DefUsePairs
                    .OrderBy(p => p.Covered ? 1 : 0)
                    .Select(p => new[]
                    {
                        objectsById.ContainsKey(p.ObjectId) ? ObjectLink(p.ObjectId, objectsById) : SvgHelper.Esc(p.ObjectName),
                        SvgHelper.Esc($"{p.WriterTaskName} → {p.ReaderTaskName}"),
                        p.BusinessUseCaseLinks is { Count: > 0 }
                            ? FormatCoverageLinks(p.BusinessUseCaseLinks, [])
                            : SvgHelper.Esc(p.BusinessUseCaseName),
                        p.Covered ? "<span class=\"cov-badge cov-ok\">確認済み</span>" : "<span class=\"cov-badge cov-warn\">未確認</span>",
                        p.Covered ? FormatCoverageLinks(p.CoveredByLinks, p.CoveredByScenarios) : "—",
                    }),
                firstColName: true));
        }
        if (cross.TotalStates > 0)
        {
            sb.Append("<h3 class=\"sub-h3\">ビジネスオブジェクトの状態到達</h3>");
            sb.Append(RenderTable(
                ["オブジェクト", "状態軸", "状態", "到達", "確認シナリオ"],
                cross.ObjectStates
                    .OrderBy(s => s.Covered ? 1 : 0)
                    .Select(s => new[]
                    {
                        !string.IsNullOrEmpty(s.ObjectId) && objectsById.ContainsKey(s.ObjectId)
                            ? ObjectLink(s.ObjectId, objectsById)
                            : SvgHelper.Esc(s.ObjectName),
                        SvgHelper.Esc(s.AxisName),
                        SvgHelper.Esc(s.IsInitial ? $"{s.StateName}（初期）" : s.StateName),
                        s.Covered ? "<span class=\"cov-badge cov-ok\">到達済み</span>" : "<span class=\"cov-badge cov-muted\">未到達</span>",
                        s.Covered ? FormatCoverageLinks(s.CoveredByLinks, s.CoveredByScenarios) : "—",
                    }),
                firstColName: true));
        }
        sb.Append("</details>");
        return sb.ToString();
    }

    private static string RenderDiagramCard(
        string frameTitle,
        string svgHtml,
        string statusBadgeHtml,
        string? layoutViewKey = null,
        string? layoutViewLabel = null)
    {
        var sb = new StringBuilder(svgHtml.Length + 768);
        sb.Append("<div class=\"diagram-card\" data-diagram");
        if (!string.IsNullOrEmpty(layoutViewKey))
        {
            sb.Append($" data-layout-view=\"{SvgHelper.Esc(layoutViewKey)}\" data-layout-label=\"{SvgHelper.Esc(layoutViewLabel ?? layoutViewKey)}\"");
        }
        sb.Append(">\n  <div class=\"diagram-frame-bar\">\n    <div class=\"diagram-frame-tab\">\n      <span class=\"diagram-frame-tab-label\">");
        sb.Append(SvgHelper.Esc(frameTitle));
        sb.Append("</span>\n      <svg class=\"diagram-frame-tab-corner\" viewBox=\"0 0 14 28\" width=\"14\" height=\"28\" aria-hidden=\"true\"><polygon points=\"0,0 13.3,0 13.3,17 1,27.3 0,27.3\" fill=\"#f1f5f9\"/><polyline points=\"13.3,0 13.3,17 1,27.3 0,27.3\" fill=\"none\" stroke=\"#64748b\" stroke-width=\"1.3\"/></svg>\n    </div>\n    <div class=\"diagram-frame-actions\">\n      ");
        sb.Append(statusBadgeHtml);
        sb.Append("\n      <div class=\"diagram-controls\">\n        ");
        if (!string.IsNullOrEmpty(layoutViewKey))
        {
            sb.Append("<button type=\"button\" class=\"layout-btn\" data-layout-toggle aria-pressed=\"false\" title=\"クラスをドラッグして配置を整える\">レイアウト編集：OFF</button>\n        <button type=\"button\" class=\"layout-btn layout-save\" data-layout-save hidden>配置を保存</button>\n        <button type=\"button\" class=\"layout-btn\" data-layout-reset hidden title=\"手動配置を解除して自動レイアウトへ戻す\">自動配置に戻す</button>\n        <span class=\"toolbar-sep\"></span>\n        ");
        }
        sb.Append("<button type=\"button\" data-action=\"zoom-out\" title=\"縮小\">−</button>\n        <span class=\"diagram-zoom\" data-zoom-label>100%</span>\n        <button type=\"button\" data-action=\"zoom-in\" title=\"拡大\">＋</button>\n        <button type=\"button\" data-action=\"reset\" title=\"表示をリセット\">リセット</button>\n        <button type=\"button\" data-action=\"fullscreen\" title=\"全画面表示の切替\">全画面</button>\n      </div>\n    </div>\n  </div>\n  <div class=\"diagram-viewport\" data-viewport>\n    <div class=\"diagram-stage\" data-stage>");
        sb.Append(svgHtml);
        sb.Append("</div>\n  </div>\n</div>");
        return sb.ToString();
    }

    private static string Editable(string text, string file, string[] pathSegments, bool isDevMode)
    {
        if (!isDevMode || string.IsNullOrEmpty(file))
        {
            return SvgHelper.Esc(text);
        }
        var pathJson = FormatHtmlEscapedJsonStringArray(pathSegments);
        if (string.IsNullOrEmpty(text))
        {
            return $"<span class=\"editable is-empty\" data-edit-file=\"{SvgHelper.Esc(file)}\" data-edit-path=\"{pathJson}\" data-empty=\"1\"></span>";
        }
        return $"<span class=\"editable\" data-edit-file=\"{SvgHelper.Esc(file)}\" data-edit-path=\"{pathJson}\">{SvgHelper.Esc(text)}</span>";
    }

    // 文字列配列を HTML 属性埋め込み済みの JSON 配列（[&quot;...&quot;]）へ直接整形する
    private static string FormatHtmlEscapedJsonStringArray(string[] segments)
    {
        var sb = new StringBuilder(64);
        sb.Append('[');
        for (var i = 0; i < segments.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("&quot;");
            var seg = segments[i];
            for (var j = 0; j < seg.Length; j++)
            {
                var c = seg[j];
                switch (c)
                {
                    case '"': sb.Append("\\&quot;"); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append("&quot;");
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static string RenderEditableList(IReadOnlyList<string> items, string file, string[] basePath, bool isDevMode)
    {
        if (items.Count == 0) return "—";
        if (items.Count == 1)
        {
            return Editable(items[0], file, [.. basePath, "0"], isDevMode);
        }
        var sb = new StringBuilder("<ul class=\"plain\">");
        for (var i = 0; i < items.Count; i++)
        {
            sb.Append($"<li>{Editable(items[i], file, [.. basePath, i.ToString()], isDevMode)}</li>");
        }
        sb.Append("</ul>");
        return sb.ToString();
    }

    private static string RenderTable(IReadOnlyList<string> headers, IEnumerable<string[]> rows, bool firstColName = false) =>
        RenderAnchoredTable(headers, rows.Select(r => ((string?)null, r)), firstColName);

    private static string RenderAnchoredTable(
        IReadOnlyList<string> headers,
        IEnumerable<(string? Anchor, string[] Cells)> rows,
        bool firstColName = false)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"tbl\"><table><thead><tr>");
        for (var i = 0; i < headers.Count; i++)
        {
            var cls = firstColName && i == 0 ? " class=\"col-name\"" : "";
            sb.Append($"<th{cls}>{SvgHelper.Esc(headers[i])}</th>");
        }
        sb.Append("</tr></thead><tbody>");
        foreach (var (anchor, row) in rows)
        {
            sb.Append(string.IsNullOrEmpty(anchor) ? "<tr>" : $"<tr data-anchor=\"{SvgHelper.Esc(anchor)}\">");
            for (var i = 0; i < row.Length; i++)
            {
                var cls = firstColName && i == 0 ? " class=\"col-name\"" : "";
                sb.Append($"<td{cls}>{row[i]}</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    private static string FormatTaskKind(string kind) => kind switch
    {
        "user" => "ユーザー作業",
        "service" => "サービス作業",
        "manual" => "マニュアル作業",
        _ => kind,
    };

    private static string FormatEditableTransitionLabel(ScreenTransition t, string sourceFile, bool isDevMode)
    {
        if (!isDevMode)
        {
            return SvgHelper.Esc(t.FormatLabel());
        }
        var eventHtml = Editable(t.Event, sourceFile, ["transitions", $"id={t.Id}", "event"], true);
        if (!string.IsNullOrWhiteSpace(t.Effect))
        {
            var effectHtml = Editable(t.Effect!, sourceFile, ["transitions", $"id={t.Id}", "effect"], true);
            return $"{eventHtml} / {effectHtml}";
        }
        var emptyEffectHtml = Editable("", sourceFile, ["transitions", $"id={t.Id}", "effect"], true);
        return $"{eventHtml}<span class=\"edit-only\"> / {emptyEffectHtml}</span>";
    }

    private static string FormatObjectStates(BusinessObject obj, bool isDevMode)
    {
        if (obj.StateAxes.Count == 0) return "—";
        return string.Join("<br>", obj.StateAxes.Select(ax =>
        {
            var axisName = Editable(ax.Name, obj.SourceFile, ["objects", $"id={obj.Id}", "state_axes", $"id={ax.Id}", "name"], isDevMode);
            var states = string.Join("、", ax.States.Select(s =>
                Editable(s.Name, obj.SourceFile, ["objects", $"id={obj.Id}", "state_axes", $"id={ax.Id}", "states", $"id={s.Id}", "name"], isDevMode)));
            return $"<b>{axisName}</b>：{states}";
        }));
    }

    private static string FormatPreconditionStates(
        IReadOnlyList<TaskObjectRef> objectRefs,
        Dictionary<string, BusinessObject> objectsById)
    {
        StringBuilder? sb = null;
        foreach (var objRef in objectRefs)
        {
            foreach (var ps in objRef.PreconditionStates)
            {
                sb ??= new StringBuilder();
                sb.Append(FormatStateChip(objRef.Object, ps.Axis, ps.State, objectsById));
            }
        }
        return sb is null ? "" : sb.ToString();
    }

    private static string FormatStateChanges(
        IReadOnlyList<StateChange> changes,
        Dictionary<string, BusinessObject> objectsById)
    {
        if (changes.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var ch in changes)
        {
            sb.Append(FormatStateChip(ch.Object, ch.Axis, ch.State, objectsById));
        }
        return sb.ToString();
    }

    private static string FormatStateChip(
        string objectId,
        string axisId,
        string stateId,
        Dictionary<string, BusinessObject> objectsById)
    {
        var objName = objectId;
        var axisName = axisId;
        var stateName = stateId;
        if (objectsById.TryGetValue(objectId, out var obj))
        {
            objName = obj.Name;
            var axis = obj.StateAxes.FirstOrDefault(a => string.Equals(a.Id, axisId, StringComparison.Ordinal));
            if (axis is not null)
            {
                axisName = axis.Name;
                var state = axis.States.FirstOrDefault(s => string.Equals(s.Id, stateId, StringComparison.Ordinal));
                if (state is not null)
                {
                    stateName = state.Name;
                }
            }
        }
        return $"<span class=\"state-chip\">{SvgHelper.Esc(objName)}（{SvgHelper.Esc(axisName)}：{SvgHelper.Esc(stateName)}）</span>";
    }
}
