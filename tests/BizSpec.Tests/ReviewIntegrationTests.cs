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
    public void RuleComparisonShowsOnlyReferencedCasesAndTheirStaleResults()
    {
        Replace("business/tasks/credit-check.yaml", "既存, 取引中, 100万円未満", "既存, 取引中, 90万円未満");
        Replace("business/tasks/credit-check.yaml", "この受注は自動与信審査に進まない。", "審査前に受付を終了する。");
        var passed = Path.GetFullPath(Path.Combine(_original, "..", "results", "order-management-passed.json"));
        var html = Export(_copy, _original, "--results", passed);
        var overview = PageHtml(html, "/");
        var review = PageHtml(html, "/review");
        Assert.Contains("判断規則 1 件、テストケース 3 件、対象外・省略理由 1 件", overview);
        Assert.Contains("16 / 19 件合格", overview);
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
