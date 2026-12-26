using System.Net.Http.Json;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Document;
using BizSpec.Yaml.Editing;
using BizSpec.Yaml.Loading;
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

    public void Dispose() => TemporaryFolder.Delete(_work.FullName);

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
    public async Task IncrementalUpdatesMatchCompleteRenderingAcrossRelatedBusinesses()
    {
        const string flow = "business/use-cases/order-fulfillment.yaml";
        var original = File.ReadAllText(Path.Combine(_copy, flow));
        File.WriteAllText(Path.Combine(_copy, "business/use-cases/other.yaml"),
            original.Replace("id: order-fulfillment", "id: other").Replace("name: 受注から出荷まで", "name: 別の受注業務"));
        await using var server = new BizSpecDevServer(_copy);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        var initial = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        var revision = initial.GetProperty("revision").GetString();

        async Task CheckEdit(string file, string[] path, string value)
        {
            using var edit = await http.PostAsJsonAsync("/api/edit", new
            {
                file, path, value, expectedVersion = FileRevision.Read(Path.Combine(_copy, file)),
            });
            edit.EnsureSuccessStatusCode();
            using var response = await http.GetAsync($"/api/snapshot?since={revision}");
            response.EnsureSuccessStatusCode();
            var metrics = string.Join(", ", response.Headers.GetValues("Server-Timing"));
            Assert.Matches(@"pages;dur=\d+\.\d+, snapshot;dur=\d+\.\d+", metrics);
            var delta = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains(value, delta.GetProperty("appHtml").GetString());
            revision = delta.GetProperty("revision").GetString();

            var full = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
            var model = YamlModelValidator.LoadAndValidate(_copy).Model!;
            var expected = new SingleFileHtmlBuilder().BuildAppMarkup(model, isDevMode: true);
            Assert.Equal(expected, full.GetProperty("appHtml").GetString());
        }

        await CheckEdit(flow, ["name"], "変更した業務名");
        await CheckEdit(flow, ["scenarios", "id=happy-auto-approved", "name"], "判断規則を確認するシナリオ");
        await CheckEdit("business/tasks/register-order.yaml", ["name"], "共通の受注登録");
        await CheckEdit("business/use-cases/other.yaml", ["summary"], "別の業務の説明を更新する");
    }

    [Fact]
    public void ComparingInventoriesCatchesAWholeUseCaseMissingFromAnOtherwiseCompleteModel()
    {
        File.Delete(Path.Combine(_copy, "business/use-cases/cancel-order.yaml"));
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--strict"], TextWriter.Null, error));
        Assert.Equal(0, CliApp.Run(["validate", _copy, "--baseline", _original], output, error));
        Assert.Contains("テストケース 20 → 19", output.ToString());
        Assert.Contains("遷移 38 → 36", output.ToString());
        var ids = new[] { "business/use-cases/cancel-order.yaml", "business/use-cases/cancel-order/t-released", "business/cancel-order/cancel-before-shipment" };
        var html = Export(_copy, _original);
        Assert.Contains("前版からの削除あり", PageHtml(html, "/"));
        var review = PageHtml(html, "/review");
        foreach (var id in ids)
        {
            Assert.Contains("[削除] " + id, output.ToString());
            Assert.Contains($"<code>{id}</code>", review);
        }
        Assert.DoesNotContain("href=\"#/business/use-cases/cancel-order", review);
        using var json = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--baseline=" + _original, "--strict", "--json"], json, error));
        using var document = JsonDocument.Parse(json.ToString());
        var root = document.RootElement;
        Assert.True(root.GetProperty("valid").GetBoolean());
        Assert.False(root.GetProperty("success").GetBoolean());
        var inventory = root.GetProperty("inventory");
        Assert.True(inventory.GetProperty("hasRemovals").GetBoolean());
        Assert.Equal(2, inventory.GetProperty("transitions").GetProperty("removed").GetArrayLength());
        Assert.Equal(ids[2], inventory.GetProperty("testCases").GetProperty("removed")[0].GetString());
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public void StrictComparisonChecksIdsEvenWhenTheCountDoesNotChange()
    {
        Replace("business/use-cases/cancel-order.yaml", "t-released", "t-new");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--baseline", _original, "--strict"], output, error));
        Assert.Contains("遷移 38 → 38 (追加=1, 削除=1)", output.ToString());
        Assert.Contains("削除した項目", error.ToString());
        Assert.DoesNotContain("網羅判定に合格しませんでした", error.ToString());
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--baseline", _copy, "--strict"], TextWriter.Null, error));
    }

    [Fact]
    public void InvalidBaselineDoesNotYieldASuccessfulOrPartialComparison()
    {
        File.WriteAllText(Path.Combine(_copy, "bizspec.yaml"), "name: [");
        using var json = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", _original, "--baseline", _copy, "--json"], json, TextWriter.Null));
        using var document = JsonDocument.Parse(json.ToString());
        var root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.True(root.GetProperty("baselineErrors").GetArrayLength() > 0);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("inventory").ValueKind);
        Assert.Equal(2, CliApp.Run(["validate", _original, "--baseline", "--strict"], TextWriter.Null, TextWriter.Null));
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
        var review = PageHtml(html, "/review").Split("data-anchor=\"changes\"")[1].Split("</section>")[0];
        Assert.Contains("承認コード", review);
        Assert.Contains("/scenarios/register-happy\"", review);
        Assert.DoesNotContain("/scenarios/register-cancel\"", review);
        var csv = Path.Combine(_work.FullName, "tests.csv");
        Assert.Equal(0, CliApp.Run(["export-tests", _copy, "-o", csv], TextWriter.Null, TextWriter.Null));
        Assert.Contains("承認コード：必須の入力例がありません", File.ReadAllText(csv));
        Assert.Equal(1, CliApp.Run(["validate", _copy, "--strict"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(1, CliApp.Run(["verify-tests", _copy, "--results", passed], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void ChangingAnInputLinksBusinessAndSystemButOnlyListsItsSubmittingCases()
    {
        const string screen = "systems/order-sys/ui/order-portal/order-form.yaml";
        Replace(screen, "name: 顧客コード", "name: 顧客コード\n    required: true");
        var passed = Path.GetFullPath(Path.Combine(_original, "..", "results", "order-management-passed.json"));
        var review = PageHtml(Export(_copy, _original, "--results", passed), "/review");
        var impact = review.Split("class=\"rule-change spec-change\"")[1].Split("</article>")[0];
        Assert.Contains("<mark>任意</mark>", impact);
        Assert.Contains("<mark>必須</mark>", impact);
        Assert.Contains("#/systems/order-sys/ui/order-portal/screens/order-form?anchor=item-customer-code", impact);
        Assert.Contains("#/business/use-cases/order-fulfillment", impact);
        Assert.Contains("#/systems/order-sys/use-cases/register-order", impact);
        Assert.Contains("#/systems/order-sys/use-cases/register-order/scenarios/register-happy\"", impact);
        Assert.DoesNotContain("#/business/use-cases/order-fulfillment/scenarios/", impact);
        Assert.DoesNotContain("/scenarios/register-cancel\"", impact);
        Assert.Equal(3, impact.Split("再確認が必要").Length - 1);
    }

    [Fact]
    public void OutcomeChangeOnlyListsScenariosThatReachedItAndEscapesText()
    {
        Replace("business/tasks/register-order.yaml", "受注と受注明細が受注管理システムに保存されている", "受注と明細が<保存済み>になる");
        var review = PageHtml(Export(_copy, _original), "/review").Split("data-anchor=\"changes\"")[1].Split("</section>")[0];
        Assert.Contains("作業結果 ·", review);
        Assert.Contains("register-order?anchor=outcome-registered", review);
        Assert.Contains("<mark>pc-1: 受注と受注明細が受注管理システムに保存されている</mark>", review);
        Assert.Contains("&lt;保存済み&gt;", review);
        Assert.DoesNotContain("<保存済み>", review);
        Assert.Contains("/scenarios/happy-manual-approved\"", review);
        Assert.Contains("/scenarios/register-validation-recovery\"", review);
        Assert.DoesNotContain("/scenarios/register-stopped-customer\"", review);
        Assert.DoesNotContain("/scenarios/register-cancel\"", review);
    }

    [Theory]
    [InlineData("business/tasks/register-order.yaml", "顧客から注文依頼を受けている", true, true)]
    [InlineData("business/use-cases/order-fulfillment.yaml", "顧客マスタと商品在庫が登録されている", true, false)]
    [InlineData("systems/order-sys/use-cases/register-order.yaml", "営業担当が受注ポータルにログインしている", false, true)]
    public void CommonPreconditionsShowOnlyChangedTestLayers(string file, string before, bool business, bool system)
    {
        Replace(file, before, "追加の条件を満たしている");
        var review = PageHtml(Export(_copy, _original), "/review").Split("data-anchor=\"changes\"")[1].Split("</section>")[0];
        Assert.Contains("共通の事前条件", review);
        Assert.Contains($"<mark>{before}</mark>", review);
        Assert.Contains("<mark>追加の条件を満たしている</mark>", review);
        Assert.Equal(business, review.Contains("/scenarios/happy-auto-approved\"", StringComparison.Ordinal));
        Assert.Equal(system, review.Contains("/scenarios/register-happy\"", StringComparison.Ordinal));
        Assert.DoesNotContain("/scenarios/cancel-before-shipment\"", review);
    }

    [Fact]
    public void RuleComparisonShowsOnlyReferencedCasesAndTheirStaleResults()
    {
        Replace("business/tasks/credit-check.yaml", "既存, 取引中, 100万円未満", "既存, 取引中, 90万円未満");
        Replace("business/tasks/credit-check.yaml", "この受注は自動与信審査に進まない。", "審査前に受付を終了する。");
        var passed = Path.GetFullPath(Path.Combine(_original, "..", "results", "order-management-passed.json"));
        var html = Export(_copy, _original, "--results", passed);
        var overview = PageHtml(html, "/");
        var review = PageHtml(html, "/review").Split("data-anchor=\"changes\"")[1].Split("</section>")[0];
        Assert.Contains("判断規則 1 件、テストケース 3 件、対象外・省略理由 1 件", overview);
        Assert.Contains("17 / 20 件合格", overview);
        Assert.Contains("前版からの変更", review);
        Assert.Contains("既存、取引状態=取引中、<mark>合計金額=100万円未満</mark>", review);
        Assert.Contains("既存、取引状態=取引中、<mark>合計金額=90万円未満</mark>", review);
        Assert.Contains("自動与信審査に進まない。", review);
        Assert.Contains("審査前に受付を終了する。", review);
        Assert.Contains("#/systems/order-sys/use-cases/credit-check?anchor=rule-credit-check%2Fr1", review);
        Assert.Contains("#/business/use-cases/order-fulfillment/scenarios/happy-auto-approved", review);
        Assert.Contains("#/business/use-cases/order-fulfillment/scenarios/stock-shortage-terminate\"", review);
        Assert.Contains("#/systems/order-sys/use-cases/credit-check/scenarios/existing-under-1m\"", review);
        Assert.DoesNotContain("/scenarios/existing-over-1m\"", review);
        Assert.Contains("再確認が必要", PageHtml(html, "/systems/order-sys/use-cases/credit-check/scenarios/existing-under-1m"));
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
        Assert.Contains("/scenarios/renamed-cancellation\"", review);
        Assert.DoesNotContain("/scenarios/register-cancelled\"", review);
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
        Assert.Contains("#/business/use-cases/order-fulfillment/scenarios/happy-auto-approved\"", shipment);
        Assert.DoesNotContain("#/business/use-cases/order-fulfillment/scenarios/register-cancelled\"", shipment);
    }
}
