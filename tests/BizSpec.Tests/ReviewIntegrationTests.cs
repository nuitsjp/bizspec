using BizSpec.Cli;
using static BizSpec.Tests.ViewerHtml;

namespace BizSpec.Tests;

public sealed class ReviewIntegrationTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("bizspec-comparison-");
    private readonly string _original;
    private readonly string _copy;

    public ReviewIntegrationTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "bizspec.slnx"))) root = root.Parent!;
        _original = Path.Combine(root.FullName, "examples", "order-management");
        _copy = Path.Combine(_work.FullName, "current");
        foreach (var from in Directory.EnumerateFiles(_original, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(_copy, Path.GetRelativePath(_original, from));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to);
        }
    }

    public void Dispose() => _work.Delete(recursive: true);

    private string Export(string model, string baseline, params string[] options)
    {
        var file = Path.Combine(_work.FullName, "review.html");
        using var diagnostics = new StringWriter();
        Assert.Equal(0, CliApp.Run(["export", model, "-o", file, "--baseline", baseline, .. options],
            TextWriter.Null, diagnostics));
        return File.ReadAllText(file);
    }

    private void Replace(string relative, string find, string text)
    {
        var file = Path.Combine(_copy, relative);
        var yaml = File.ReadAllText(file);
        Assert.Contains(find, yaml);
        File.WriteAllText(file, yaml.Replace(find, text));
    }

    [Fact]
    public void BothResultCommandsRejectAnExtraColumnAfterAnApparentPass()
    {
        var results = Path.Combine(_work.FullName, "shifted.csv");
        File.WriteAllText(results, $"id,fingerprint,note,status\nx,{new string('a', 64)},前回,passed,failed\n");
        var output = Path.Combine(_work.FullName, "bad.html");
        foreach (var command in new[] { "verify-tests", "export" })
        {
            using var error = new StringWriter();
            string[] options = command == "export" ? ["-o", output] : [];
            Assert.Equal(1, CliApp.Run([command, _copy, "--results", results, .. options], TextWriter.Null, error));
            Assert.Contains("2 行目", error.ToString());
            Assert.Contains("4 列", error.ToString());
            Assert.Contains("5 列", error.ToString());
            Assert.False(File.Exists(output));
        }
    }

    [Theory]
    [InlineData("business/use-cases/order-fulfillment.yaml", "business/use-cases/sales/order-fulfillment.yaml")]
    [InlineData("business/use-cases/order-fulfillment.yaml", "business/mistake/order-fulfillment.yaml")]
    [InlineData("systems/order-sys/use-cases/register-order.yaml", "systems/order-sys/use-cases/sales/register-order.yaml")]
    public void MisplacedModelFilesCannotSilentlyReduceCoverage(string source, string target)
    {
        var destination = Path.Combine(_copy, target);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(Path.Combine(_copy, source), destination);
        using var error = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--strict", "--prime-paths"], TextWriter.Null, error));
        Assert.Contains(target, error.ToString());
        Assert.Contains("配置", error.ToString());
        Assert.Equal(1, CliApp.Run(["export-tests", _copy, "-o", Path.Combine(_work.FullName, "bad.csv")], TextWriter.Null, error));
    }

    [Fact]
    public void EvenAnEntirelyMissingInputExampleIsVisibleOnSubmit()
    {
        const string file = "systems/order-sys/use-cases/register-order.yaml";
        var yaml = File.ReadAllText(Path.Combine(_copy, file));
        var first = yaml.IndexOf("    inputs:", StringComparison.Ordinal);
        Replace(file, yaml[first..yaml.IndexOf("    expected:", first, StringComparison.Ordinal)], "");
        var html = Export(_copy, _original);
        var scenario = PageHtml(html, "/systems/order-sys/use-cases/register-order/scenarios/register-happy");
        Assert.Contains("商品コード：必須の入力例がありません", scenario);
        Assert.Contains("数量：必須の入力例がありません", scenario);
        Assert.Contains("単価：必須の入力例がありません", scenario);
        Assert.DoesNotContain("必須の入力例がありません", PageHtml(html,
            "/systems/order-sys/use-cases/register-order/scenarios/register-validation-recovery"));
    }

    [Fact]
    public void RequiredInputChangesAffectSubmitButNotCancelOrOptionalFields()
    {
        const string screen = "systems/order-sys/ui/order-portal/order-form.yaml";
        Replace(screen, "  - id: submit-button", "  - { id: approval-code, name: 承認コード, kind: input, required: false }\n  - id: submit-button");
        var passed = Path.GetFullPath(Path.Combine(_original, "..", "results", "order-management-passed.json"));
        Assert.Contains("20 / 20 件合格", PageHtml(Export(_copy, _original, "--results", passed), "/"));
        Replace(screen, "required: false", "required: true");
        var html = Export(_copy, _original, "--results", passed);
        Assert.Contains("17 / 20 件合格", PageHtml(html, "/"));
        var review = PageHtml(html, "/review");
        Assert.Contains("承認コード", review);
        Assert.Contains("?case=register-happy", review);
        Assert.DoesNotContain("?case=register-cancel", review);
        var csv = Path.Combine(_work.FullName, "tests.csv");
        Assert.Equal(0, CliApp.Run(["export-tests", _copy, "-o", csv], TextWriter.Null, TextWriter.Null));
        Assert.Contains("承認コード：必須の入力例がありません", File.ReadAllText(csv));
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--strict"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(1, CliApp.Run(["verify-tests", _copy, "--results", passed], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void RuleComparisonShowsOnlyReferencedCasesAndTheirStaleResults()
    {
        Replace("business/tasks/credit-check.yaml", "既存, 取引中, 100万円未満", "既存, 取引中, 90万円未満");
        Replace("business/tasks/credit-check.yaml", "この受注は自動与信審査に進まない。", "審査前に受付を終了する。");
        var passed = Path.GetFullPath(Path.Combine(_original, "..", "results", "order-management-passed.json"));
        var html = Export(_copy, _original, "--results", passed);
        var overview = PageHtml(html, "/");
        var review = PageHtml(html, "/review");
        Assert.Contains("判断規則 1 件、テストケース 3 件、対象外・省略理由 1 件", overview);
        Assert.Contains("17 / 20 件合格", overview);
        Assert.Contains("前版からの変更", review);
        Assert.Contains("既存、取引状態=取引中、<mark>合計金額=100万円未満</mark>", review);
        Assert.Contains("既存、取引状態=取引中、<mark>合計金額=90万円未満</mark>", review);
        Assert.Contains("自動与信審査に進まない。", review);
        Assert.Contains("審査前に受付を終了する。", review);
        Assert.Contains("#/systems/order-sys/use-cases/credit-check?anchor=rule-credit-check%2Fr1", review);
        Assert.Contains("#/business/use-cases/order-fulfillment/scenarios/happy-auto-approved", review);
        Assert.Contains("#/tests/business/order-fulfillment?case=stock-shortage-terminate", review);
        Assert.Contains("#/tests/systems/order-sys/credit-check?case=existing-under-1m", review);
        Assert.DoesNotContain("?case=existing-over-1m", review);
        Assert.Contains("再確認が必要", PageHtml(html, "/tests/systems/order-sys/credit-check"));
    }

    [Fact]
    public void PrimePathsIsOnlyAnHtmlFlagAndCannotReplaceAnOutputPath()
    {
        Assert.Equal(2, CliApp.Run(["export", _copy, "-o", "--prime-paths", "path.html"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, CliApp.Run(["export-tests", _copy, "--prime-paths"], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void ExtendedReviewShowsAnUncoveredPathEvenWhenAllPairsPass()
    {
        const string file = "business/use-cases/order-fulfillment.yaml";
        var yaml = File.ReadAllText(Path.Combine(_copy, file));
        Replace(file, yaml[yaml.IndexOf("  - id: shortage-after-approval", StringComparison.Ordinal)..
            yaml.IndexOf("  - id: register-cancelled", StringComparison.Ordinal)], "");
        var regular = PageHtml(Export(_copy, _original), "/review");
        Assert.Contains("長い経路（プライムパス） · 未評価", regular);
        Assert.Contains("--prime-paths", regular);
        var html = Export(_copy, _original, "--prime-paths");
        Assert.Contains("19 / 20", PageHtml(html, "/"));
        Assert.Contains("19 / 20", PageHtml(html, "/tests"));
        var review = PageHtml(html, "/review");
        Assert.Contains("通常検査で未確認の項目（0 件）", review);
        Assert.Contains("未確認の経路は 1 件", review);
        Assert.Contains("長い経路 1 件", review);
        Assert.Contains("t-approval-approved", review);
        Assert.Contains("t-stock-shortage", review);
        Assert.DoesNotContain("class=\"review-action\"", review);
    }

    [Fact]
    public void LayoutOnlyChangeDoesNotRequireRunningTestsAgain()
    {
        Replace("layouts/screens.yaml", "x: 83.11", "x: 76.00");
        var html = Export(_copy, _original);
        Assert.Contains("判断規則 0 件、テストケース 0 件、対象外・省略理由 0 件", PageHtml(html, "/"));
        Assert.Contains("変更はありません", PageHtml(html, "/review"));
    }

    [Fact]
    public void AddedAndRemovedCasesDoNotCreateDanglingLinks()
    {
        Replace("business/use-cases/order-fulfillment.yaml", "id: register-cancelled", "id: renamed-cancellation");
        var review = PageHtml(Export(_copy, _original), "/review");
        Assert.Contains("テストケース 2 件", review);
        Assert.Contains(">追加</td>", review);
        Assert.Contains(">削除</td>", review);
        Assert.Contains("?case=renamed-cancellation", review);
        Assert.DoesNotContain("?case=register-cancelled", review);
    }

    [Fact]
    public void BusinessDataLinksToAttributesRulesAndOnlyRelevantBusinessScenarios()
    {
        var html = Export(_copy, _original);
        var order = PageHtml(html, "/business/objects/order");
        Assert.Contains("data-anchor=\"attribute-配送先住所\"", order);
        Assert.Contains("#/business?anchor=task-register-order", order);
        Assert.Contains("?anchor=rule-credit-check%2Fr1", order);
        Assert.Contains("?anchor=item-shipping-address", order);
        Assert.Contains("入力・操作するテスト", order);
        var shipment = PageHtml(html, "/business/objects/shipment");
        Assert.Contains("#/tests/business/order-fulfillment?case=happy-auto-approved", shipment);
        Assert.DoesNotContain("#/tests/business/order-fulfillment?case=register-cancelled", shipment);
    }
}
