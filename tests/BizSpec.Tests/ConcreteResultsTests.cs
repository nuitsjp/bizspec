using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Cli;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class ConcreteResultsTests : IDisposable
{
    [Fact]
    public void StoredRunIdKeepsTheFullScenarioName()
    {
        const string id = "20260501-000000-ff123456-Z-example";
        Assert.Equal(id, RecordFolder.RunId(RecordFolder.Name(DateTimeOffset.UtcNow, id)));
    }

    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("bizspec-concrete-");
    private readonly string definitions;
    private readonly string results;
    private readonly ConcreteTest test;

    public ConcreteResultsTests()
    {
        Write("bizspec.yaml", "schema_version: \"0.1\"\nname: 判定\n");
        Write("business/actors.yaml", "actors: [{id: staff, name: 担当者}]");
        Write("business/objects.yaml", "objects: []");
        Write("business/tasks/review.yaml", """
            id: review
            name: 審査
            kind: manual
            actor: staff
            outcomes:
              - id: done
                name: 完了
                postconditions: [{id: saved, text: 判定が残る}]
            process:
              nodes:
                - {id: start, kind: start}
                - {id: check, kind: action, name: 審査する, description: 判定を記入する}
                - {id: end, kind: end, outcome: done}
              transitions:
                - {id: begin, from: start, to: check}
                - {id: save, from: check, to: end}
              scenarios:
                - {id: normal, name: 通常審査, outcome: done, path: [begin, save]}
            """);
        string template = Path.Combine(dir.FullName, "template.json");
        Run(0, "export-template", "-o", template);
        var item = Assert.Single(JsonSerializer.Deserialize<TestTemplate[]>(File.ReadAllText(template))!);
        test = new("M-01", item.Id, item.Fingerprint,
            [new("M-01", item.Id, item.Fingerprint, null, [new("given", "前提")],
                [new("審査", "結果を記入する", "判定が残る", [new("判定", "可", ["response/begin/1", "response/save/1", "post/saved"])])],
                [], false, false, false, false, [], "記入済み")]);
        definitions = Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        results = Write("selection.json", """{"records":["record.json"]}""");
        Save(Record(test));
    }

    private string Write(string file, string text)
    {
        var path = Path.Combine(dir.FullName, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static JsonNode Record(ConcreteTest t) => JsonSerializer.SerializeToNode(new
    {
        scenario = t.Id, caseId = t.CaseId, fingerprint = t.Fingerprint, definitionFingerprint = t.Digest(),
        status = "合格", mode = t.Calls[0].Steps[0].Manual ? "guided" : "auto", calls = new[] { new
        {
            scenario = t.Id, caseId = t.CaseId, fingerprint = t.Fingerprint, status = "ok",
            settings = new { initialize = false, account = false, cleanup = false }, setups = Array.Empty<object>(),
            before = new[] { new { kind = "given", title = "前提", enabled = true, status = "ok", observations = new[] { new { name = "受付", expected = "済", actual = "済" } } } },
            after = new[] { new { kind = "then", title = "記入済み", enabled = true, status = "ok", observations = new[] { new { name = "登録", expected = "済", actual = "済" } } } },
            steps = new[] { new { title = "審査", action = "結果を記入する", expected = "判定が残る", status = "ok", observations = new[] { new { name = "判定", expected = "可", actual = "可" } } } }
        } }
    })!;

    private void Save(JsonNode record) => Write("record.json", record.ToJsonString());

    private string Run(int code, string command, params string[] options)
    {
        using var output = new StringWriter();
        var exit = CliApp.Run([command, dir.FullName, .. options], output, output);
        Assert.True(code == exit, output.ToString());
        return output.ToString();
    }

    private string Verify(int code) => Run(code, "verify-tests", "--definitions", definitions, "--results", results);

    [Fact]
    public void ManualScenariosAlsoRequireConcreteChecks()
    {
        Assert.Contains("未作成", Run(0, "validate"));
        Assert.Contains("未作成", Run(1, "validate", "--strict"));
        Assert.Contains("具体化済み=1/1", Run(0, "validate", "--strict", "--definitions", definitions));
        Assert.Contains("合格=1", Verify(0));
        var call = test.Calls.Single();
        call.Steps[0] = call.Steps[0] with { Assertions = [new("判定", "可", ["response/begin/1", "response/save/1"])] };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        Assert.Contains("post/saved", Run(1, "validate", "--strict", "--definitions", definitions));
        Assert.Contains("再確認が必要=1", Verify(1));
        Save(Record(test));
        Assert.Contains("確認漏れ", Verify(1));
    }

    [Theory]
    [InlineData("不合格")]
    [InlineData("エラー")]
    [InlineData("中断")]
    public void PreservesNonPassingStatus(string status)
    {
        var record = Record(test);
        record["status"] = status;
        Save(record);
        Assert.Contains("M-01 " + status, Verify(1));
    }

    [Fact]
    public void RejectsConflictingEvidenceAndDuplicates()
    {
        var record = Record(test);
        record["calls"]![0]!["steps"]![0]!["observations"]![0]!["actual"] = "否";
        Save(record);
        Assert.Contains("実測値", Verify(1));
        Save(Record(test));
        Write("selection.json", """{"records":["record.json","record.json"]}""");
        Assert.Contains("重複", Verify(1));
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("steps")]
    public void AFailedObservationCannotBeOverriddenByAPassingStatus(string part)
    {
        var record = Record(test);
        var observation = record["calls"]![0]![part]![0]!["observations"]![0]!;
        observation["passed"] = false;
        Save(record);
        Verify(1);
        observation["actual"] = "相違";
        observation["passed"] = true;
        Save(record);
        Verify(1);
    }

    [Fact]
    public void EveryConcreteTestMustHaveItsOwnCurrentRecord()
    {
        var other = test with { Id = "M-02", Calls = [test.Calls[0] with { Feature = "M-02" }] };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test, other }));
        Assert.Contains("M-02 未実行", Verify(1));
        Write("second.json", Record(other).ToJsonString());
        Write("selection.json", """{"records":["record.json","second.json"]}""");
        Assert.Contains("合格=1", Verify(0));
    }

    [Theory]
    [InlineData(true, "承認番号 A-17", 0)]
    [InlineData(false, "金額相違", 1)]
    [InlineData(true, " ", 1)]
    [InlineData(null, null, 1)]
    public void ManualStepNeedsAnExplicitJudgmentAndObservation(bool? passed, string? comment, int code)
    {
        var call = test.Calls.Single();
        call.Steps[0] = call.Steps[0] with { ManualChecks = call.Steps[0].Checks.ToArray(), Assertions = [] };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        Assert.Contains("再確認が必要=1", Verify(1));
        var record = Record(test);
        var step = record["calls"]![0]!["steps"]![0]!;
        step["observations"] = new JsonArray();
        if (passed != null) step["judgment"] = JsonSerializer.SerializeToNode(new { passed, comment });
        Save(record);
        Assert.Contains(code == 0 ? "合格=1" : "実測値", Verify(code));
        if (code != 0) return;
        var html = Path.Combine(dir.FullName, "report.html");
        Run(0, "export", "--definitions", definitions, "--results", results, "-o", html);
        Assert.Contains("承認番号 A-17", File.ReadAllText(html));
    }

    private void Store(string finished, string status, string? caseId = null, string runId = "run")
    {
        var record = Record(test);
        record["status"] = status;
        record["finishedAt"] = finished;
        if (caseId != null) record["caseId"] = caseId;
        Write($"store/M-01/{RecordFolder.Name(DateTimeOffset.Parse(finished), runId)}/record.json", record.ToJsonString());
    }

    [Fact]
    public void RunsWithinOneSecondAreOrderedByFinishTimeBeforeRunId()
    {
        Store("2026-12-25T18:00:00.100+09:00", "合格", runId: "z");
        Store("2026-12-25T09:00:00.101Z", "不合格", runId: "a");
        Store("2026-12-25T09:00:00.102Z", "中断", runId: "b");
        Assert.Contains("M-01 不合格", Run(1, "verify-tests", "--definitions", definitions,
            "--results", Path.Combine(dir.FullName, "store")));
    }

    [Fact]
    public void AFolderOfRecordsUsesTheLatestFinishedVerdictOfEachTest()
    {
        var store = Path.Combine(dir.FullName, "store");
        Directory.CreateDirectory(store);
        string Latest(int code) => Run(code, "verify-tests", "--definitions", definitions, "--results", store);
        Assert.Contains("M-01 未実行", Latest(1));
        // 終了は 09:00Z と 09:30Z。現地時刻の順とは逆になる。
        Store("2026-12-25T18:00:00+09:00", "合格");
        Assert.Contains("合格=1", Latest(0));
        Store("2026-12-25T09:30:00+00:00", "不合格");
        Assert.Contains("M-01 不合格", Latest(1));
        Store("2026-12-25T10:00:00+00:00", "合格");
        Store("2026-12-25T11:00:00+00:00", "中断");
        Store("2026-12-25T12:00:00+00:00", "不合格", caseId: "別のシナリオ");
        Write("store/M-01/20261225T130000Z-copying/unfinished.png", "");
        Assert.Contains("合格=1", Latest(0));
        Store("2026-12-25T13:00:00+00:00", "エラー");
        Assert.Contains("M-01 エラー", Latest(1));

        var html = Path.Combine(dir.FullName, "report.html");
        Run(0, "export", "--definitions", definitions, "--results", store, "-o", html);
        Assert.Contains("実行結果　エラー", File.ReadAllText(html));
        Assert.Contains("テスト定義も指定", Run(1, "verify-tests", "--results", store));
    }

    [Fact]
    public async Task LiveReviewDetectsPublicationInAnExistingRunDirectory()
    {
        var store = Path.Combine(dir.FullName, "store") + Path.DirectorySeparatorChar;
        var run = Directory.CreateDirectory(Path.Combine(store, test.Id, "20261225T090000Z-run"));
        var partial = Path.Combine(run.FullName, "record.json.partial");
        File.WriteAllText(partial, Record(test).ToJsonString());
        await using var server = new BizSpecDevServer(dir.FullName, definitions: definitions, results: store);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        await WaitFor(client, "実行結果　未実行");
        File.Move(partial, Path.Combine(run.FullName, "record.json"));
        await WaitFor(client, "実行結果　合格");
    }

    [Fact]
    public async Task LiveReviewShowsARecordAddedToTheFolder()
    {
        var store = Directory.CreateDirectory(Path.Combine(dir.FullName, "store")).FullName;
        await using var server = new BizSpecDevServer(dir.FullName, definitions: definitions, results: store);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        await WaitFor(client, "実行結果　未実行");
        Store("2026-12-25T09:00:00+00:00", "合格");
        await WaitFor(client, "実行結果　合格");
        Store("2026-12-25T10:00:00+00:00", "不合格");
        await WaitFor(client, "実行結果　不合格");
    }

    [Fact]
    public async Task SuppliedDefinitionsFollowTheModelAndNeverHideTheSpecification()
    {
        string? supplied = definitions;
        string? failure = null;
        List<string> requests = [];
        await using var server = new BizSpecDevServer(dir.FullName, results: results, describe: template =>
        {
            requests.Add(System.Text.Encoding.UTF8.GetString(template));
            return failure == null ? supplied : throw new InvalidDataException(failure);
        });
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        await WaitFor(client, "実行結果　合格");
        Assert.Equal(test.Fingerprint, JsonSerializer.Deserialize<TestTemplate[]>(requests[0])!.Single().Fingerprint);

        failure = "テストを起動できませんでした。";
        server.ReloadAndNotify();
        var snapshot = JsonNode.Parse(await client.GetStringAsync("/api/snapshot"))!;
        Assert.True(snapshot["ok"]!.GetValue<bool>());
        Assert.Contains(failure, snapshot["warnings"]!.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.DoesNotContain("実行結果　合格", snapshot["appHtml"]!.GetValue<string>());

        failure = null;
        supplied = null;
        server.ReloadAndNotify();
        Assert.True(JsonNode.Parse(await client.GetStringAsync("/api/snapshot"))!["ok"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("record.json")]
    [InlineData("other.json")]
    [InlineData("before.png")]
    [InlineData("setup.png")]
    [InlineData("capture.png")]
    [InlineData("capture.webm")]
    public void ExportProtectsAllReferencedFiles(string target)
    {
        Write("selection.json", """{"records":["sub/record.json"],"files":["sub/other.json"]}""");
        var record = Record(test);
        record["calls"]![0]!["steps"]![0]!["before"] = "before.png";
        record["calls"]![0]!["before"]![0]!["after"] = "setup.png";
        record["calls"]![0]!["steps"]![0]!["after"] = "capture.png";
        record["calls"]![0]!["movie"] = "capture.webm";
        Write("sub/capture.webm", "video");
        Write("sub/before.png", "before");
        Write("sub/setup.png", "setup");
        Write("sub/capture.png", "image");
        Write("sub/record.json", record.ToJsonString());
        Write("sub/other.json", """{"results":[]}""");
        var path = Path.Combine(dir.FullName, "sub", target);
        var before = File.ReadAllBytes(path);
        Verify(0);
        Run(1, "export", "--definitions", definitions, "--results", results, "-o", path);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void SiteKeepsMediaInSeparateFilesAndLeavesOutWhoRanTheTest()
    {
        var record = Record(test);
        record["environment"] = new JsonObject { ["user"] = "tester-7", ["machine"] = "PC-7" };
        var step = record["calls"]![0]!["steps"]![0]!;
        step["after"] = "capture.png";
        record["calls"]![0]!["movie"] = "capture.webm";
        Write("capture.png", "image");
        Write("capture.webm", "video");
        Save(record);
        var site = Path.Combine(dir.FullName, "site");
        string[] Export()
        {
            Run(0, "export", "--site", "--definitions", definitions, "--results", results, "-o", site);
            return [.. Directory.EnumerateFiles(Path.Combine(site, "media")).Select(f => Path.GetFileName(f)!).Order()];
        }
        var media = Export();
        var html = File.ReadAllText(Path.Combine(site, "index.html"));
        Assert.Equal([".png", ".webm"], media.Select(Path.GetExtension).Order());
        Assert.All(media, name => Assert.Contains($"src=\"media/{name}\"", html));
        Assert.DoesNotContain("base64,", html);
        Assert.DoesNotContain("tester-7", html);
        Assert.DoesNotContain("PC-7", html);
        Assert.DoesNotContain("capture.png", html);

        Write("site/media/notes.txt", "利用者のファイル");
        Write("capture.png", "another image");
        var updated = Export();
        Assert.Equal(3, updated.Length);
        Assert.Contains("notes.txt", updated);
        Assert.DoesNotContain(media.Single(f => f.EndsWith(".png", StringComparison.Ordinal)), updated);
    }

    [Fact]
    public void ValidateSeparatesDefinitionErrorsFromModelDiagnostics()
    {
        Write("definitions.json", "[null]");
        var json = JsonNode.Parse(Run(1, "validate", "--definitions", definitions, "--json"))!;
        Assert.True(json["valid"]!.GetValue<bool>());
        Assert.False(json["success"]!.GetValue<bool>());
        Assert.NotNull(json["diagnostics"]);
        Assert.Contains("ID", json["error"]!.GetValue<string>());
    }

    [Fact]
    public void RejectsDuplicateOptionsAndShowsEmptySelectionAsUnexecuted()
    {
        var html = Path.Combine(dir.FullName, "report.html");
        Run(2, "export", "--definitions", definitions, "--definitions=" + definitions, "-o", html);
        Run(2, "verify-tests", "--definitions", definitions, "--results", results, "--results=" + results);
        Write("selection.json", """{"records":[]}""");
        Assert.Contains("未実行", Verify(1));
        Run(0, "export", "--definitions", definitions, "--results", results, "-o", html);
        Assert.Contains("未実行", File.ReadAllText(html));
    }

    [Theory]
    [InlineData("""{"records":[]}""")]
    [InlineData("""{"records":[],"files":["other.json"]}""")]
    [InlineData("""{"records":[],"results":[]}""")]
    public async Task AllCommandsRequireDefinitionsForRecordSelections(string selection)
    {
        var legacy = Write("other.json", """{"results":[]}""");
        var html = Path.Combine(dir.FullName, "report.html");
        Write("selection.json", selection);
        Assert.Contains("records", Run(1, "verify-tests", "--results", results));
        Assert.Contains("records", Run(1, "export", "--results", results, "-o", html));
        Assert.False(File.Exists(html));
        await using var server = new BizSpecDevServer(dir.FullName, results: results);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        await WaitFor(client, "records");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.GetAsync("/api/export")).StatusCode);
        Run(0, "export", "--results", legacy, "-o", html);
    }

    [Theory]
    [InlineData("begin", "save", "begin", 1)]
    [InlineData("begin", "begin", "save", 0)]
    [InlineData("begin", "save", "save", 0)]
    public void OnlyConsecutiveChecksOfTheSameTransitionAreAllowed(string first, string second, string third, int code)
    {
        ConcreteStep Step(string transition) => new("審査", "結果を記入する", "判定が残る",
            [new("記録", "済", [$"response/{transition}/1", "post/saved"])]);
        test.Calls[0] = test.Calls[0] with { Steps = [Step(first), Step(second), Step(third)] };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        var output = Run(code, "validate", "--strict", "--definitions", definitions);
        if (code == 1) Assert.Contains("遷移順", output);
    }

    [Fact]
    public void RequiresChecksInPathOrder()
    {
        var call = test.Calls[0];
        call.Steps[0] = call.Steps[0] with
        {
            Assertions = [new("判定", "可", ["response/save/1", "response/begin/1", "post/saved"])]
        };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        Assert.Contains("遷移順", Run(1, "validate", "--strict", "--definitions", definitions));
    }

    [Fact]
    public void MovingACheckBetweenAssertionsRequiresANewRun()
    {
        var assertions = new ConcreteAssertion[]
        {
            new("判定", "可", ["response/begin/1", "response/save/1", "post/saved"]),
            new("金額", "100", [])
        };
        var call = test.Calls[0];
        call.Steps[0] = call.Steps[0] with { Assertions = assertions };
        var record = Record(test);
        record["calls"]![0]!["steps"]![0]!["observations"]!.AsArray()
            .Add(JsonSerializer.SerializeToNode(new { name = "金額", expected = "100", actual = "100" }));
        Save(record);
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        Verify(0);
        assertions[0] = assertions[0] with { Checks = ["response/begin/1", "response/save/1"] };
        assertions[1] = assertions[1] with { Checks = ["post/saved"] };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        Run(0, "validate", "--strict", "--definitions", definitions);
        Assert.Contains("再確認が必要=1", Verify(1));
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("settings")]
    [InlineData("procedure")]
    [InlineData("observation")]
    [InlineData("expected")]
    [InlineData("action")]
    [InlineData("input")]
    [InlineData("judgment")]
    public void RejectsInconsistentPassingRecords(string field)
    {
        var record = Record(test);
        var call = record["calls"]![0]!;
        var step = call["steps"]![0]!;
        var observation = step["observations"]![0]!;
        switch (field)
        {
            case "failure": record["failure"] = "エラー"; break;
            case "settings": call["settings"]!["initialize"] = true; break;
            case "procedure": call["before"]![0]!["kind"] = "account"; break;
            case "observation": observation["name"] = "別の確認"; break;
            case "expected": observation["actual"] = "否"; observation["expected"] = "否"; break;
            case "action": step["action"] = "別の操作"; break;
            case "input": call["input"] = "別の入力"; break;
            case "judgment": record["mode"] = "guided"; break;
        }
        Save(record);
        Verify(1);
    }

    private static JsonElement Comparison(string[] changed, string actual) => JsonSerializer.SerializeToElement(new
    {
        differences = changed.Length,
        tables = new[] { new
        {
            id = "reviews", name = "審査履歴", keyName = "番号", columns = new { result = "判定", note = "備考" }, differences = changed.Length,
            rows = new[] { new { key = "1", kind = "matched", changed, expected = new { result = "可", note = (string?)null }, actual = new { result = actual, note = (string?)null } } }
        } }
    });

    private string Report()
    {
        var html = Path.Combine(dir.FullName, "report.html");
        Run(0, "export", "--definitions", definitions, "--results", results, "-o", html);
        return File.ReadAllText(html);
    }

    [Fact]
    public void ScenarioPageShowsTheConcreteTestAndListsShowItsStatusOnce()
    {
        const string route = "/business/tasks/review/scenarios/normal";
        const string section = "<section class=\"concrete-test\" data-case=\"normal\">";
        var html = Report();

        var scenario = ViewerHtml.PageHtml(html, route);
        Assert.Contains("合格", scenario[..scenario.IndexOf("<dl", StringComparison.Ordinal)]);
        var concrete = scenario[scenario.IndexOf(section, StringComparison.Ordinal)..];
        Assert.Contains("具体的なテスト仕様 · 具体化済み", concrete);
        Assert.Contains("結果を記入する", concrete);
        Assert.DoesNotContain("<div class=\"tbl\">", concrete);
        Assert.Contains("<div class=\"tbl step-table\">", concrete);
        foreach (var label in new[] { "手順", "確認先・業務の事後条件", "実測・証跡", "区分", "実測値" })
            Assert.Contains($"<td data-label=\"{label}\">", concrete);

        foreach (var list in new[] { ViewerHtml.PageHtml(html, "/business/tasks/review"), ViewerHtml.PageHtml(html, "/tests") })
        {
            Assert.Contains("<th>具体化</th><th>実テスト</th>", list);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(list, $"<td[^>]*><a[^>]*href=\"#{route}\""));
            Assert.DoesNotContain("結果を記入する", list);
        }
        Assert.Contains("data-anchor=\"executions\">テストケース一覧", ViewerHtml.PageHtml(html, "/tests"));
        Assert.DoesNotContain("data-route=\"/tests/", html);

        // テスト定義を渡さない仕様書では、未作成の欄や空の列を見せない。
        var plain = Path.Combine(dir.FullName, "plain.html");
        Run(0, "export", "-o", plain);
        html = File.ReadAllText(plain);
        Assert.DoesNotContain("concrete-test\"", ViewerHtml.PageHtml(html, route));
        Assert.DoesNotContain("<th>具体化</th>", ViewerHtml.PageHtml(html, "/tests"));
        Assert.DoesNotContain("<th>実テスト</th>", ViewerHtml.PageHtml(html, "/tests"));
    }

    [Fact]
    public void ReportExplainsWhereAndWhyTheRunStopped()
    {
        test.Calls[0] = test.Calls[0] with { VerifyDatabase = true, DatabaseExpectation = new("審査後の照合", 1, Comparison([], "可")) };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        var record = Record(test);
        record["status"] = "不合格";
        record["mode"] = "guided";
        record["failure"] = "DB 照合で差分が 1 件ありました。";
        record["startedAt"] = "2026-12-25T15:11:06+09:00";
        record["finishedAt"] = "2026-12-25T06:12:09+00:00";
        record["environment"] = JsonSerializer.SerializeToNode(new { user = "jikkousha", machine = "TESTPC" });
        var call = record["calls"]![0]!;
        call["steps"]![0]!["judgment"] = JsonSerializer.SerializeToNode(new { passed = true, comment = "確認済み", time = "2026-12-25T15:11:20+09:00" });
        call["database"] = JsonSerializer.SerializeToNode(new { status = "ng", comparison = Comparison(["result"], "否"), title = "審査後の照合", afterStep = 1 });
        call["after"]![0]!["status"] = null;
        call["after"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { kind = "cleanup", title = "申請を削除する", enabled = true, status = "ng", error = "削除できません" }));
        call["after"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { kind = "cleanup", title = "省略した処理", enabled = false }));
        Save(record);

        var html = Report();
        Assert.Contains("実行結果　不合格　2026-12-25 15:11:06～15:12:09（UTC+09:00）　伴走モード", html);
        Assert.Contains("DB 照合で差分が 1 件ありました。", html);
        Assert.Contains("受付　期待 済 ／ 実測 済", html);
        Assert.Contains("目視で合格　確認済み（2026-12-25 15:11:20）", html);
        Assert.Contains("期待 可<br><strong class=\"ng\">実際 否</strong>", html);
        Assert.Contains("<td data-label=\"照合\"><strong class=\"ng\">不一致</strong></td>", html);
        Assert.Contains("削除できません", html);
        Assert.DoesNotContain("省略した処理", html);
        Assert.DoesNotContain("jikkousha", html);
        Assert.DoesNotContain("TESTPC", html);

        record["definitionFingerprint"] = "changed";
        Save(record);
        html = Report();
        Assert.Contains("実行結果　再確認　2026-12-25 15:11:06", html);
        Assert.DoesNotContain("DB 照合で差分が 1 件ありました。", html);
        Assert.DoesNotContain("削除できません", html);
    }

    [Fact]
    public void RejectsAnIncompleteDatabaseComparison()
    {
        var record = Record(test);
        record["status"] = "不合格";
        record["calls"]![0]!["database"] = JsonSerializer.SerializeToNode(
            new { status = "ng", title = "審査後の照合", afterStep = 1, comparison = new { tables = new[] { new { name = "審査履歴" } } } });
        Save(record);
        Verify(1);
    }

    [Theory]
    [InlineData("differences")]
    [InlineData("rejected")]
    [InlineData("missing")]
    [InlineData("row")]
    [InlineData("table")]
    [InlineData("step")]
    public void DatabaseComparisonMustMatchTheDefinedRowsAndJudgment(string change)
    {
        var comparison = Comparison([], "可");
        test.Calls[0] = test.Calls[0] with { VerifyDatabase = true, DatabaseExpectation = new("審査履歴", 1, comparison) };
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        var record = Record(test);
        var database = JsonSerializer.SerializeToNode(new { status = "ok", comparison, title = "審査履歴", afterStep = 1 })!;
        record["calls"]![0]!["database"] = database;
        Save(record);
        Verify(0);
        switch (change)
        {
            case "differences": database["comparison"]!["differences"] = 1; break;
            case "rejected": database["judgment"] = JsonSerializer.SerializeToNode(new { passed = false }); break;
            case "missing": database["comparison"] = null; break;
            case "row": database["comparison"]!["tables"]![0]!["rows"]![0]!["actual"]!["result"] = "否"; break;
            case "table": database["comparison"]!["tables"] = new JsonArray(); break;
            case "step": database["afterStep"] = 2; break;
        }
        Save(record);
        Assert.Contains("DB 照合結果", Verify(1));
    }

    [Theory]
    [InlineData(true, 8.5, "8.5")]
    [InlineData(false, 8.5, "2.5")]
    [InlineData(false, null, null)]
    public void EmbedsEvidenceWithTheCorrectVideoOffset(bool full, double? start, string? offset)
    {
        Write("画面.png", "picture");
        Write("clip.webm", "clip");
        Write("full.webm", "full");
        var record = Record(test);
        if (full) record["movie"] = "full.webm";
        record["status"] = "不合格";
        var call = record["calls"]![0]!;
        call["movie"] = "clip.webm";
        call["start"] = 6;
        call["steps"]![0]!["start"] = start;
        call["steps"]![0]!["after"] = "画面.png";
        Save(record);
        var html = Path.Combine(dir.FullName, "report.html");
        Run(0, "export", "--definitions", definitions, "--results", results, "-o", html);
        var content = File.ReadAllText(html);
        Assert.DoesNotContain("file:///", content);
        Assert.DoesNotContain(dir.Name, content);
        Assert.Contains("data:image/png;base64,cGljdHVyZQ==", content);
        Assert.Contains("data:video/webm;base64," + (full ? "ZnVsbA==" : "Y2xpcA=="), content);
        if (offset == null) Assert.DoesNotContain(" data-start=", content);
        else Assert.Contains($" data-start=\"{offset}\"", content);
    }

    [Fact]
    public void FailedOperationShowsItsErrorAndBeforeImage()
    {
        Write("01-before.png", "before");
        var record = Record(test);
        record["status"] = "エラー";
        var step = record["calls"]![0]!["steps"]![0]!;
        step["status"] = "ng";
        step["before"] = "01-before.png";
        step["after"] = null;
        step["error"] = "要素 <申請> が見つかりません";
        Save(record);
        var html = Path.Combine(dir.FullName, "report.html");
        Run(0, "export", "--definitions", definitions, "--results", results, "-o", html);
        var content = File.ReadAllText(html);
        Assert.Contains("要素 &lt;申請&gt; が見つかりません", content);
        Assert.Contains("操作前の画面", content);
        Assert.Contains("data:image/png;base64,YmVmb3Jl", content);
    }

    private static async Task WaitFor(HttpClient client, string value)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var snapshot = JsonNode.Parse(await client.GetStringAsync("/api/snapshot", timeout.Token))!;
            if (snapshot["appHtml"]?.GetValue<string>().Contains(value) == true ||
                snapshot["errors"]!.AsArray().Any(e => e!["message"]!.GetValue<string>().Contains(value))) return;
            await Task.Delay(40, timeout.Token);
        }
    }

    [Fact]
    public async Task FullSnapshotClearsEvidenceEvenWhenTheClientMissedChanges()
    {
        await using var server = new BizSpecDevServer(dir.FullName, definitions: definitions, results: results);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        var snapshot = JsonNode.Parse(await client.GetStringAsync("/api/snapshot?since=expired"))!;
        Assert.Contains("""<div hidden data-evidence-library></div>""", snapshot["appHtml"]!.GetValue<string>());
        Assert.DoesNotContain("<div hidden data-evidence-library>", await client.GetStringAsync("/api/export"));
    }

    [Fact]
    public async Task LiveReviewFindsTestDirectoriesCreatedAfterStartup()
    {
        var external = Directory.CreateTempSubdirectory("bizspec-result-");
        try
        {
            var folder = Path.Combine(external.FullName, "new", "generated");
            var defs = Path.Combine(folder, "definitions.json");
            var selection = Path.Combine(folder, "selection.json");
            await using var server = new BizSpecDevServer(dir.FullName, definitions: defs, results: selection);
            await server.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
            await WaitFor(client, "テストの読み込みに失敗");
            Directory.CreateDirectory(folder);
            File.Copy(definitions, defs);
            File.Copy(results, selection);
            var file = Path.Combine(folder, "record.json");
            File.Copy(Path.Combine(dir.FullName, "record.json"), file);
            await WaitFor(client, "実行結果　合格");
            var record = Record(test);
            record["status"] = "中断";
            File.WriteAllText(file, record.ToJsonString());
            await WaitFor(client, "実行結果　中断");
            File.WriteAllText(selection, """{"records":[]}""");
            await WaitFor(client, "実行結果　未実行");
        }
        finally { TemporaryFolder.Delete(external.FullName); }
    }

    [Fact]
    public async Task LiveReviewRetriesReadingAnExclusivelyLockedSelection()
    {
        await using var server = new BizSpecDevServer(dir.FullName, definitions: definitions, results: results);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        await WaitFor(client, "実行結果　合格");
        using (var writer = new FileStream(results, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            writer.Write("""{"records":[]}"""u8);
            writer.Flush();
            server.ReloadAndNotify();
            var snapshot = JsonNode.Parse(await client.GetStringAsync("/api/snapshot"))!;
            Assert.True(snapshot["ok"]!.GetValue<bool>(), snapshot["errors"]!.ToString());
        }
        await WaitFor(client, "実行結果　未実行");
    }

    [Fact]
    public async Task LiveReviewTracksChangedRecordsAndBlocksExportOfInvalidDefinitions()
    {
        await using var server = new BizSpecDevServer(dir.FullName, definitions: definitions, results: results);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        await WaitFor(client, "実行結果　合格");
        var html = Path.Combine(dir.FullName, "report.html");
        Run(0, "export", "--definitions", definitions, "--results", results, "-o", html);
        Assert.Equal(File.ReadAllText(html), await client.GetStringAsync("/api/export"));

        var record = Record(test);
        record["status"] = "中断";
        Save(record);
        await WaitFor(client, "実行結果　中断");
        Assert.Contains("実行結果　中断", await client.GetStringAsync("/api/export"));
        Write("definitions.json", "[null]");
        await WaitFor(client, "テストの読み込みに失敗");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.GetAsync("/api/export")).StatusCode);
        Write("definitions.json", JsonSerializer.Serialize(new[] { test }));
        await WaitFor(client, "実行結果　中断");
        Write("selection.json", """{"records":[]}""");
        await WaitFor(client, "実行結果　未実行");
    }

    [Fact]
    public void EndEvidenceMustComeFromABranchThatReachesThatEnd()
    {
        Write("business/tasks/confirm.yaml", File.ReadAllText(Path.Combine(dir.FullName, "business/tasks/review.yaml"))
            .Replace("id: review", "id: confirm").Replace("審査", "確認"));
        const string flow = """
            id: parallel
            name: 並行審査
            trigger: 申請を受け付ける。
            nodes:
              - {id: start, kind: start}
              - {id: split, kind: fork}
              - {id: a, kind: task, task: review}
              - {id: b, kind: task, task: confirm}
              - {id: left, kind: end, name: 左, postconditions: [{id: done, text: 左が完了する}]}
              - {id: right, kind: end, name: 右, postconditions: [{id: done, text: 右が完了する}]}
            transitions:
              - {id: start-split, from: start, to: split}
              - {id: split-a, from: split, to: a}
              - {id: split-b, from: split, to: b}
              - {id: save-a, from: a, to: left, outcome: done}
              - {id: save-b, from: b, to: right, outcome: done}
            scenarios:
              - id: complete
                name: 完了
                path: [start-split, split-a, split-b, save-a, save-b]
                evidence:
                  - {end: left, condition: done, transition: save-a, occurrence: 1, check: saved}
                  - {end: right, condition: done, transition: save-b, occurrence: 1, check: saved}
            """;
        const string path = "business/use-cases/parallel.yaml";
        Write(path, flow);
        Run(0, "validate");
        Write(path, flow.Replace("transition: save-b", "transition: save-a"));
        Assert.Contains("事後条件 right/done", Run(1, "validate"));
    }

    [Fact]
    public async Task RepeatedManualWorkIsCheckedPerCallAndShowsHandedOverValues()
    {
        Write("business/tasks/review.yaml", """
            id: review
            name: 審査
            kind: manual
            actor: staff
            decision_table:
              conditions: [記載漏れ]
              rules:
                - {id: r1, when: [あり], outcome: retry}
                - {id: r2, when: [なし], outcome: pass}
            outcomes:
              - {id: retry, name: 再審査, postconditions: [{id: returned, text: 差し戻した}]}
              - {id: pass, name: 完了, postconditions: [{id: saved, text: 判定が残る}]}
            """);
        Write("business/use-cases/approval.yaml", """
            id: approval
            name: 申請を審査する
            trigger: 申請を受け付ける。
            nodes:
              - {id: start, kind: start}
              - {id: reviewing, kind: task, task: review}
              - {id: end, kind: end, name: 完了, postconditions: [{id: done, text: 申請を承認した}]}
            transitions:
              - {id: begin, from: start, to: reviewing}
              - {id: back, from: reviewing, outcome: retry, to: reviewing}
              - {id: save, from: reviewing, outcome: pass, to: end}
            scenarios:
              - id: repeat
                name: 再審査
                path: [begin, back, save]
                rules: [{task: review, rule: r1}, {task: review, rule: r2}]
                evidence:
                  - {end: end, condition: done, transition: save, occurrence: 1, check: saved}
            """);
        var template = Path.Combine(dir.FullName, "business.json");
        Run(0, "export-template", "-o", template);
        var item = Assert.Single(JsonSerializer.Deserialize<TestTemplate[]>(File.ReadAllText(template))!);

        ConcreteCall Review(int i, params string[] rules) => new(item.Calls[i].ManualFeature!, item.Id, item.Fingerprint,
            i == 0 ? null : "差し戻した申請", [new("given", "申請を受け取る")],
            [new("審査", "記載漏れを確認する", item.Calls[i].Outcome, [],
                ["post/" + item.Calls[i].ManualConditions![0].Id, .. rules.Select(r => "rule/review/" + r)])],
            [], false, false, false, false, i == 0 ? [] : [new(1, item.Calls[0].ManualFeature!)], "確認済み");

        string Validate(int code, ConcreteCall first, ConcreteCall second)
        {
            var business = new ConcreteTest("B-repeat", item.Id, item.Fingerprint, [first, second]);
            Write("definitions.json", JsonSerializer.Serialize(new[] { business }));
            return Run(code, "validate", "--definitions", definitions);
        }

        Assert.Contains("具体化済み=1/1", Validate(0, Review(0, "r1"), Review(1, "r2")));
        Assert.Contains("不明な確認先", Validate(1, Review(0, "r2"), Review(1, "r1")));
        Assert.Contains("不明な確認先", Validate(1, Review(0, "r1", "r2"), Review(1, "r1", "r2")));

        // 引き継いだ項目だけを示し、テスト仕様で指定した金額は含めない。
        var next = Review(1, "r2") with { Sources = [new(1, item.Calls[0].ManualFeature!, "number")] };
        Validate(0, Review(0, "r1"), next);
        var test = JsonSerializer.Deserialize<ConcreteTest[]>(File.ReadAllText(definitions))!.Single();
        Save(JsonSerializer.SerializeToNode(new
        {
            scenario = test.Id, caseId = test.CaseId, fingerprint = test.Fingerprint, definitionFingerprint = test.Digest(), status = "中断",
            calls = test.Calls.Select(c => new
            {
                scenario = c.Feature, caseId = c.CaseId, fingerprint = c.Fingerprint, steps = new[] { new { status = "ok" } },
                input = c.Sources.Length == 0 ? null : new { number = "REQ-917", amount = 38517 }
            })
        })!);
        var html = Report();
        Assert.Contains("引き継いだ値　REQ-917", html);
        Assert.DoesNotContain("38517", html);

        // 2業務以上でも、定義を取得できなくなったら前回の具体テストと証跡を残さない。
        Write("business/use-cases/other.yaml", File.ReadAllText(Path.Combine(dir.FullName, "business/use-cases/approval.yaml"))
            .Replace("id: approval", "id: other").Replace("申請を審査する", "別の申請を審査する"));
        string? supplied = definitions;
        await using var server = new BizSpecDevServer(dir.FullName, results: results, describe: _ => supplied);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
        Assert.Contains("REQ-917", await client.GetStringAsync("/"));
        supplied = null;
        server.ReloadAndNotify();
        Assert.DoesNotContain("REQ-917", await client.GetStringAsync("/"));
    }

    public void Dispose() => TemporaryFolder.Delete(dir.FullName);
}
