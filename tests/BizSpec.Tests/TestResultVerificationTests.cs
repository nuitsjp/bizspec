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

    [Fact]
    public void ExpectedTestCaseIdsMatchExportedCsvIds()
    {
        var result = new ModelValidator().LoadAndValidate(OrderManagementDir(), loadImages: false);
        Assert.True(result.IsValid);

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

        Assert.NotEmpty(expectedIds);
        Assert.Equal(csvIds, expectedIds);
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
