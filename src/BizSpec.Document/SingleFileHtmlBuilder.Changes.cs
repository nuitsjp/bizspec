using System.Text;
using BizSpec.Core.Validation;
using static BizSpec.Drawing.SvgHelper;
using static BizSpec.Core.Validation.ModelChanges;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    private static string ChangeSummary(ModelChanges changes) =>
        $"判断規則 {changes.Rules.Count} 件、テストケース {changes.Tests.Count} 件、対象外・省略理由 {changes.Reasons.Count} 件";

    private static string ScenarioRoute(TestSuite suite, TestCase test) => suite is ManualTests
        ? $"{suite.SpecRoute}?anchor=scenario-{test.Scenario.Id}"
        : $"{suite.SpecRoute}/scenarios/{test.Scenario.Id}";

    private static string ScenarioAndTest(TestSuite suite, TestCase test) =>
        $"<a href=\"#{Esc(ScenarioRoute(suite, test))}\">{Esc(test.Scenario.Name)}</a> · " +
        $"<a href=\"#{Esc(suite.Route)}?case={Uri.EscapeDataString(test.Scenario.Id)}\" aria-label=\"{Esc(test.Scenario.Name)}のテスト\">テスト</a>";

    private static string RenderChanges(HtmlRenderContext ctx, ModelChanges changes)
    {
        var sb = new StringBuilder("<section><h2 data-anchor=\"changes\">前版からの変更</h2>");
        sb.Append($"<p>{ChangeSummary(changes)}</p>");
        if (changes.Rules.Count + changes.Tests.Count + changes.Reasons.Count == 0)
            return sb.Append("<p class=\"note\">比較対象の判断規則、テストの実行内容、対象外・省略理由に変更はありません。</p></section>").ToString();

        static string Kind<T>(Change<T> change) where T : class =>
            change.Previous is null ? "追加" : change.Current is null ? "削除" : "変更";
        static string Description(RuleReference? value, RuleReference? comparison)
        {
            if (value?.Entry is not { } entry) return "—";
            if (comparison?.Entry is not { } other) return Esc(entry.Table.Describe(entry.Rule, entry.OutcomeName));

            var unchanged = other.Table.Conditions.Zip(other.Rule.When).ToHashSet();
            var conditions = entry.Table.Conditions.Zip(entry.Rule.When).Select(pair =>
            {
                var text = Esc($"{pair.First}={pair.Second}");
                return unchanged.Contains(pair) ? text : $"<mark>{text}</mark>";
            });
            var outcome = Esc(entry.OutcomeName);
            if (entry.OutcomeName != other.OutcomeName || entry.Rule.Outcome != other.Rule.Outcome)
                outcome = $"<mark>{outcome}</mark>";
            return $"{string.Join("、", conditions)} → {outcome}";
        }

        if (changes.Rules.Count > 0)
        {
            sb.Append("<h3>判断規則と影響を受ける仕様</h3>");
            sb.Append("<p class=\"note\">作業を含む業務と、その作業を詳しく定義した仕様を示します。シナリオは該当する規則を明示したものに限ります。</p>");
            foreach (var change in changes.Rules)
            {
                var value = change.Current ?? change.Previous!;
                var entry = value.Entry;
                var name = change.Current is null ? Esc(entry.Task.Name) : RuleLink(ctx, entry.Task, entry.Rule.Id, entry.Task.Name);
                sb.Append($"<article class=\"rule-change\"><h4>{Kind(change)} · {name} · {Esc(entry.OutcomeName)}</h4>");
                sb.Append(RenderTable(["前版", "今回"], [[Description(change.Previous, change.Current), Description(change.Current, change.Previous)]]));
                var suites = value.Suites.Select(s => change.Current is null ? Esc(s.Name) :
                    $"<a href=\"#{Esc(s.SpecRoute)}\">{Esc(s.Name)}</a>");
                var cases = value.Cases.Select(c => change.Current is null ? Esc(c.Test.Scenario.Name) : ScenarioAndTest(c.Suite, c.Test));
                sb.Append("<dl class=\"facts\">");
                sb.Append($"<dt>関連する仕様</dt><dd>{string.Join("、", suites.DefaultIfEmpty("なし"))}</dd>");
                sb.Append($"<dt>確認シナリオ</dt><dd>{string.Join("<br>", cases.DefaultIfEmpty("なし"))}</dd>");
                sb.Append("</dl></article>");
            }
        }

        if (changes.Tests.Count > 0)
        {
            sb.Append("<h3>実行内容が変わったテストケース</h3>");
            sb.Append("<p class=\"note\">前提条件、経路、入力、判断規則、期待結果などを比較しました。追加・変更されたケースは現在の仕様で実行してください。</p>");
            sb.Append(RenderTable(["差分", "対象", "シナリオとテスト", "実テスト"], changes.Tests.Select(change =>
            {
                var (suite, test) = change.Current ?? change.Previous!;
                var target = suite is SystemTests ? $"{suite.Target} · {suite.Name}" : suite.Name;
                return new[] { Kind(change), Esc(target),
                    change.Current is null ? Esc(test.Scenario.Name) : ScenarioAndTest(suite, test),
                    change.Current is null ? "—" : ctx.Executions.GetValueOrDefault(test.Id)?.Badge ?? "結果未取込" };
            })));
        }

        if (changes.Reasons.Count > 0)
        {
            sb.Append("<h3>対象外・省略理由の変更</h3>");
            sb.Append(RenderTable(["差分", "対象", "項目", "前版", "今回"], changes.Reasons.Select(change =>
            {
                var item = change.Current ?? change.Previous!;
                return new[] { Kind(change), change.Current is null ? Esc(item.Target) : IssueLink(item),
                    Esc($"{item.Kind} · {item.Item}"), Esc(change.Previous?.Reason ?? "—"), Esc(change.Current?.Reason ?? "—") };
            })));
        }
        return sb.Append("</section>").ToString();
    }
}
