using System.Net.Http.Json;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Yaml.Editing;

namespace BizSpec.Tests;

public sealed class DevServerTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempModelCopy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bizspec-dev-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);

        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoSpec = null;
        while (cur is not null)
        {
            if (File.Exists(Path.Combine(cur.FullName, "spec", "bizspec.yaml")))
            {
                repoSpec = Path.Combine(cur.FullName, "spec");
                break;
            }
            cur = cur.Parent;
        }
        Assert.NotNull(repoSpec);

        foreach (var file in Directory.GetFiles(repoSpec!, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(repoSpec!, file);
            var dest = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
        return dir;
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            TemporaryFolder.Delete(dir);
        }
    }

    [Fact]
    public async Task Snapshot_RenamingABusinessUpdatesTheTestListWithoutResendingOtherBusinesses()
    {
        const string file = "business/use-cases/specification-agreement.yaml";
        const string route = "/business/use-cases/specification-agreement";
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        var initial = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        var revision = initial.GetProperty("revision").GetString();

        using var edit = await http.PostAsJsonAsync("/api/edit", new
        {
            file,
            expectedVersion = FileRevision.Read(Path.Combine(modelDir, file)),
            path = new[] { "name" },
            value = "変更後の業務名",
        });
        edit.EnsureSuccessStatusCode();

        var patch = await http.GetFromJsonAsync<JsonElement>($"/api/snapshot?since={revision}");
        Assert.Equal(JsonValueKind.Null, patch.GetProperty("routes").ValueKind);
        var markup = patch.GetProperty("appHtml").GetString()!;
        Assert.Contains("変更後の業務名", ViewerHtml.PageHtml(markup, route));
        Assert.Contains("変更後の業務名", ViewerHtml.PageHtml(markup, "/tests"));
        Assert.DoesNotContain("data-route=\"/business/use-cases/project-bootstrap/scenarios/", markup);

        // ファイル監視の通知が届いた後も、自分の保存で版がもう一度進まない。
        await Task.Delay(500);
        var full = await http.GetFromJsonAsync<JsonElement>("/api/snapshot?since=unknown");
        Assert.Equal(patch.GetProperty("revision").GetString(), full.GetProperty("revision").GetString());
        Assert.Contains($"data-route=\"{route}/scenarios/happy-path\"", full.GetProperty("appHtml").GetString()!);
    }

    [Fact]
    public async Task DevServer_CompressedHtmlAndSnapshotPreserveContentAndExportMatchesFile()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        foreach (var path in new[] { "/", "/api/snapshot", "/api/export" })
        {
            var expected = await http.GetByteArrayAsync(path);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.AcceptEncoding.ParseAdd("gzip");
            using var response = await http.SendAsync(request);
            Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
            await using var compressed = new System.IO.Compression.GZipStream(
                await response.Content.ReadAsStreamAsync(), System.IO.Compression.CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            await compressed.CopyToAsync(decoded);
            Assert.Equal(expected, decoded.ToArray());

            if (path != "/api/export") continue;
            var output = Path.Combine(modelDir, "spec.html");
            var model = BizSpec.Yaml.Loading.YamlModelValidator.LoadAndValidate(modelDir).Model!;
            new BizSpec.Document.SingleFileHtmlBuilder().ExportToFile(model, output);
            Assert.Equal(File.ReadAllBytes(output), expected);
        }
    }

    [Fact]
    public async Task DevServer_LiveReload_InlineEditWriteBack_AndSingleFileExport()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);

        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        // 1. Initial dev HTML contains inline editing hooks
        var initialHtml = await http.GetStringAsync("/");
        Assert.Contains("data-edit-file=", initialHtml);
        Assert.Contains("data-resume", initialHtml);
        Assert.Contains("data-retry", initialHtml);
        Assert.Contains("conflict-note", initialHtml);
        Assert.Contains("aria-busy", initialHtml);
        Assert.Contains("role=\"status\"", initialHtml);
        Assert.Contains("aria-live=\"polite\"", initialHtml);
        Assert.Contains("ライブ反映中", initialHtml);

        // 2. Inline edit writes back directly to YAML & updates snapshot immediately
        var editResp = await http.PostAsJsonAsync("/api/edit", new
        {
            file = "bizspec.yaml",
            expectedVersion = FileRevision.Read(Path.Combine(modelDir, "bizspec.yaml")),
            path = new[] { "summary" },
            value = "UIから直接更新された概要文です。",
        });
        editResp.EnsureSuccessStatusCode();

        var yamlAfter = await File.ReadAllTextAsync(Path.Combine(modelDir, "bizspec.yaml"));
        Assert.Contains("summary: UIから直接更新された概要文です。", yamlAfter);

        var snap = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        Assert.True(snap.GetProperty("ok").GetBoolean());
        Assert.Contains("UIから直接更新された概要文です。", snap.GetProperty("appHtml").GetString());

        // 3. Introducing a syntax error in YAML is surfaced via snapshot without crashing server
        var brokenPath = Path.Combine(modelDir, "business", "actors.yaml");
        var originalActors = await File.ReadAllTextAsync(brokenPath);
        await File.WriteAllTextAsync(brokenPath, "actors: [unclosed\n");
        server.ReloadAndNotify();

        var errSnap = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        Assert.False(errSnap.GetProperty("ok").GetBoolean());
        Assert.True(errSnap.GetProperty("errors").GetArrayLength() > 0);

        // 4. Fixing the YAML recovers cleanly
        await File.WriteAllTextAsync(brokenPath, originalActors);
        server.ReloadAndNotify();
        var recoveredSnap = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        Assert.True(recoveredSnap.GetProperty("ok").GetBoolean());

        // 5. /api/export returns clean single-file HTML without dev edit attributes
        var exportedHtml = await http.GetStringAsync("/api/export");
        Assert.Contains("UIから直接更新された概要文です。", exportedHtml);
        Assert.DoesNotContain("data-edit-file=", exportedHtml);
        Assert.DoesNotContain("data-layout-toggle", exportedHtml);
        Assert.DoesNotContain("data-node-id=", exportedHtml);

        // 5b. /api/export-tests returns UTF-8 CSV containing both business and system test cases
        var testsCsvResp = await http.GetAsync("/api/export-tests");
        testsCsvResp.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", testsCsvResp.Content.Headers.ContentType?.MediaType);
        var testsCsv = await testsCsvResp.Content.ReadAsStringAsync();
        Assert.Contains("business/specification-agreement/happy-path", testsCsv);
        Assert.Contains("bizspec-tool/share-docs/share-docs-happy", testsCsv);

        // 6. /api/layout/class-diagram saves node coordinates while preserving existing edges, and supports reset
        var layoutResp = await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "group:モデル全体・成果物",
            expectedVersion = FileRevision.Read(Path.Combine(modelDir, "layouts/class-diagram.yaml")),
            nodes = new Dictionary<string, object>
            {
                ["logical-model"] = new { x = 120, y = 140 },
            },
            reset = false,
        });
        layoutResp.EnsureSuccessStatusCode();

        var layoutYaml = await File.ReadAllTextAsync(Path.Combine(modelDir, "layouts", "class-diagram.yaml"));
        Assert.Contains("logical-model: { x: 120, y: 140", layoutYaml);
        Assert.Contains("edges:", layoutYaml);

        var resetResp = await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "group:モデル全体・成果物",
            expectedVersion = FileRevision.Read(Path.Combine(modelDir, "layouts/class-diagram.yaml")),
            nodes = new Dictionary<string, object>(),
            reset = true,
        });
        resetResp.EnsureSuccessStatusCode();
        var layoutAfterReset = await File.ReadAllTextAsync(Path.Combine(modelDir, "layouts", "class-diagram.yaml"));
        var parsedAfterReset = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
            .Build().Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(layoutAfterReset);
        Assert.False(parsedAfterReset.Views.ContainsKey("group:モデル全体・成果物"));
    }

    [Fact]
    public async Task DevServer_EditsOmittedOptionalFieldsAndKeepsGroupAllSeparateFromOverview()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bizspec-dev-extra-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "business"));
        _tempDirs.Add(dir);

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: extra\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
            objects:
              - { id: o1, name: Obj1, group: all }
              - { id: o2, name: Obj2, group: other }
            """);

        await using var server = new BizSpecDevServer(dir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        // 省略された description をインライン編集で追記保存できること
        var editResp = await http.PostAsJsonAsync("/api/edit", new
        {
            file = "business/objects.yaml",
            expectedVersion = FileRevision.Read(Path.Combine(dir, "business/objects.yaml")),
            path = new[] { "objects", "id=o1", "description" },
            value = "追記した説明",
        });
        editResp.EnsureSuccessStatusCode();
        var objectsYaml = await File.ReadAllTextAsync(Path.Combine(dir, "business", "objects.yaml"));
        Assert.Contains("description: 追記した説明", objectsYaml);

        // 全体図 ("all") とグループ名 all ("group:all") の配置保存・リセットが衝突しないこと
        (await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "all",
            expectedVersion = FileRevision.Read(Path.Combine(dir, "layouts/class-diagram.yaml")),
            nodes = new Dictionary<string, object> { ["o1"] = new { x = 100, y = 100 } },
            reset = false,
        })).EnsureSuccessStatusCode();

        (await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "group:all",
            expectedVersion = FileRevision.Read(Path.Combine(dir, "layouts/class-diagram.yaml")),
            nodes = new Dictionary<string, object> { ["o1"] = new { x = 320, y = 240 } },
            reset = false,
        })).EnsureSuccessStatusCode();

        (await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "group:all",
            expectedVersion = FileRevision.Read(Path.Combine(dir, "layouts/class-diagram.yaml")),
            nodes = new Dictionary<string, object>(),
            reset = true,
        })).EnsureSuccessStatusCode();

        var layoutYaml = await File.ReadAllTextAsync(Path.Combine(dir, "layouts", "class-diagram.yaml"));
        var parsedLayout = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
            .Build().Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(layoutYaml);
        Assert.True(parsedLayout.Views.ContainsKey("all"));
        Assert.Equal(100, parsedLayout.Views["all"].Nodes["o1"].X);
        Assert.Equal(100, parsedLayout.Views["all"].Nodes["o1"].Y);
        Assert.False(parsedLayout.Views.ContainsKey("group:all"));

        // /favicon.ico は 204 No Content を返して 404 コンソールエラーを抑止すること
        var favResp = await http.GetAsync("/favicon.ico");
        Assert.Equal(System.Net.HttpStatusCode.NoContent, favResp.StatusCode);

        // 開発モード HTML にズーム・パン復元のフックが含まれること
        var rootHtml = await http.GetStringAsync("/");
        Assert.Contains("_getViewState", rootHtml);
        Assert.Contains("_setViewState", rootHtml);
    }

    [Fact]
    public async Task DevServer_ServesScreenImagesViaEndpointAndEmbedsInExport()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        // ADR-55: 開発モードの HTML とスナップショットは data URI ではなく /api/images/... を参照する
        var devHtml = await http.GetStringAsync("/");
        Assert.DoesNotContain("data:image/", devHtml);
        var match = System.Text.RegularExpressions.Regex.Match(
            devHtml,
            @"(/api/images/bizspec-tool/bizspec-cli-viewer/business-objects\.png\?v=[0-9a-f]+)");
        Assert.True(match.Success, "開発モード HTML に /api/images/ の参照が含まれていません。");
        var imgUrl = match.Groups[1].Value;

        var snap = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        var appHtml = snap.GetProperty("appHtml").GetString()!;
        Assert.Contains(imgUrl, appHtml);
        Assert.DoesNotContain("data:image/", appHtml);

        // 画像配信エンドポイントが PNG バイト列・ETag・長期キャッシュヘッダー・セキュリティヘッダーを返すこと
        var imgResp = await http.GetAsync(imgUrl);
        Assert.Equal(System.Net.HttpStatusCode.OK, imgResp.StatusCode);
        Assert.Equal("image/png", imgResp.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(imgResp.Headers.ETag);
        Assert.Contains("immutable", imgResp.Headers.CacheControl?.ToString() ?? "");
        Assert.True(imgResp.Headers.TryGetValues("X-Content-Type-Options", out var nosniff));
        Assert.Contains("nosniff", nosniff);
        Assert.True(imgResp.Headers.TryGetValues("Content-Security-Policy", out var csp));
        Assert.Contains("sandbox", string.Join(";", csp));
        var expectedBytes = await File.ReadAllBytesAsync(
            Path.Combine(modelDir, "systems", "bizspec-tool", "ui", "bizspec-cli-viewer", "business-objects.png"));
        Assert.Equal(expectedBytes, await imgResp.Content.ReadAsByteArrayAsync());

        // If-None-Match が一致する場合は 304 Not Modified を返すこと
        using var conditionalReq = new HttpRequestMessage(HttpMethod.Get, imgUrl);
        conditionalReq.Headers.IfNoneMatch.Add(imgResp.Headers.ETag!);
        var notModResp = await http.SendAsync(conditionalReq);
        Assert.Equal(System.Net.HttpStatusCode.NotModified, notModResp.StatusCode);

        // 存在しない画像・不正なパスは 404 を返すこと
        var missingResp = await http.GetAsync("/api/images/bizspec-tool/bizspec-cli-viewer/missing.png");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missingResp.StatusCode);

        // ADR-44: /api/export の配布用単一 HTML は従来通り data:image/png;base64, を埋め込むこと
        var exportHtml = await http.GetStringAsync("/api/export");
        Assert.Contains("src=\"data:image/png;base64,", exportHtml);
        Assert.DoesNotContain("/api/images/", exportHtml);
    }

    [Fact]
    public async Task DevServer_EmbedsInitialDiagnosticsPreservesUtf8LayoutKeysAndDisposesIdempotently()
    {
        var modelDir = CreateTempModelCopy();
        var layoutFile = Path.Combine(modelDir, "layouts", "class-diagram.yaml");
        await File.WriteAllTextAsync(layoutFile, "views: [broken\n");

        var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        // 初期表示 HTML に警告バナーとルート付き診断データが埋め込まれていること
        var devHtml = await http.GetStringAsync("/");
        Assert.Contains("id=\"warning-banner\"", devHtml);
        Assert.Contains("id=\"info-banner\"", devHtml);
        Assert.Contains("data-initial-diagnostics=", devHtml);
        Assert.Contains("&quot;route&quot;:&quot;/business/objects&quot;", devHtml);

        var snap = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        var firstWarning = snap.GetProperty("warnings")[0];
        Assert.Equal("/business/objects", firstWarning.GetProperty("route").GetString());
        Assert.Equal("ビジネスオブジェクト（クラス図）", firstWarning.GetProperty("label").GetString());

        // レイアウトファイルを削除して日本語ビュー名を保存したとき \uXXXX へエスケープされないこと
        File.Delete(layoutFile);
        server.ReloadAndNotify();
        var saveResp = await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "group:モデル全体・成果物",
            expectedVersion = FileRevision.Missing,
            nodes = new Dictionary<string, object> { ["logical-model"] = new { x = 100, y = 120 } },
            reset = false,
        });
        saveResp.EnsureSuccessStatusCode();

        var savedYaml = await File.ReadAllTextAsync(layoutFile);
        Assert.Contains("\"group:モデル全体・成果物\":", savedYaml);
        Assert.DoesNotContain("\\u", savedYaml);

        // DisposeAsync の二重呼び出しが安全に冪等であること
        await server.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public async Task DevServer_WatchesNewYmlAndRecoversAfterItsRemoval()
    {
        var dir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(dir);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        var extra = Path.Combine(dir, "business", "tasks", "extra.yml");
        await File.WriteAllTextAsync(extra, "id: extra\n");
        var broken = await WaitForValidity(false);
        Assert.Contains("extra.yml", broken.GetProperty("errors").ToString());
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await http.GetAsync("/api/export")).StatusCode);
        File.Delete(extra);
        await WaitForValidity(true);

        var cliCsv = Path.Combine(dir, "exported.csv");
        Assert.Equal(0, CliApp.Run(["export-tests", dir, "-o", cliCsv], TextWriter.Null, TextWriter.Null));
        Assert.Equal(await File.ReadAllBytesAsync(cliCsv), await http.GetByteArrayAsync("/api/export-tests"));

        async Task<JsonElement> WaitForValidity(bool valid)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var snapshot = await http.GetFromJsonAsync<JsonElement>("/api/snapshot", timeout.Token);
                if (snapshot.GetProperty("ok").GetBoolean() == valid) return snapshot;
                await Task.Delay(100, timeout.Token);
            }
        }
    }

    [Fact]
    public async Task DevServer_SerializesConcurrentSavesBeforeSnapshotAndExport()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        var manifestPath = Path.Combine(modelDir, "bizspec.yaml");
        var actorsPath = Path.Combine(modelDir, "business", "actors.yaml");
        var summarySave = http.PostAsJsonAsync("/api/edit", new
        {
            file = "bizspec.yaml",
            expectedVersion = FileRevision.Read(manifestPath),
            path = new[] { "summary" },
            value = "parallel-summary",
        });
        var actorSave = http.PostAsJsonAsync("/api/edit", new
        {
            file = "business/actors.yaml",
            expectedVersion = FileRevision.Read(actorsPath),
            path = new[] { "actors", "id=stakeholder", "name" },
            value = "parallel-stakeholder",
        });

        var responses = await Task.WhenAll(summarySave, actorSave);
        foreach (var response in responses) response.EnsureSuccessStatusCode();

        var snapshot = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        Assert.True(snapshot.GetProperty("ok").GetBoolean());
        var appHtml = snapshot.GetProperty("appHtml").GetString();
        Assert.NotNull(appHtml);
        Assert.Contains("parallel-summary", appHtml);
        Assert.Contains("parallel-stakeholder", appHtml);

        var exportedHtml = await http.GetStringAsync("/api/export");
        Assert.Contains("parallel-summary", exportedHtml);
        Assert.Contains("parallel-stakeholder", exportedHtml);
    }

    [Fact]
    public async Task LivePrimePathAnalysisIsScopedToTheTabAndTracksRevisions()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        const string evaluated = "長い経路（プライムパス） · 61 / 61";
        const string ordinary = "長い経路（プライムパス） · 未評価";
        Assert.Contains(ordinary, await http.GetStringAsync("/"));
        Assert.Contains(evaluated, await http.GetStringAsync("/?prime-paths=1"));
        var before = await http.GetFromJsonAsync<JsonElement>("/api/snapshot?prime-paths=1");
        var rev = before.GetProperty("revision").GetString();
        var file = Path.Combine(modelDir, "business/use-cases/specification-agreement.yaml");
        var text = File.ReadAllText(file);
        File.WriteAllText(file, text[..text.IndexOf("  - id: cancel-after-business-review", StringComparison.Ordinal)]);
        server.ReloadAndNotify();
        var snapshot = await http.GetFromJsonAsync<JsonElement>($"/api/snapshot?since={rev}&prime-paths=1");
        Assert.Contains("60 / 61", snapshot.GetProperty("appHtml").GetString());
        Assert.Contains("60 / 61", await http.GetStringAsync("/api/export?prime-paths=1"));
        Assert.Contains(ordinary, await http.GetStringAsync("/"));
        Assert.Contains(ordinary, await http.GetStringAsync("/api/export"));
    }

    [Fact]
    public async Task SaveChecksUneditedFilesEvenWhenTimestampsAndLengthsStayTheSame()
    {
        var dir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(dir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        var actors = Path.Combine(dir, "business/actors.yaml");
        var before = File.ReadAllText(actors);
        var time = File.GetLastWriteTimeUtc(actors);
        var manifest = Path.Combine(dir, "bizspec.yaml");
        var edit = new { file = "bizspec.yaml", path = new[] { "name" }, value = "保存後", expectedVersion = FileRevision.Read(manifest) };

        File.WriteAllText(actors, before.Replace("actors:", "broken:"));
        File.SetLastWriteTimeUtc(actors, time);
        using var rejected = await http.PostAsJsonAsync("/api/edit", edit);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(edit.expectedVersion, FileRevision.Read(manifest));

        File.WriteAllText(actors, before);
        File.SetLastWriteTimeUtc(actors, time);
        using var accepted = await http.PostAsJsonAsync("/api/edit", edit);
        accepted.EnsureSuccessStatusCode();
        Assert.Contains("保存後", await http.GetStringAsync("/api/export"));
    }

    [Fact]
    public async Task BothExportsReadExternalEditsBeforeTheWatcherRuns()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        var file = Path.Combine(modelDir, "business/use-cases/specification-agreement.yaml");
        var original = File.ReadAllText(file);
        var endpoints = new[] { "/api/export", "/api/export-tests" };
        File.WriteAllText(file, "scenarios: [\n");
        foreach (var result in await Task.WhenAll(endpoints.Select(url => http.GetAsync(url))))
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
        File.WriteAllText(file, original.Replace("id: happy-path", "id: just-edited"));
        foreach (var text in await Task.WhenAll(endpoints.Select(url => http.GetStringAsync(url))))
            Assert.Contains("just-edited", text);
    }

    [Fact]
    public async Task DevServer_RejectsBothExportsOnStructuralErrorAndRecoversWithCsvBom()
    {
        var modelDir = CreateTempModelCopy();
        await using var server = new BizSpecDevServer(modelDir);
        await server.StartAsync(port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        var initialHtml = await http.GetAsync("/api/export");
        var initialCsv = await http.GetAsync("/api/export-tests");
        initialHtml.EnsureSuccessStatusCode();
        initialCsv.EnsureSuccessStatusCode();
        var initialCsvBytes = await initialCsv.Content.ReadAsByteArrayAsync();
        Assert.True(initialCsvBytes.Length >= 3);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, initialCsvBytes[..3]);

        var actorsPath = Path.Combine(modelDir, "business", "actors.yaml");
        var originalActors = await File.ReadAllTextAsync(actorsPath);
        await File.WriteAllTextAsync(actorsPath, "actors: [unclosed\n");
        server.ReloadAndNotify();

        var brokenSnapshot = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        Assert.False(brokenSnapshot.GetProperty("ok").GetBoolean());
        var brokenHtml = await http.GetAsync("/api/export");
        var brokenCsv = await http.GetAsync("/api/export-tests");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, brokenHtml.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, brokenCsv.StatusCode);

        await File.WriteAllTextAsync(actorsPath, originalActors);
        server.ReloadAndNotify();

        (await http.GetAsync("/api/export")).EnsureSuccessStatusCode();
        var recoveredCsv = await http.GetAsync("/api/export-tests");
        recoveredCsv.EnsureSuccessStatusCode();
        var recoveredCsvBytes = await recoveredCsv.Content.ReadAsByteArrayAsync();
        Assert.True(recoveredCsvBytes.Length >= 3);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, recoveredCsvBytes[..3]);
    }
}
