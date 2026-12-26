using BizSpec.Yaml.Loading;
using System.Text;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Document;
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

    private static BizSpec.Core.Models.BizSpecModel LoadPurchase()
    {
        var dir = Path.Combine(FindRepoRoot(), "examples", "purchase", "model");
        var result = YamlModelValidator.LoadAndValidate(dir, loadImages: false);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Diagnostics));
        return result.Model!;
    }

    [Fact]
    public void PurchaseIncludesAllBusinessPathsAndAllEightFeatures()
    {
        var model = LoadPurchase();
        var scenarios = Assert.Single(model.BusinessUseCases).Scenarios;
        Assert.Equal(["begin", "submit", "approve", "finish"], scenarios.Single(s => s.Id == "b-01").Path);
        Assert.Equal(["begin", "submit", "return", "resubmit", "approve", "finish"],
            scenarios.Single(s => s.Id == "b-02").Path);
        var cases = TestResultVerifier.CollectExpectedTestCases(model);
        Assert.Equal(new[] { "b-01", "b-02", "b-03", "f-01", "f-02", "f-03", "f-04", "f-05", "f-06", "f-07", "f-08" },
            cases.Select(c => c.Id.Split('/')[^1]).Order(StringComparer.Ordinal));
        var html = new SingleFileHtmlBuilder().BuildAppMarkup(model, false);
        var csv = TestCaseCsvBuilder.Build(model);
        foreach (var test in cases)
        {
            Assert.Contains($"<span class=\"tc-id\">{test.Id}</span>", html);
            Assert.Contains(test.Id + ",", csv);
        }
        const string condition = "申請者が開いた明細は読み取り専用になっている";
        Assert.Contains(condition, html);
        Assert.Contains(condition, csv);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PurchaseRequiresTheInitialApplicationAndAllDecisionOutcomes(bool omitStart)
    {
        var model = LoadPurchase();
        var purchase = model.BusinessUseCases.Single();
        if (omitStart) purchase.Scenarios.Single(s => s.Id == "b-02").Path.RemoveRange(0, 2);
        else purchase.Transitions.RemoveAll(t => t.Id == "return");
        Assert.False(new ModelValidator().Validate(model).IsValid);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EvidenceMustReferenceAnExistingResultOnThatOccurrence(bool badOccurrence)
    {
        var model = LoadPurchase();
        var link = model.BusinessUseCases.Single().Scenarios.Single(s => s.Id == "b-03").Evidence
            .Single(e => e.Transition == "resubmit" && e.Occurrence == 2);
        if (badOccurrence) link.Occurrence = 3;
        else link.Check = "unknown";
        var result = new ModelValidator().Validate(model);
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("確認先 resubmit"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DuplicatePostconditionIdsAreRejectedWithinEachParent(bool atEnd)
    {
        var model = LoadPurchase();
        var conditions = atEnd
            ? model.BusinessUseCases.Single().Nodes.Single(n => n.Kind == "end").Postconditions
            : model.Tasks.Single(t => t.Id == "view").Outcomes.Single().Postconditions;
        conditions.Add(new() { Id = "read-only", Text = "別の確認" });
        var result = new ModelValidator().Validate(model);
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("事後条件 ID 'read-only'"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EditingViewConditionAffectsOnlyViewAndCallingPaths(bool renameId)
    {
        var model = LoadPurchase();
        var before = TestResultVerifier.CollectExpectedTestCases(model).ToDictionary(c => c.Id);
        var condition = model.Tasks.Single(t => t.Id == "view").Outcomes.Single().Postconditions
            .Single(p => p.Id == "read-only");
        if (renameId) condition.Id = "locked";
        else condition.Text = "金額を変更できない";
        var changed = TestResultVerifier.CollectExpectedTestCases(model)
            .Where(c => before[c.Id].Fingerprint != c.Fingerprint).Select(c => c.Id);
        Assert.Equal(["business/purchase/b-01", "business/purchase/b-02", "business/purchase/b-03", "systems/purchase/view/f-08"], changed);
    }

    [Theory]
    [InlineData("spec", 101, 66, 12, 0, 0, 61)]
    [InlineData("examples/order-management", 38, 34, 8, 7, 5, 20)]
    public void ReviewedInventoryAndAllTestConsumersAgree(string target, int transitions, int pairs,
        int outcomes, int checks, int rules, int primePaths)
    {
        var root = FindRepoRoot();
        var modelDir = Path.Combine(root, target);
        var result = YamlModelValidator.LoadAndValidate(modelDir, loadImages: false);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", modelDir, "--strict", "--prime-paths", "--json"], stdout, stderr));
        Assert.Empty(stderr.ToString());
        var report = JsonSerializer.Deserialize<JsonElement>(stdout.ToString());
        var concrete = report.GetProperty("concrete");
        Assert.Equal(0, concrete.GetProperty("covered").GetInt32());
        Assert.Equal(TestResultVerifier.CollectExpectedTestCases(result.Model!).Count, concrete.GetProperty("total").GetInt32());
        Assert.All(concrete.GetProperty("cases").EnumerateArray(), c => Assert.Equal("未作成", c.GetProperty("status").GetString()));
        var coverage = report.GetProperty("coverage");
        var product = coverage.GetProperty("product");
        Assert.True(coverage.GetProperty("complete").GetBoolean());
        Assert.Empty(coverage.GetProperty("uncovered").EnumerateArray());
        Assert.Equal(transitions, product.GetProperty("totalTransitions").GetInt32());
        Assert.Equal(pairs, product.GetProperty("effectiveTotalPairs").GetInt32());
        Assert.Equal(outcomes, coverage.GetProperty("totalOutcomes").GetInt32());
        Assert.Equal(checks, coverage.GetProperty("totalChecks").GetInt32());
        Assert.Equal(rules, coverage.GetProperty("totalRules").GetInt32());
        Assert.Equal(primePaths, report.GetProperty("paths").GetProperty("primePaths").GetArrayLength());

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
        var htmlIds = System.Text.RegularExpressions.Regex.Matches(ViewerHtml.PageHtml(html, "/tests"), "<span class=\"tc-id\">([^<]+)</span>")
            .Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected["testCaseIds"], expectedIds);
        Assert.Equal(expectedIds, report.GetProperty("testCaseIds").Deserialize<string[]>()!.Order(StringComparer.Ordinal));
        Assert.Equal(expectedIds, csvIds);
        Assert.Equal(expectedIds, htmlIds);
        Assert.All(exclusions, item => Assert.Contains(
            System.Net.WebUtility.HtmlEncode(item.GetProperty("reason").GetString()!), html));
    }

    [Theory]
    [InlineData("id,テストケースID,status,fingerprint", "id")]
    [InlineData("id,status,結果,fingerprint", "status")]
    [InlineData("id,結果, STATUS ,fingerprint", "status")]
    [InlineData("id,status,fingerprint,Fingerprint", "fingerprint")]
    [InlineData("id,status,note,備考,fingerprint", "note")]
    public void ResultCsvRejectsAmbiguousColumns(string header, string column)
    {
        var error = Assert.Throws<InvalidDataException>(() => TestResultVerifier.ParseCsv(header));
        Assert.Contains(column, error.Message);
        Assert.Contains("重複", error.Message);
    }

    [Fact]
    public void CsvKeepsQuotedNewlinesAndReportsPhysicalLineOfBadRecord()
    {
        var hash = new string('a', 64);
        var csv = $"id,fingerprint,note,status\r\na,{hash},\"前回,\r\n\"\"passed\"\"\",failed\r\n";
        var row = Assert.Single(TestResultVerifier.ParseCsv(csv));
        Assert.Equal("前回,\r\n\"passed\"", row.Note);
        Assert.Equal(TestExecutionStatus.Failed, row.Status);
        foreach (var tail in new[] { "前回,passed,failed", "passed", "前\"回,passed", "\"前回\"末尾,passed", "\"未完,passed" })
        {
            var error = Assert.Throws<InvalidDataException>(() => TestResultVerifier.ParseCsv(csv + $"b,{hash},{tail}"));
            Assert.Contains("4 行目", error.Message);
        }
    }

    [Fact]
    public void ResultJsonRejectsAnOverwrittenFailure()
    {
        var input = $$"""
            {"results":[{"id":"test","status":"failed","status":"passed","fingerprint":"{{new string('a', 64)}}"}]}
            """;
        Assert.Throws<JsonException>(() => TestResultVerifier.ParseJson(input));
    }

    [Fact]
    public void TestsIncludeCommonAndSpecificPreconditionsInHtmlAndCsv()
    {
        var model = YamlModelValidator.LoadAndValidate(OrderManagementDir(), loadImages: false).Model!;
        var useCase = model.SystemUseCases.Single(u => u.Id == "register-order");
        useCase.Scenarios.Single(s => s.Id == "register-happy").Preconditions.Add(useCase.Preconditions.Single());
        const string task = "顧客から注文依頼を受けている";
        const string login = "営業担当が受注ポータルにログインしている";
        const string screen = "受注一覧画面を開いている";
        var csv = TestCaseCsvBuilder.Build(model);
        var steps = csv.Split("\r\n").Where(line => line.StartsWith("systems/order-sys/register-order/register-happy,")).ToArray();
        Assert.Equal(2, steps.Length);
        Assert.All(steps, step => Assert.Contains($",\"{task}\n{login}\n{screen}\",", step));
        Assert.Contains("顧客マスタと商品在庫が登録されている", csv);

        var html = new SingleFileHtmlBuilder().BuildAppMarkup(model, false);
        var card = ViewerHtml.PageHtml(html, "/systems/order-sys/use-cases/register-order/scenarios/register-happy").Split("</dl>")[0];
        Assert.Contains($"<li>{task}</li><li>{login}</li><li>{screen}</li></ul>", card);
    }

    [Theory]
    [InlineData("order-management-passed.json", 0, 20)]
    [InlineData("order-management-mixed.csv", 1, 18)]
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
        var model = YamlModelValidator.LoadAndValidate(modelDir, loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model);

        var tempFile = Path.Combine(Path.GetTempPath(), $"bizspec-results-{Guid.NewGuid():N}.json");
        try
        {
            var payload = new
            {
                results = expected.Select(e => new { id = e.Id, status = "passed", fingerprint = e.Fingerprint }).ToArray(),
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
        var model = YamlModelValidator.LoadAndValidate(modelDir, loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model);

        var tempFile = Path.Combine(Path.GetTempPath(), $"bizspec-results-{Guid.NewGuid():N}.csv");
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("テストケースID,結果,fingerprint,備考");
            foreach (var e in expected)
            {
                sb.AppendLine($"{e.Id},PASSED,{e.Fingerprint},\"確認済み\"");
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
        var model = YamlModelValidator.LoadAndValidate(modelDir, loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model);
        Assert.True(expected.Count >= 5);

        var failedId = expected[0].Id;
        var skippedId = expected[1].Id;
        var missingId = expected[2].Id;
        var duplicateId = expected[3].Id;
        var staleId = expected[4].Id;
        var previousFingerprint = new string('0', 64);

        var rows = new List<object>
        {
            new { id = failedId, status = "failed", fingerprint = expected[0].Fingerprint, note = "与信判定の期待値不一致" },
            new { id = skippedId, status = "skipped", fingerprint = expected[1].Fingerprint, note = "環境未準備" },
            new { id = duplicateId, status = "passed", fingerprint = expected[3].Fingerprint },
            new { id = duplicateId, status = "passed", fingerprint = expected[3].Fingerprint },
            new { id = staleId, status = "passed", fingerprint = previousFingerprint },
            new { id = "order-sys/unknown-uc/removed-case", status = "passed", fingerprint = previousFingerprint, note = "旧シナリオ" },
            new { id = "order-sys/unknown-uc/removed-case", status = "failed", fingerprint = previousFingerprint },
        };
        foreach (var e in expected.Skip(5))
        {
            rows.Add(new { id = e.Id, status = "passed", fingerprint = e.Fingerprint });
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
            Assert.Contains("重複=2", err);
            Assert.Contains($"合格={expected.Count - 5}", err);
            Assert.Contains("再確認が必要=1", err);
            Assert.Contains($"[再確認が必要] {staleId}", err);
            Assert.Contains($"[失敗] {failedId}", err);
            Assert.Contains("与信判定の期待値不一致", err);
            Assert.Contains($"[スキップ] {skippedId}", err);
            Assert.Contains($"[未対応] {missingId}", err);
            Assert.Contains("[孤立ID] order-sys/unknown-uc/removed-case", err);
            Assert.Contains($"[重複ID] {duplicateId}", err);
            Assert.Contains("[重複ID] order-sys/unknown-uc/removed-case", err);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void GeneratedFilesCannotReplaceModelImagesResultsOrComparisonInputs()
    {
        var directory = Directory.CreateTempSubdirectory("bizspec-exports-");
        try
        {
            var current = CopyModel("current");
            var baseline = CopyModel("baseline");
            var manifest = Path.Combine(current, "bizspec.yaml");
            var baselineManifest = Path.Combine(baseline, "bizspec.yaml");
            var image = Path.Combine(current, "systems", "order-sys", "ui", "order-portal", "order-form.png");
            var results = Path.Combine(directory.FullName, "results.json");
            Assert.Equal(0, Run("export-results-template", current, "-o", results).Exit);
            Assert.Equal(0, Run("export", current, "--results", results, "--baseline", baseline,
                "-o", Path.Combine(directory.FullName, "combined.html")).Exit);
            AssertProtected(manifest, "export", current);
            AssertProtected(manifest, "export-results-template", current);
            AssertProtected(image, "export-tests", current);
            AssertProtected(image, "export-bpmn", current);
            AssertProtected(results, "export", current, "--results", results);
            AssertProtected(baselineManifest, "export", current, "--baseline", baseline);
            AssertProtected(Path.Combine(current, "layouts", "screens.yaml"), "export-tests", current);
            AssertProtected(Path.Combine(baseline, "layouts", "screens.yaml"), "export", current, "--baseline", baseline);
            AssertProtected(Path.Combine(baseline, Path.GetRelativePath(current, image)), "export", current, "--baseline", baseline);
            var bpmn = Path.Combine(directory.FullName, "business.bpmn");
            Assert.Equal(0, Run("export-bpmn", current, "--definitions", "shipping", "-o", bpmn).Exit);
            AssertProtected(bpmn, "render-bpmn", bpmn);

            string CopyModel(string name)
            {
                var source = OrderManagementDir();
                var destination = Path.Combine(directory.FullName, name);
                foreach (var from in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(destination, Path.GetRelativePath(source, from));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(from, to);
                }
                return destination;
            }

            static (int Exit, string Error) Run(params string[] args)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                return (CliApp.Run(args, stdout, stderr), stderr.ToString());
            }

            static void AssertProtected(string path, params string[] command)
            {
                var original = File.ReadAllBytes(path);
                var result = Run([.. command, "-o", path]);
                Assert.Equal(1, result.Exit);
                Assert.Contains("出力先が入力ファイルと同じです", result.Error);
                Assert.Equal(original, File.ReadAllBytes(path));
            }
        }
        finally
        {
            TemporaryFolder.Delete(directory.FullName);
        }
    }

    [Fact]
    public void FingerprintsTrackChangedTestBehaviorAndIgnoreScreenImages()
    {
        var model = YamlModelValidator.LoadAndValidate(OrderManagementDir(), loadImages: false).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model).ToDictionary(test => test.Id);

        var screen = model.UserInterfaces.SelectMany(ui => ui.ScreenSpecs).First();
        screen.Image = "updated-layout.png";
        Assert.Equal(expected.Values, TestResultVerifier.CollectExpectedTestCases(model));

        var useCase = model.BusinessUseCases.First();
        var scenario = useCase.Scenarios.First();
        var changedId = $"business/{useCase.Id}/{scenario.Id}";
        scenario.Preconditions.Add("追加の事前条件");
        var changed = TestResultVerifier.CollectExpectedTestCases(model);
        Assert.NotEqual(expected[changedId].Fingerprint, changed.Single(test => test.Id == changedId).Fingerprint);
        Assert.All(changed.Where(test => test.Id != changedId), test => Assert.Equal(expected[test.Id], test));
    }

    [Fact]
    public void FingerprintsTreatConditionAndItemOrderAsPresentation()
    {
        var model = YamlModelValidator.LoadAndValidate(OrderManagementDir(), loadImages: false).Model!;
        var task = model.Tasks.First(task => task.DecisionTable is not null);
        var outcome = task.Outcomes.First();
        task.Preconditions.AddRange(["入力を確認済み", "担当を確認済み"]);
        outcome.Postconditions.AddRange([new() { Id = "saved", Text = "結果を保存" }, new() { Id = "done", Text = "処理を終了" }]);
        var before = TestResultVerifier.CollectExpectedTestCases(model);

        task.Preconditions.Reverse();
        outcome.Postconditions.Reverse();
        task.DecisionTable!.Conditions.Reverse();
        foreach (var rule in task.DecisionTable.Rules) rule.When.Reverse();
        foreach (var ui in model.UserInterfaces)
        {
            ui.Transitions.Reverse();
            foreach (var spec in ui.ScreenSpecs)
            {
                spec.Items.Reverse();
                foreach (var item in spec.AllItems())
                {
                    item.Validations.Reverse();
                    item.Items.Reverse();
                }
            }
        }
        Assert.Equal(before, TestResultVerifier.CollectExpectedTestCases(model));

        task.DecisionTable.Conditions[0] += "（条件を変更）";
        var results = before.Select((test, index) =>
            new TestResultEntry(test.Id, TestExecutionStatus.Passed, null, index + 1, test.Fingerprint)).ToArray();
        var changed = TestResultVerifier.Verify(model, results);
        Assert.NotEmpty(changed.Stale);
        Assert.False(changed.IsSuccess);
        Assert.NotEmpty(changed.Passed);
        Assert.Equal(before.Count, changed.Stale.Count + changed.Passed.Count);
    }

    [Fact]
    public void FingerprintsDetectChangesToAnExercisedInputAndAnOutcome()
    {
        var model = YamlModelValidator.LoadAndValidate(OrderManagementDir(), loadImages: false).Model!;
        const string testId = "systems/order-sys/register-order/register-happy";
        string Fingerprint() => TestResultVerifier.CollectExpectedTestCases(model).Single(test => test.Id == testId).Fingerprint;

        var original = Fingerprint();
        var item = model.UserInterfaces.SelectMany(ui => ui.ScreenSpecs)
            .Single(spec => spec.Id == "order-form").AllItems().Single(item => item.Id == "item-quantity");
        item.Required = !item.Required;
        var changedInput = Fingerprint();
        Assert.NotEqual(original, changedInput);

        var useCase = model.SystemUseCases.Single(useCase => useCase.Id == "register-order");
        var outcomeId = useCase.Scenarios.Single(scenario => scenario.Id == "register-happy").Outcome;
        model.Tasks.Single(task => task.Id == useCase.Refines).Outcomes.Single(outcome => outcome.Id == outcomeId)
            .Postconditions.Add(new() { Id = "show", Text = "登録済みの明細を表示する" });
        Assert.NotEqual(changedInput, Fingerprint());
    }

    [Theory]
    [InlineData(".json", "{\"results\":[{\"id\":\"a/b/c\",\"status\":\"unknown\"}]}")]
    [InlineData(".json", "[]")]
    [InlineData(".json", "{\"results\":[{\"id\":\"a/b/c\",\"status\":\"passed\"}]}")]
    [InlineData(".csv", "id,status,fingerprint\na,passed,invalid\n")]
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
