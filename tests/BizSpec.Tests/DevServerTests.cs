using System.Net.Http.Json;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Core.Editing;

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
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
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
}
