using System.Text;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Core.Generation;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class TestResultVerificationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "bizspec.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("リポジトリー ルートが見つかりません。");
    }

    private static string OrderManagementDir() =>
        Path.Combine(FindRepoRoot(), "examples", "order-management");

    [Theory]
    [InlineData("spec", 93, 67, 12, 0, 0)]
    [InlineData("examples/order-management", 38, 34, 8, 7, 5)]
    public void ReviewedInventoryAndAllTestConsumersAgree(string target, int transitions, int pairs,
        int outcomes, int checks, int rules)
    {
        var root = FindRepoRoot();
        var modelDir = Path.Combine(root, target);
        var result = new ModelValidator().LoadAndValidate(modelDir, loadImages: false);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, CliApp.Run(["validate", modelDir, "--strict", "--json"], stdout, stderr));
        Assert.Empty(stderr.ToString());
        var report = JsonSerializer.Deserialize<JsonElement>(stdout.ToString());
        var coverage = report.GetProperty("coverage");
        var product = coverage.GetProperty("product");
        Assert.True(coverage.GetProperty("complete").GetBoolean());
        Assert.Empty(coverage.GetProperty("uncovered").EnumerateArray());
        Assert.Equal(transitions, product.GetProperty("totalTransitions").GetInt32());
        Assert.Equal(pairs, product.GetProperty("effectiveTotalPairs").GetInt32());
        Assert.Equal(outcomes, coverage.GetProperty("totalOutcomes").GetInt32());
        Assert.Equal(checks, coverage.GetProperty("totalChecks").GetInt32());
        Assert.Equal(rules, coverage.GetProperty("totalRules").GetInt32());

        // ファイルや遷移が失われて分母まで減ると、割合だけでは検出できない。
        var inventory = Path.Combine(root, "tests", "BizSpec.Tests", "Baselines", Path.GetFileName(target) + ".json");
        var expected = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(inventory))!;
        Assert.Equal(expected["files"], report.GetProperty("files").Deserialize<string[]>());
        Assert.Equal(expected["transitionIds"], report.GetProperty("transitionIds").Deserialize<string[]>());
        var exclusions = coverage.GetProperty("excluded").EnumerateArray().ToArray();
        Assert.Equal(expected["excluded"], exclusions.Select(item =>
            item.GetProperty("route").GetString() + "/" + item.GetProperty("id").GetString()).Order(StringComparer.Ordinal));
        Assert.All(exclusions, item => Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("reason").GetString())));
        Assert.Equal(exclusions.Length, product.GetProperty("excludedPairs").GetInt32()
            + coverage.GetProperty("excludedRules").GetInt32() + coverage.GetProperty("excludedChecks").GetInt32());

        var expectedIds = TestResultVerifier.CollectExpectedTestCases(result.Model!)
            .Select(e => e.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        var csv = TestCaseCsvBuilder.Build(result.Model!);
        var csvIds = ReadCsvFirstColumn(csv)
            .Skip(1)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        var html = new SingleFileHtmlBuilder().BuildAppMarkup(result.Model!, false);
        var htmlIds = System.Text.RegularExpressions.Regex.Matches(html, "<span class=\"tc-id\">([^<]+)</span>")
            .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected["testCaseIds"], expectedIds);
        Assert.Equal(expectedIds, report.GetProperty("testCaseIds").Deserialize<string[]>()!.Order(StringComparer.Ordinal));
        Assert.Equal(expectedIds, csvIds);
        Assert.Equal(expectedIds, htmlIds);
        Assert.All(exclusions, item => Assert.Contains(
            System.Net.WebUtility.HtmlEncode(item.GetProperty("reason").GetString()!), html));
    }

    [Theory]
    [InlineData("order-management-passed.json", 0, 19)]
    [InlineData("order-management-mixed.csv", 1, 17)]
    public void ExampleResultsReflectTheCurrentModel(string filename, int exitCode, int passed)
    {
        var file = Path.Combine(FindRepoRoot(), "examples", "results", filename);
        using var output = new StringWriter();
        Assert.Equal(exitCode, CliApp.Run(["verify-tests", OrderManagementDir(), "--results", file], output, output));
        Assert.Contains($"合格={passed}", output.ToString());
        Assert.Contains("未対応=0, 孤立=0, 重複=0", output.ToString());
        if (exitCode == 1) Assert.Contains("失敗=1, スキップ=1", output.ToString());
    }

    private static List<string> ReadCsvFirstColumn(string csv)
    {
        var result = new List<string>();
        var field = new StringBuilder();
        var col = 0;
        var inQuotes = false;
        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else if (col == 0) field.Append(ch);
                continue;
            }
            if (ch == '"' && field.Length == 0 && col == 0) inQuotes = true;
            else if (ch == '"') inQuotes = true;
            else if (ch == ',') { if (col == 0) result.Add(field.ToString()); field.Clear(); col++; }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                if (col == 0 && field.Length > 0) result.Add(field.ToString());
                field.Clear();
                col = 0;
            }
            else if (col == 0) field.Append(ch);
        }
        if (col == 0 && field.Length > 0) result.Add(field.ToString());
        return result;
    }

    [Fact]
    public void VerifyTestsSucceedsWhenAllExpectedCasesPassInJson()
    {
        var modelDir = OrderManagementDir();
        var model = new ModelValidator().LoadAndValidate(modelDir, loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model);

        var tempFile = Path.Combine(Path.GetTempPath(), $"bizspec-results-{Guid.NewGuid():N}.json");
        try
        {
            var payload = new
            {
                results = expected.Select(e => new { id = e.Id, status = "passed" }).ToArray(),
            };
            File.WriteAllText(tempFile, JsonSerializer.Serialize(payload), new UTF8Encoding(false));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliApp.Run(["verify-tests", modelDir, "--results", tempFile], stdout, stderr);

            Assert.Equal(0, exit);
            Assert.Contains("実テスト突合合格", stdout.ToString());
            Assert.Contains($"合格={expected.Count}", stdout.ToString());
            Assert.Empty(stderr.ToString());
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void VerifyTestsSucceedsWithJapaneseCsvHeadersAndBom()
    {
        var modelDir = OrderManagementDir();
        var model = new ModelValidator().LoadAndValidate(modelDir, loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model);

        var tempFile = Path.Combine(Path.GetTempPath(), $"bizspec-results-{Guid.NewGuid():N}.csv");
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("テストケースID,結果,備考");
            foreach (var e in expected)
            {
                sb.AppendLine($"{e.Id},PASSED,\"確認済み\"");
            }
            File.WriteAllText(tempFile, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliApp.Run(["verify-tests", modelDir, "-r", tempFile], stdout, stderr);

            Assert.Equal(0, exit);
            Assert.Contains("実テスト突合合格", stdout.ToString());
            Assert.Empty(stderr.ToString());
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void VerifyTestsDetectsFailedSkippedMissingUnexpectedAndDuplicateIds()
    {
        var modelDir = OrderManagementDir();
        var model = new ModelValidator().LoadAndValidate(modelDir, loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model);
        Assert.True(expected.Count >= 4);

        var failedId = expected[0].Id;
        var skippedId = expected[1].Id;
        var missingId = expected[2].Id;
        var duplicateId = expected[3].Id;

        var rows = new List<object>
        {
            new { id = failedId, status = "failed", note = "与信判定の期待値不一致" },
            new { id = skippedId, status = "skipped", note = "環境未準備" },
            new { id = duplicateId, status = "passed" },
            new { id = duplicateId, status = "passed" },
            new { id = "order-sys/unknown-uc/removed-case", status = "passed", note = "旧シナリオ" },
        };
        foreach (var e in expected.Skip(4))
        {
            rows.Add(new { id = e.Id, status = "passed" });
        }

        var tempFile = Path.Combine(Path.GetTempPath(), $"bizspec-results-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, JsonSerializer.Serialize(new { results = rows }), new UTF8Encoding(false));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliApp.Run(["verify-tests", modelDir, "--results", tempFile], stdout, stderr);

            Assert.Equal(1, exit);
            var err = stderr.ToString();
            Assert.Contains("実テスト突合失敗", err);
            Assert.Contains("失敗=1", err);
            Assert.Contains("スキップ=1", err);
            Assert.Contains("未対応=1", err);
            Assert.Contains("孤立=1", err);
            Assert.Contains("重複=1", err);
            Assert.Contains($"[失敗] {failedId}", err);
            Assert.Contains("与信判定の期待値不一致", err);
            Assert.Contains($"[スキップ] {skippedId}", err);
            Assert.Contains($"[未対応] {missingId}", err);
            Assert.Contains("[孤立ID] order-sys/unknown-uc/removed-case", err);
            Assert.Contains($"[重複ID] {duplicateId}", err);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Theory]
    [InlineData(".json", "{\"results\":[{\"id\":\"a/b/c\",\"status\":\"unknown\"}]}")]
    [InlineData(".json", "[]")]
    [InlineData(".csv", "foo,bar\na,passed\n")]
    [InlineData(".txt", "a,passed\n")]
    public void VerifyTestsRejectsMalformedResultFiles(string ext, string content)
    {
        var modelDir = OrderManagementDir();
        var tempFile = Path.Combine(Path.GetTempPath(), $"bizspec-bad-{Guid.NewGuid():N}{ext}");
        try
        {
            File.WriteAllText(tempFile, content, new UTF8Encoding(false));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliApp.Run(["verify-tests", modelDir, "--results", tempFile], stdout, stderr);

            Assert.Equal(1, exit);
            Assert.Contains("読み込めませんでした", stderr.ToString());
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
