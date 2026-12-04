using System.Net.Http.Json;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Core.Editing;
using BizSpec.Core.Loading;

namespace BizSpec.Tests;

public sealed class SaveSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bizspec-save-" + Guid.NewGuid().ToString("N"));
    public SaveSafetyTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "business"));
        File.WriteAllText(Path.Combine(_root, "bizspec.yaml"), "schema_version: \"0.1\"\nname: sample # keep name\n");
        File.WriteAllText(Path.Combine(_root, "business/actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(_root, "business/objects.yaml"), "objects: []\n");
    }
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void TextSaveRejectsInvalidAndStaleRequestsWithoutChangingSource()
    {
        var path = Path.Combine(_root, "bizspec.yaml");
        var original = File.ReadAllText(path);
        var version = FileRevision.Read(path);
        var patcher = new YamlTextPatcher();
        var invalid = patcher.ApplyEdit(_root, new("bizspec.yaml", ["name"], "", version));
        Assert.False(invalid.Success);
        Assert.Equal(original, File.ReadAllText(path));
        var changed = patcher.ApplyEdit(_root, new("bizspec.yaml", ["summary"], "added", version));
        Assert.True(changed.Success, changed.ErrorMessage);
        Assert.Contains("# keep name", File.ReadAllText(path));
        var after = File.ReadAllText(path);
        Assert.False(patcher.ApplyEdit(_root, new("bizspec.yaml", ["name"], "stale", version)).Success);
        Assert.Equal(after, File.ReadAllText(path));
        Assert.False(patcher.ApplyEdit(_root, new("bizspec.yaml", ["name"], "no version")).Success);
        Assert.Equal(after, File.ReadAllText(path));
    }

    [Fact]
    public void TextSaveRejectsBrokenModelReferencesBeforeWriting()
    {
        var path = Path.Combine(_root, "business/objects.yaml");
        File.WriteAllText(path, "objects:\n  - { id: parent, name: Parent }\n  - { id: child, name: Child, extends: parent }\n");
        var original = File.ReadAllText(path);
        var result = new YamlTextPatcher().ApplyEdit(_root,
            new("business/objects.yaml", ["objects", "id=child", "extends"], "missing-parent", FileRevision.Read(path)));
        Assert.False(result.Success);
        Assert.Contains("missing-parent", result.ErrorMessage);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void GenericLayoutEditCannotSaveSchemaViolationsEvenWhenModelIsInvalid()
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var path = Path.Combine(_root, "layouts/class-diagram.yaml");
        File.WriteAllText(path, "views: { all: { nodes: { a: { x: 10, y: 20 } }, edges: [{ from: a, to: a, label: old }] } }\n");
        File.WriteAllText(Path.Combine(_root, "bizspec.yaml"), "name: invalid\n");
        var original = File.ReadAllText(path);
        var patcher = new YamlTextPatcher();
        var invalid = patcher.ApplyEdit(_root, new("layouts/class-diagram.yaml",
            ["views", "all", "nodes", "a", "x"], "not-a-number", FileRevision.Read(path)));
        Assert.False(invalid.Success);
        Assert.Equal(original, File.ReadAllText(path));
        // Text edit can update string layout metadata without requiring a valid logical model.
        var allowed = patcher.ApplyEdit(_root, new("layouts/class-diagram.yaml",
            ["views", "all", "edges", "0", "label"], "new label", FileRevision.Read(path)));
        Assert.True(allowed.Success, allowed.ErrorMessage);
        Assert.Contains("new label", File.ReadAllText(path));
    }

    [Fact]
    public void ModelSnapshotVersionsDescribeTheTextThatWasParsed()
    {
        var path = Path.Combine(_root, "bizspec.yaml");
        var (model, _) = new ModelLoader().Load(_root);
        Assert.NotNull(model);
        var version = model.FileVersions["bizspec.yaml"];
        Assert.Equal(FileRevision.Read(path), version);
        File.AppendAllText(path, "# external\n");
        Assert.NotEqual(FileRevision.Read(path), version);
        Assert.Equal(version, model.FileVersions["bizspec.yaml"]);
    }

    [Fact]
    public void LayoutSavePreservesCommentsAndOtherViewsAndRejectsStaleOrInvalidCoordinates()
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var path = Path.Combine(_root, "layouts/class-diagram.yaml");
        File.WriteAllText(path, """
            # layout comment
            views:
              all:
                nodes:
                  a:
                    x: 10 # keep x note
                    y: 20
                    w: 300 # retain width
                edges: [] # retain edges
              "group:other":
                nodes: { b: { x: 30, y: 40 } } # retain other
            """);
        var original = File.ReadAllText(path);
        var version = FileRevision.Read(path);
        var patcher = new ClassDiagramLayoutPatcher();
        var result = patcher.ApplyUpdate(_root, new("all", new() { ["a"] = new(100, 200) }, ExpectedVersion: version));
        Assert.True(result.Success, result.ErrorMessage);
        var updated = File.ReadAllText(path);
        Assert.Contains("x: 100 # keep x note", updated);
        Assert.Contains("w: 300 # retain width", updated);
        Assert.Contains("edges: [] # retain edges", updated);
        Assert.Contains("nodes: { b: { x: 30, y: 40 } } # retain other", updated);
        Assert.Contains("# layout comment", updated);
        var stale = patcher.ApplyUpdate(_root, new("all", new() { ["a"] = new(1, 2) }, ExpectedVersion: version));
        Assert.False(stale.Success);
        Assert.True(stale.IsConflict);
        Assert.Equal(updated, File.ReadAllText(path));
        Assert.False(patcher.ApplyUpdate(_root, new("all", new() { ["a"] = new(double.NaN, 2) }, ExpectedVersion: FileRevision.Read(path))).Success);
        Assert.Equal(updated, File.ReadAllText(path));
        Assert.NotEqual(original, updated);
    }

    [Fact]
    public void LayoutPatcherHandlesBracesInFlowStringsAndPreservesHeaderCommentsOnReset()
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var path = Path.Combine(_root, "layouts/class-diagram.yaml");
        File.WriteAllText(path, """
            views: # keep views header
              all:
                nodes: { a: { x: 10, y: 20 } }
                edges: [{ from: a, to: b, label: "brace}inside" }]
            """);
        var patcher = new ClassDiagramLayoutPatcher();
        var updated = patcher.ApplyUpdate(_root, new("all", new() { ["a"] = new(10, 20), ["b"] = new(50, 60) }, ExpectedVersion: FileRevision.Read(path)));
        Assert.True(updated.Success, updated.ErrorMessage);
        var textAfterAdd = File.ReadAllText(path);
        Assert.Contains("brace}inside", textAfterAdd);
        Assert.Contains("# keep views header", textAfterAdd);
        Assert.Empty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml", textAfterAdd));

        var reset = patcher.ApplyUpdate(_root, new("all", new(), Reset: true, ExpectedVersion: FileRevision.Read(path)));
        Assert.True(reset.Success, reset.ErrorMessage);
        var textAfterReset = File.ReadAllText(path);
        Assert.Contains("# keep views header", textAfterReset);
        Assert.Empty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml", textAfterReset));
    }

    [Fact]
    public void LayoutCanBeCreatedAndResetWhileLogicalModelIsInvalid()
    {
        File.WriteAllText(Path.Combine(_root, "bizspec.yaml"), "name: invalid\n");
        var patcher = new ClassDiagramLayoutPatcher();
        var path = Path.Combine(_root, "layouts/class-diagram.yaml");
        var result = patcher.ApplyUpdate(_root, new("all", new() { ["a"] = new(100, 200) }, ExpectedVersion: FileRevision.Missing));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("\"a\"", File.ReadAllText(path));
        result = patcher.ApplyUpdate(_root, new("all", new(), true, FileRevision.Read(path)));
        Assert.True(result.Success, result.ErrorMessage);
        var stream = new YamlDotNet.RepresentationModel.YamlStream();
        stream.Load(new StringReader(File.ReadAllText(path)));
        var root = (YamlDotNet.RepresentationModel.YamlMappingNode)stream.Documents[0].RootNode;
        var views = (YamlDotNet.RepresentationModel.YamlMappingNode)root.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("views")];
        Assert.Empty(views.Children);
    }

    [Fact]
    public async Task HttpSaveRequiresLoadedVersionAndRejectsExternalEdits()
    {
        await using var server = new BizSpecDevServer(_root);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };
        var initial = await http.GetStringAsync("/");
        Assert.Contains("data-file-versions", initial);
        Assert.Contains("warning-banner", initial);
        Assert.Contains("pendingReload", initial);
        Assert.Contains("expectedVersion: expectedVersion", initial);
        Assert.Contains("expectedVersion: layoutVersion", initial);
        var path = Path.Combine(_root, "bizspec.yaml");
        var version = FileRevision.Read(path);
        File.AppendAllText(path, "# IDE changed\n");
        var before = File.ReadAllText(path);
        var response = await http.PostAsJsonAsync("/api/edit", new { file = "bizspec.yaml", path = new[] { "name" }, value = "stale", expectedVersion = version });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.True(result.GetProperty("conflict").GetBoolean());
        Assert.Equal(before, File.ReadAllText(path));
        var missing = await http.PostAsJsonAsync("/api/edit", new { file = "bizspec.yaml", path = new[] { "name" }, value = "without version" });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Equal(before, File.ReadAllText(path));
    }
}
