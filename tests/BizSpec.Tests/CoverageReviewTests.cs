using BizSpec.Yaml.Loading;
using System.Text.Json;
using System.Text.RegularExpressions;
using BizSpec.Cli;
using BizSpec.Document;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class CoverageReviewTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bizspec-review-");

    public CoverageReviewTests()
    {
        Write("bizspec.yaml", "schema_version: \"0.1\"\nname: テスト用の業務\n");
        Write("business/actors.yaml", "actors: [{id: staff, name: 担当者}]\n");
        Write("business/objects.yaml", "objects: []\n");
    }

    private void Write(string relative, string contents)
    {
        var path = Path.Combine(_dir.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    private (int Exit, string Text, string Error) Run(string command, params string[] options)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = CliApp.Run([command, _dir.FullName, .. options], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private JsonElement ValidateJson(int exit, params string[] options)
    {
        var result = Run("validate", ["--json", .. options]);
        Assert.True(result.Exit == exit, result.Text + result.Error);
        Assert.Empty(result.Error);
        return JsonSerializer.Deserialize<JsonElement>(result.Text);
    }

    public void Dispose() => TemporaryFolder.Delete(_dir.FullName);

    [Fact]
    public void EmptyModelIsNotAPassingTestSuiteAndInvalidJsonReportIncludesDiagnostics()
    {
        Assert.True(ValidateJson(0).GetProperty("valid").GetBoolean());
        var json = ValidateJson(1, "--strict");
        Assert.False(json.GetProperty("coverage").GetProperty("complete").GetBoolean());
        Write("results.json", """{"results":[]}""");
        var verify = Run("verify-tests", "--results", Path.Combine(_dir.FullName, "results.json"));
        Assert.Equal(1, verify.Exit);
        Assert.Contains("テストケース", verify.Error);
        Write("business/tasks/missing.yml", "id: missing");
        json = ValidateJson(1);
        Assert.False(json.GetProperty("valid").GetBoolean());
        Assert.Contains(json.GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("file").GetString() == "business/tasks/missing.yml");
        Assert.Equal(JsonValueKind.Null, json.GetProperty("coverage").ValueKind);
    }

    private void WriteManualProcess(bool both = true)
    {
        Write("business/tasks/review.yaml", """
            id: review
            name: 申請を審査する
            kind: manual
            actor: staff
            outcomes: [{id: approved, name: 承認}, {id: rejected, name: 却下}]
            process:
              nodes:
                - {id: start, kind: start}
                - {id: kind, kind: decision, name: 提出方法}
                - {id: receive, kind: merge}
                - {id: check, kind: decision, name: 判定}
                - {id: ok, kind: end, outcome: approved}
                - {id: ng, kind: end, outcome: rejected}
              transitions:
                - {id: read, from: start, to: kind}
                - {id: paper, from: kind, guard: 紙, to: receive}
                - {id: digital, from: kind, guard: 電子, to: receive}
                - {id: inspect, from: receive, to: check}
                - {id: accept, from: check, guard: 不備なし, to: ok}
                - {id: reject, from: check, guard: 不備あり, to: ng}
              scenarios:
                - id: paper-ok
                  name: 紙の申請を承認する
                  path: [read, paper, inspect, accept]
                  outcome: approved
            """ + (both ? "\n    - {id: digital-ng, name: 電子申請を却下する, path: [read, digital, inspect, reject], outcome: rejected}\n" : ""));
    }

    [Fact]
    public void FailedCsvGenerationKeepsTheExistingFile()
    {
        var output = Path.Combine(_dir.FullName, "cases.csv");
        File.WriteAllText(output, "previous");
        var model = new BizSpecModel
        {
            Manifest = new(), Actors = [], Objects = [], Tasks = [], BusinessUseCases = [],
            Systems = [new() { SystemUseCases = [new() { Refines = "missing", Scenarios = [new()] }] }]
        };
        Assert.Throws<KeyNotFoundException>(() => TestCaseCsvBuilder.ExportToFile(model, output));
        Assert.Equal("previous", File.ReadAllText(output));
    }

    [Fact]
    public void MissingDefinitionsStillReportOnlyEndConditionsWithoutEvidence()
    {
        Write("business/tasks/read.yaml", """
            id: read
            name: 確認する
            kind: manual
            actor: staff
            outcomes: [{id: ok, name: 確認済み, postconditions: [{id: checked, text: 確認済み}]}]
            """);
        Write("business/use-cases/flow.yaml", """
            id: flow
            name: 受け付ける
            nodes:
              - {id: start, kind: start}
              - {id: check, kind: task, task: read}
              - id: end
                kind: end
                name: 完了
                postconditions: [{id: checked, text: 確認済み}, {id: saved, text: 保存済み}]
            transitions:
              - {id: begin, from: start, to: check}
              - {id: finish, from: check, to: end, outcome: ok}
            scenarios:
              - id: normal
                name: 受付
                path: [begin, finish]
                evidence: [{end: end, condition: checked, transition: finish, occurrence: 1, check: checked}]
            """);
        Write("definitions.json", "[]");
        foreach (var options in new[] { Array.Empty<string>(), new[] { "--definitions", Path.Combine(_dir.FullName, "definitions.json") } })
        {
            var cases = ValidateJson(0, options).GetProperty("concrete").GetProperty("cases");
            var item = Assert.Single(cases.EnumerateArray());
            Assert.Equal(["具体的なテスト仕様", "end/saved の確認先"], item.GetProperty("missing").Deserialize<string[]>()!);
        }
    }

    [Fact]
    public void StrictGapsIncludeManualProcessAndSuggestionsHaveMatchingEndOutcomes()
    {
        WriteManualProcess(both: false);
        var result = ValidateJson(1, "--strict", "--suggest");
        var review = result.GetProperty("coverage");
        Assert.Equal(1, review.GetProperty("scenarios").GetInt32());
        Assert.Equal(2, review.GetProperty("totalOutcomes").GetInt32());
        Assert.Contains(review.GetProperty("uncovered").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "作業結果" && e.GetProperty("item").GetString() == "却下");
        var paths = result.GetProperty("paths");
        Assert.Empty(paths.GetProperty("unresolved").EnumerateArray());
        Assert.Contains(paths.GetProperty("suggestions").EnumerateArray(), p => p.GetProperty("outcome").GetString() == "rejected");
        var test = Run("validate", "--suggest");
        Assert.Equal(0, test.Exit);
        Assert.Contains("business/tasks/review.yaml", test.Text);
        Assert.Contains("outcome: rejected", test.Text);
    }

    [Fact]
    public void PrimePathsAreOptionalAndDifferentiateCombinationsBeyondPairs()
    {
        WriteManualProcess();
        var review = ValidateJson(1, "--strict").GetProperty("coverage");
        Assert.True(review.GetProperty("complete").GetBoolean());
        var paths = ValidateJson(1, "--strict", "--prime-paths", "--suggest").GetProperty("paths");
        Assert.Equal(4, paths.GetProperty("primePaths").GetArrayLength());
        Assert.Equal(2, paths.GetProperty("uncoveredPrimePaths").GetInt32());
        Assert.Equal(2, paths.GetProperty("suggestions").GetArrayLength());
        Assert.Empty(paths.GetProperty("unresolved").EnumerateArray());
        Assert.False(paths.GetProperty("limitReached").GetBoolean());
        Assert.Equal(0, Run("validate", "--prime-paths").Exit);
        var file = Path.Combine(_dir.FullName, "review.html");
        Assert.Equal(0, Run("export", "--prime-paths", "-o", file).Exit);
        var reviewHtml = ViewerHtml.PageHtml(File.ReadAllText(file), "/review");
        Assert.Contains("長い経路（プライムパス） · 2 / 4", reviewHtml);
        Assert.Contains("未確認の経路は 2 件", reviewHtml);
        Assert.Contains("#/business/tasks/review?path=", reviewHtml);
    }

    [Fact]
    public void ParallelPrimePathsFollowCausesRatherThanExecutionOrder()
    {
        Write("business/use-cases/fork.yaml", """
            id: fork
            name: 並行の業務
            nodes:
              - {id: s, kind: start}
              - {id: split, kind: fork}
              - {id: join, kind: join}
              - {id: e, kind: end, name: 完了}
            transitions:
              - {id: begin, from: s, to: split}
              - {id: left, from: split, to: join}
              - {id: right, from: split, to: join}
              - {id: finish, from: join, to: e}
            scenarios:
              - {id: both, name: 両方を実施する, path: [begin, left, right, finish]}
            """);
        var result = ValidateJson(1, "--strict", "--prime-paths");
        var paths = result.GetProperty("paths").GetProperty("primePaths").EnumerateArray().ToList();
        Assert.Equal(2, paths.Count);
        Assert.All(paths, p => Assert.True(p.GetProperty("covered").GetBoolean()));
        var file = Path.Combine(_dir.FullName, "business/use-cases/fork.yaml");
        Write("business/use-cases/fork.yaml", File.ReadAllText(file).Split("scenarios:")[0]);
        var suggestion = Assert.Single(ValidateJson(1, "--strict", "--suggest")
            .GetProperty("paths").GetProperty("suggestions").EnumerateArray());
        Assert.Equal(new[] { "begin", "left", "right", "finish" }, suggestion.GetProperty("path").Deserialize<string[]>());
    }

    [Theory]
    [InlineData("json")]
    [InlineData("csv")]
    public void TemplatesAndAllThreeConsumersAgreeAndResultsCannotBeOverwritten(string extension)
    {
        WriteManualProcess();
        var model = YamlModelValidator.LoadAndValidate(_dir.FullName).Model!;
        var expected = TestResultVerifier.CollectExpectedTestCases(model).Select(t => t.Id).ToList();
        Assert.Equal(["business/tasks/review/paper-ok", "business/tasks/review/digital-ng"], expected);
        var html = new SingleFileHtmlBuilder().BuildAppMarkup(model, false);
        Assert.Contains("data-route=\"/business/tasks/review/scenarios/paper-ok\"", html);
        Assert.Equal(expected, Regex.Matches(ViewerHtml.PageHtml(html, "/tests"), "<span class=\"tc-id\">([^<]+)</span>").Select(m => m.Groups[1].Value));
        Assert.Equal(expected, TestCaseCsvBuilder.Build(model).Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Skip(1).Select(row => row.Split(',')[0]).Distinct());
        var file = Path.Combine(_dir.FullName, "results." + extension);
        Assert.Equal(0, Run("export-results-template", "-o", file).Exit);
        var results = TestResultVerifier.LoadResultsFile(file);
        Assert.Equal(expected, results.Select(e => e.Id));
        Assert.All(results, r => Assert.Equal(TestExecutionStatus.Skipped, r.Status));
        Assert.Equal(1, Run("verify-tests", "--results", file).Exit);
        var filled = File.ReadAllText(file).Replace("skipped", "passed");
        File.WriteAllText(file, filled);
        Assert.Equal(1, Run("export-results-template", "-o", file).Exit);
        Assert.Equal(filled, File.ReadAllText(file));
        Assert.Equal(0, Run("verify-tests", "--results", file).Exit);
    }

    [Fact]
    public void BusinessAndSystemWithIdenticalLocalIdsRemainDifferentTests()
    {
        var model = new BizSpecModel
        {
            Manifest = new(),
            Actors = [],
            Objects = [],
            Tasks = [new() { Id = "same" }],
            BusinessUseCases = [new() { Id = "same", Scenarios = [new() { Id = "case" }] }],
            Systems = [new() { Id = "business", SystemUseCases = [new() { Id = "same", Kind = "service", Refines = "same", Scenarios = [new() { Id = "case" }] }] }],
        };
        Assert.Equal(["business/same/case", "systems/business/same/case"],
            TestResultVerifier.CollectExpectedTestCases(model).Select(t => t.Id));
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData(" +12")]
    [InlineData("-42")]
    [InlineData("\t@A")]
    [InlineData("＝1+1")]
    public void SpreadsheetFormulaPrefixesInFreeTextAreEscaped(string value)
    {
        WriteManualProcess();
        var model = YamlModelValidator.LoadAndValidate(_dir.FullName).Model!;
        model.Tasks[0].Process!.Scenarios[0].Purpose = value;
        Assert.Contains(",'" + value + ",", TestCaseCsvBuilder.Build(model));
    }
}
