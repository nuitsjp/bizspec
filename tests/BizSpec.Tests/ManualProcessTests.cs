using System.Text;
using BizSpec.Document;
using BizSpec.Yaml.Loading;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class ManualProcessTests
{
    private static string CreateTempModel(string taskYaml)
    {
        var root = Path.Combine(Path.GetTempPath(), $"bizspec-manual-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(root, "business", "use-cases"));
        var utf8 = new UTF8Encoding(false);

        File.WriteAllText(Path.Combine(root, "bizspec.yaml"),
            "schema_version: \"0.1\"\nname: 手作業テスト\n", utf8);
        File.WriteAllText(Path.Combine(root, "business", "actors.yaml"),
            "actors:\n  - id: manager\n    name: 承認者\n", utf8);
        File.WriteAllText(Path.Combine(root, "business", "objects.yaml"),
            "objects: []\n", utf8);
        File.WriteAllText(Path.Combine(root, "business", "tasks", "review-paper.yaml"),
            taskYaml, utf8);
        File.WriteAllText(Path.Combine(root, "business", "use-cases", "paper-flow.yaml"),
            """
            id: paper-flow
            name: 紙申請の審査
            nodes:
              - { id: s, kind: start }
              - { id: t-rev, kind: task, task: review-paper }
              - { id: e-ok, kind: end, name: 承認完了 }
              - { id: e-ng, kind: end, name: 差し戻し }
            transitions:
              - { id: start-rev, from: s, to: t-rev }
              - { id: rev-ok, from: t-rev, outcome: approved, to: e-ok }
              - { id: rev-ng, from: t-rev, outcome: rejected, to: e-ng }
            scenarios:
              - id: sc-ok
                name: 承認される
                path: [start-rev, rev-ok]
              - id: sc-ng
                name: 却下される
                path: [start-rev, rev-ng]
            """, utf8);
        return root;
    }

    internal static string CreateReviewModel()
    {
        var taskYaml = """
            id: review-paper
            name: 書類審査
            kind: manual
            actor: manager
            summary: 紙の申請書と添付資料を確認して承認可否を判断する。
            preconditions: [申請書を受け取っている]
            outcomes:
              - id: approved
                name: 承認済み
              - id: rejected
                name: 却下
            process:
              nodes:
                - { id: p-start, kind: start }
                - { id: p-check, kind: action, name: 書類確認, description: 押印と添付資料の有無を確認する }
                - { id: p-judge, kind: decision, name: 不備の有無 }
                - { id: p-end-ok, kind: end, outcome: approved }
                - { id: p-end-ng, kind: end, outcome: rejected }
              transitions:
                - { id: pt-start, from: p-start, to: p-check }
                - { id: pt-judge, from: p-check, to: p-judge }
                - { id: pt-ok, from: p-judge, guard: 不備なし, to: p-end-ok }
                - { id: pt-ng, from: p-judge, guard: 不備あり, to: p-end-ng }
              scenarios:
                - id: ok-flow
                  name: 不備なしで承認する
                  purpose: 書類が揃っている場合に承認済みで終わることを確かめる。
                  path: [pt-start, pt-judge, pt-ok]
                  outcome: approved
                  expected: 承認済みで終わる。
                - id: ng-flow
                  name: 不備ありで却下する
                  purpose: 添付資料が不足している場合に却下で終わることを確かめる。
                  path: [pt-start, pt-judge, pt-ng]
                  outcome: rejected
                  expected: 却下で終わる。
            """;

        return CreateTempModel(taskYaml);
    }

    [Fact]
    public void ValidManualProcessPassesValidationCoverageBpmnHtmlCsvAndVerifier()
    {
        var root = CreateReviewModel();
        try
        {
            var result = YamlModelValidator.LoadAndValidate(root, loadImages: false);
            Assert.True(result.IsValid, string.Join("\n", result.Diagnostics));
            Assert.Empty(result.Errors);
            Assert.Empty(result.Warnings);

            var model = result.Model!;
            var productCov = CoverageEvaluator.EvaluateProductCoverage(model);
            // BUC(3 transitions, 2 pairs) + manual process(4 transitions, 3 pairs) = 7 transitions, 5 pairs
            Assert.Equal(7, productCov.BusinessLayer.TotalTransitions);
            Assert.Equal(7, productCov.BusinessLayer.CoveredTransitions);
            Assert.Equal(5, productCov.BusinessLayer.EffectiveTotalPairs);
            Assert.Equal(5, productCov.BusinessLayer.CoveredPairs);

            // Parent BPMN renders call activity with thick border and link to independent process page
            var parentSvg = new BpmnSvgRenderer().Render(model, model.BusinessUseCases[0]);
            Assert.Contains("コールアクティビティ", parentSvg);
            Assert.Contains("stroke-width=\"2.8\"", parentSvg);
            Assert.Contains("#/business/tasks/review-paper", parentSvg);

            // HTML includes independent process page
            var html = new SingleFileHtmlBuilder().BuildAppMarkup(model, isDevMode: false);
            Assert.Contains("data-route=\"/business/tasks/review-paper\"", html);
            Assert.Contains("独立プロセス図（BPMN）", html);
            Assert.Contains("data-nav-tree=\"task:review-paper\"", html);
            var process = ViewerHtml.PageHtml(html, "/business/tasks/review-paper");
            Assert.Contains("#/business/tasks/review-paper/scenarios/ok-flow", process);
            Assert.DoesNotContain("data-label=\"手順\"", process);
            var scenario = ViewerHtml.PageHtml(html, "/business/tasks/review-paper/scenarios/ok-flow");
            Assert.Contains("data-parent-route=\"/business/tasks/review-paper\"", scenario);
            Assert.Contains("<span class=\"tc-id\">business/tasks/review-paper/ok-flow</span>", scenario);
            Assert.Contains("data-diagram-ref=", scenario);
            Assert.Contains("data-label=\"次の処理・内容\"", scenario);
            Assert.Contains("押印と添付資料の有無を確認する", scenario);
            Assert.DoesNotContain("具体的なテスト仕様", scenario);

            // CSV and TestResultVerifier include business/tasks/review-paper/<sc>
            var csv = TestCaseCsvBuilder.Build(model);
            Assert.Contains("business/tasks/review-paper/ok-flow", csv);
            Assert.Contains("business/tasks/review-paper/ng-flow", csv);
            Assert.Contains(",申請書を受け取っている,", csv);

            var expectedIds = TestResultVerifier.CollectExpectedTestCases(model).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("business/tasks/review-paper/ok-flow", expectedIds);
            Assert.Contains("business/tasks/review-paper/ng-flow", expectedIds);
        }
        finally
        {
            TemporaryFolder.Delete(root);
        }
    }

    [Fact]
    public void ScenarioEditorsKeepTheSourceIndexAndDoNotEditSharedPreconditions()
    {
        var root = CreateReviewModel();
        try
        {
            var path = Path.Combine(root, "business/tasks/review-paper.yaml");
            File.WriteAllText(path, File.ReadAllText(path).Replace("      name: 不備なしで承認する\n",
                "      name: 不備なしで承認する\n      preconditions: [添付資料がある, 申請書を受け取っている]\n")
                .Replace("preconditions: [申請書を受け取っている]\n", "preconditions: [申請書を受け取っている, 窓口が開いている]\n"));
            var model = YamlModelValidator.LoadAndValidate(root, loadImages: false).Model!;
            Assert.Equal(2, model.Tasks[0].Process!.Scenarios[0].Preconditions.Count);
            const string route = "/business/tasks/review-paper/scenarios/ok-flow";
            var live = System.Net.WebUtility.HtmlDecode(ViewerHtml.PageHtml(new SingleFileHtmlBuilder().BuildAppMarkup(model, true), route));
            Assert.Contains("<li>窓口が開いている</li>", live);
            Assert.DoesNotContain("<li>申請書を受け取っている</li>", live);
            foreach (var key in new[] { "name", "purpose", "expected", "preconditions\",\"0", "preconditions\",\"1" })
                Assert.Contains($"[\"process\",\"scenarios\",\"id=ok-flow\",\"{key}\"]", live);
            var exported = ViewerHtml.PageHtml(new SingleFileHtmlBuilder().BuildAppMarkup(model, false), route);
            Assert.Contains("<ul class=\"plain\"><li>申請書を受け取っている</li><li>窓口が開いている</li><li>添付資料がある</li></ul>", exported);
        }
        finally { TemporaryFolder.Delete(root); }
    }

    [Fact]
    public void CoveredManualExclusionLinksToTheSameProcessAsTheCoverageReport()
    {
        var root = CreateReviewModel();
        try
        {
            var path = Path.Combine(root, "business/tasks/review-paper.yaml");
            File.AppendAllText(path, "\n  excluded_pairs:\n    - { first: pt-start, second: pt-judge, reason: 対象外 }\n");
            var result = YamlModelValidator.LoadAndValidate(root, loadImages: false);
            Assert.True(result.IsValid, string.Join("\n", result.Diagnostics));
            var warning = Assert.Single(result.Warnings, w => w.Element == "process.excluded_pairs[0]");
            Assert.Equal("/business/tasks/review-paper", warning.TargetRoute);
            Assert.Equal("sec-coverage", warning.TargetAnchor);
            var report = CoverageEvaluator.EvaluateProductCoverage(result.Model!);
            Assert.Equal(5, report.BusinessLayer.CoveredPairs);
            Assert.Equal(0, report.BusinessLayer.ExcludedPairs);
            Assert.Contains("書類確認", warning.DisplayMessage);
            var html = new SingleFileHtmlBuilder().BuildAppMarkup(result.Model!, isDevMode: false);
            Assert.Contains("data-anchor=\"sec-coverage\"", ViewerHtml.PageHtml(html, warning.TargetRoute!));
        }
        finally { TemporaryFolder.Delete(root); }
    }

    [Fact]
    public void NonManualTaskWithProcessIsRejectedBySchema()
    {
        var yaml = """
            id: review-paper
            name: 書類審査
            kind: user
            actor: manager
            outcomes:
              - id: approved
                name: 承認済み
            process:
              nodes:
                - { id: p-start, kind: start }
                - { id: p-end, kind: end, outcome: approved }
              transitions:
                - { id: pt-1, from: p-start, to: p-end }
            """;

        var diags = YamlSchemaValidator.Validate("business/tasks/review-paper.yaml", yaml);
        Assert.NotEmpty(diags);
    }

    [Fact]
    public void ManualProcessMissingEndForParentOutcomeIsRejected()
    {
        var taskYaml = """
            id: review-paper
            name: 書類審査
            kind: manual
            actor: manager
            outcomes:
              - id: approved
                name: 承認済み
              - id: rejected
                name: 却下
            process:
              nodes:
                - { id: p-start, kind: start }
                - { id: p-end-ok, kind: end, outcome: approved }
              transitions:
                - { id: pt-ok, from: p-start, to: p-end-ok }
            """;

        var root = CreateTempModel(taskYaml);
        try
        {
            var result = YamlModelValidator.LoadAndValidate(root, loadImages: false);
            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, e => e.Message.Contains("rejected") && e.Message.Contains("終了節点"));
        }
        finally
        {
            TemporaryFolder.Delete(root);
        }
    }
}
