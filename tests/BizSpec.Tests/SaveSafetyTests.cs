using System.Net.Http.Json;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Yaml.Editing;
using BizSpec.Yaml.Loading;
using BizSpec.Core.Validation;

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
    public void Dispose() => TemporaryFolder.Delete(_root);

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
    public void SaveWaitsForAProgramThatBrieflyOpensTheFile()
    {
        var path = Path.Combine(_root, "bizspec.yaml");
        var version = FileRevision.Read(path);
        const string updated = "schema_version: \"0.1\"\nname: changed\n";
        // Windows が最初の置き換えを拒否してから、再試行の前にファイルを閉じる。
        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var result = FileRevision.Commit(path, version, updated, waitBeforeRetry: reader.Dispose);

        Assert.Null(result.Error);
        if (OperatingSystem.IsWindows())
            Assert.False(reader.CanRead, "ファイルの置き換えが再試行されませんでした。");
        Assert.Equal(updated, File.ReadAllText(path));
    }

    [Fact]
    public void VerifiedEditResolvesTaggedKeysAndDoesNotReuseAnEarlierDocument()
    {
        const string file = "business/objects.yaml";
        var path = Path.Combine(_root, file);
        File.WriteAllText(path, """
            objects:
              - !!str id: parent
                !!str name: 初期値
              - id: child
                name: 別の項目
                extends: parent
            """);
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);
        var patcher = new YamlTextPatcher();
        var first = patcher.ApplyEdit(_root,
            new(file, ["objects", "id=parent", "name"], "変更: 親", FileRevision.Read(path)));
        Assert.True(first.Success, first.ErrorMessage);
        var second = patcher.ApplyEdit(_root, new(file, ["objects", "1", "name"], "変更: 子", first.NewVersion));
        Assert.True(second.Success, second.ErrorMessage);
        var updated = File.ReadAllText(path);
        var invalid = patcher.ApplyEdit(_root, new(file, ["objects", "id=child", "extends"], "missing", second.NewVersion));
        Assert.False(invalid.Success);
        Assert.Contains("missing", invalid.ErrorMessage);
        Assert.Equal(updated, File.ReadAllText(path));
        var model = YamlModelValidator.LoadAndValidate(_root).Model!;
        Assert.Equal("変更: 親", model.Objects.Single(o => o.Id == "parent").Name);
        Assert.Equal("変更: 子", model.Objects.Single(o => o.Id == "child").Name);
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

    [Theory]
    [InlineData("views: ", 80)]
    [InlineData("views: ", 110)]
    [InlineData("views: {}\n---\n", 110)]
    public void LayoutSaveRejectsOverlyNestedYamlWithoutChangingSource(string prefix, int depth)
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var path = Path.Combine(_root, "layouts/class-diagram.yaml");
        var original = prefix + new string('[', depth) + "null" + new string(']', depth);
        File.WriteAllText(path, original);

        var result = new ClassDiagramLayoutPatcher().ApplyUpdate(_root,
            new("all", [], Reset: true, ExpectedVersion: FileRevision.Read(path)));

        Assert.False(result.Success);
        Assert.False(result.IsConflict);
        Assert.Contains("YAML", result.ErrorMessage);
        Assert.Equal(original, File.ReadAllText(path));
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
        Assert.Contains("a: { x: 100, y: 200 }", File.ReadAllText(path));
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
        Assert.Contains("data-resume", initial);
        Assert.Contains("data-retry", initial);
        Assert.Contains("conflict-note", initial);
        Assert.Contains("aria-busy", initial);
        Assert.Contains("role=\"status\"", initial);
        Assert.Contains("aria-live=\"polite\"", initial);
        Assert.Contains("data-revision=", initial);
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

    [Fact]
    public void TextPatcherBlocksCaseMismatchAndUnmanagedYamlAndHandlesFlowBlockEdgeCases()
    {
        var patcher = new YamlTextPatcher();
        // モデル外の任意 YAML は編集拒否
        var draftPath = Path.Combine(_root, "draft.yaml");
        File.WriteAllText(draftPath, "note: hello\n");
        var unmanaged = patcher.ApplyEdit(_root, new("draft.yaml", ["note"], "changed", FileRevision.Read(draftPath)));
        Assert.False(unmanaged.Success);
        Assert.Equal("note: hello\n", File.ReadAllText(draftPath));

        // 大文字小文字違いのパスによる検証バイパスを拒否
        var bizPath = Path.Combine(_root, "bizspec.yaml");
        var upper = patcher.ApplyEdit(_root, new("BIZSPEC.YAML", ["name"], "", FileRevision.Read(bizPath)));
        Assert.False(upper.Success);

        // 複数行フロー配列の末尾・ネストフローマッピング末尾・末尾カンマ付きフローマッピングへの挿入
        var multiFlowYaml = "id: s1\nname: A\npath: [\n  t1,\n  t2\n]\n";
        var patchedMulti = patcher.PatchText(multiFlowYaml, ["expected"], "完了", out var err1);
        Assert.NotNull(patchedMulti);
        Assert.Null(err1);
        Assert.Contains("expected: 完了", patchedMulti);

        var nestedFlowYaml = "screens:\n  - { id: s1, name: A, extra: { a: 1 }, }\n";
        var patchedNested = patcher.PatchText(nestedFlowYaml, ["screens", "id=s1", "description"], "説明", out var err2);
        Assert.NotNull(patchedNested);
        Assert.Null(err2);
        Assert.Contains("description: 説明", patchedNested);

        // YAML 数値リテラル・非有限リテラル・制御文字は自動クォートされてスキーマ通過
        var hexRes = patcher.ApplyEdit(_root, new("bizspec.yaml", ["summary"], "0x10", FileRevision.Read(bizPath)));
        Assert.True(hexRes.Success, hexRes.ErrorMessage);
        var nanRes = patcher.ApplyEdit(_root, new("bizspec.yaml", ["summary"], ".nan", FileRevision.Read(bizPath)));
        Assert.True(nanRes.Success, nanRes.ErrorMessage);
        var ctrlRes = patcher.ApplyEdit(_root, new("bizspec.yaml", ["summary"], "line1\u2028line2", FileRevision.Read(bizPath)));
        Assert.True(ctrlRes.Success, ctrlRes.ErrorMessage);

        // 先頭空行＋インデント付きブロックスカラーと改行のみブロックスカラー
        var blockYaml = "summary: | # keep comment\n  initial\n";
        var patchedIndented = patcher.PatchText(blockYaml, ["summary"], "\n  indented", out var err3);
        Assert.NotNull(patchedIndented);
        Assert.Null(err3);
        Assert.Contains("# keep comment", patchedIndented);

        var patchedNlOnly = patcher.PatchText(blockYaml, ["summary"], "\n", out var err4);
        Assert.NotNull(patchedNlOnly);
        Assert.Null(err4);
        Assert.Contains("# keep comment", patchedNlOnly);
    }

    [Fact]
    public void LayoutPatcherHandlesHashInFlowPreservesBomAndAvoidsEmptyFileCreation()
    {
        var patcher = new ClassDiagramLayoutPatcher();
        var layoutPath = Path.Combine(_root, "layouts/class-diagram.yaml");

        // ファイル未存在時のリセットは空ファイルを作らない
        var emptyReset = patcher.ApplyUpdate(_root, new("all", [], Reset: true, ExpectedVersion: FileRevision.Missing));
        Assert.True(emptyReset.Success, emptyReset.ErrorMessage);
        Assert.False(File.Exists(layoutPath));

        // プレーンスカラー内の # (C#) を含むフロー構造のリセットと BOM 保持、小数・丸め検証
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        File.WriteAllText(layoutPath, """
            views:
              all:
                nodes: { a: { x: 10.4, y: 20 } }
                edges: [{ from: a, to: b, label: C# }]
            """, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        // 0.4 幅は最小 1 へ丸められスキーマ違反にならず、-0.1 は 0 になる
        var smallUpdate = patcher.ApplyUpdate(_root, new("all", new() { ["a"] = new(-0.1, 20, 0.4, 0.4) }, ExpectedVersion: FileRevision.Read(layoutPath)));
        Assert.True(smallUpdate.Success, smallUpdate.ErrorMessage);
        var bytesAfter = File.ReadAllBytes(layoutPath);
        Assert.True(bytesAfter.Length >= 3 && bytesAfter[0] == 0xEF && bytesAfter[1] == 0xBB && bytesAfter[2] == 0xBF);
        Assert.DoesNotContain("-0", File.ReadAllText(layoutPath));

        var resetHash = patcher.ApplyUpdate(_root, new("all", [], Reset: true, ExpectedVersion: FileRevision.Read(layoutPath)));
        Assert.True(resetHash.Success, resetHash.ErrorMessage);
    }

    [Fact]
    public async Task DevServerEnforcesCsrfGuardsLayoutConflictAndSnapshotWarnings()
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var layoutPath = Path.Combine(_root, "layouts/class-diagram.yaml");
        File.WriteAllText(layoutPath, "views: { invalid_key: { nodes: { a: { x: 0, y: 0 } } } }\n");

        await using var server = new BizSpecDevServer(_root);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        // 不正レイアウト時に /api/snapshot が ok: true かつ warnings 非空を返すこと
        var snap = await http.GetFromJsonAsync<JsonElement>("/api/snapshot");
        Assert.True(snap.GetProperty("ok").GetBoolean());
        Assert.True(snap.GetProperty("warnings").GetArrayLength() > 0);

        // text/plain 単純 POST（CSRF）を 415 で拒否
        var plainPost = await http.PostAsync("/api/edit", new StringContent("{}", System.Text.Encoding.UTF8, "text/plain"));
        Assert.Equal(System.Net.HttpStatusCode.UnsupportedMediaType, plainPost.StatusCode);

        // 外部 Origin を 403 で拒否
        using var crossOriginReq = new HttpRequestMessage(HttpMethod.Post, "/api/edit")
        {
            Content = JsonContent.Create(new { file = "bizspec.yaml", path = new[] { "name" }, value = "x", expectedVersion = "bad" }),
        };
        crossOriginReq.Headers.Add("Origin", "https://evil.example");
        var crossOriginRes = await http.SendAsync(crossOriginReq);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, crossOriginRes.StatusCode);

        // /api/layout/class-diagram の 409 Conflict と 400 Bad Request
        File.WriteAllText(layoutPath, "views: { all: { nodes: { a: { x: 10, y: 20 } } } }\n");
        var layoutConflict = await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "all",
            nodes = new Dictionary<string, object> { ["a"] = new { x = 30, y = 40 } },
            reset = false,
            expectedVersion = "stale-version",
        });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, layoutConflict.StatusCode);

        var layoutBad = await http.PostAsJsonAsync("/api/layout/class-diagram", new
        {
            view = "",
            nodes = new Dictionary<string, object>(),
            reset = false,
            expectedVersion = FileRevision.Read(layoutPath),
        });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, layoutBad.StatusCode);
    }

    [Fact]
    public void ClassDiagramPatcherFollowsBandsEdgesAndInheritancesWhenNodesMove()
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var layoutPath = Path.Combine(_root, "layouts/class-diagram.yaml");
        File.WriteAllText(layoutPath, """
            # レイアウトコメント
            views:
              all:
                bands:
                  "コア": { x: 40, y: 50, w: 500, h: 300 }
                  "未移動": { x: 700, y: 50, w: 240, h: 160 }
                nodes:
                  parent: { x: 80, y: 100, w: 180, h: 60 }
                  child: { x: 320, y: 240, w: 180, h: 60 }
                  other: { x: 730, y: 100, w: 180, h: 60 }
                edges:
                  - from: parent
                    to: child
                    from_side: top
                    to_side: top
                    from_pos: 160
                    to_pos: 400
                    points: [[160, 80], [400, 80]]
                    label_pos: [280, 70]
                  - from: other
                    to: other
                    from_side: right
                    to_side: right
                    from_pos: 130
                    to_pos: 130
                    label_pos: [940, 130]
                inheritances:
                  parent:
                    side: bottom
                    anchor: 170
                    bus: 200
                    bus_x: 290
                    child_anchors:
                      child: 270
                    label: 継承
                    label_pos: [250, 190]
            """);

        var patcher = new ClassDiagramLayoutPatcher();
        // parent を (+40, +20)、child を (+40, +20) へ平行移動（other は未移動）
        var res1 = patcher.ApplyUpdate(_root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate>
            {
                ["parent"] = new(120, 120),
                ["child"] = new(360, 260),
                ["other"] = new(730, 100),
            },
            Reset: false,
            ExpectedVersion: FileRevision.Read(layoutPath)));
        Assert.True(res1.Success, res1.ErrorMessage);

        var yaml1 = File.ReadAllText(layoutPath);
        Assert.Contains("# レイアウトコメント", yaml1);
        var deserializer = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
            .Build();
        var parsed1 = deserializer.Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(yaml1);
        var view1 = parsed1.Views["all"];

        // バンド「コア」が (+40, +20) 平行移動し、「未移動」はそのまま
        Assert.Equal(80, view1.Bands["コア"].X);
        Assert.Equal(70, view1.Bands["コア"].Y);
        Assert.Equal(500, view1.Bands["コア"].W);
        Assert.Equal(300, view1.Bands["コア"].H);
        Assert.Equal(700, view1.Bands["未移動"].X);

        // エッジ0が (+40, +20) 平行移動し、エッジ1は不変
        Assert.Equal(200, view1.Edges[0].FromPos);
        Assert.Equal(440, view1.Edges[0].ToPos);
        Assert.Equal(new[] { 200.0, 100.0 }, view1.Edges[0].Points[0]);
        Assert.Equal(new[] { 440.0, 100.0 }, view1.Edges[0].Points[1]);
        Assert.Equal(new[] { 320.0, 90.0 }, view1.Edges[0].LabelPos);
        Assert.Equal(130, view1.Edges[1].FromPos);

        // 継承レイアウトも追従
        var inh1 = view1.Inheritances["parent"];
        Assert.Equal(210, inh1.Anchor);
        Assert.Equal(220, inh1.Bus);
        Assert.Equal(330, inh1.BusX);
        Assert.Equal(290, inh1.ChildAnchors!["child"]);
        Assert.Equal(new[] { 290.0, 210.0 }, inh1.LabelPos);

        // さらに child だけを (+60, 0) 移動したとき、エッジの片端とバンド幅が追従すること
        var res2 = patcher.ApplyUpdate(_root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate>
            {
                ["parent"] = new(120, 120),
                ["child"] = new(420, 260),
                ["other"] = new(730, 100),
            },
            Reset: false,
            ExpectedVersion: res1.NewVersion));
        Assert.True(res2.Success, res2.ErrorMessage);

        var view2 = deserializer.Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(File.ReadAllText(layoutPath)).Views["all"];
        Assert.Equal(560, view2.Bands["コア"].W);
        Assert.Equal(200, view2.Edges[0].FromPos);
        Assert.Equal(500, view2.Edges[0].ToPos);
        Assert.Equal(new[] { 200.0, 100.0 }, view2.Edges[0].Points[0]);
        Assert.Equal(new[] { 500.0, 100.0 }, view2.Edges[0].Points[1]);
        Assert.Equal(new[] { 350.0, 90.0 }, view2.Edges[0].LabelPos);
    }

    [Fact]
    public void YamlTextPatcherHandlesScalarAliasAnchorAndTagWithoutBreakingReferences()
    {
        var manifestPath = Path.Combine(_root, "bizspec.yaml");
        File.WriteAllText(manifestPath, """
            schema_version: "0.1"
            name: &shared 共通名
            summary: *shared
            """);

        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);

        var patcher = new YamlTextPatcher();

        // 1. エイリアス側 (summary: *shared) を編集しても、アンカー定義 (name: &shared) を壊さず保存できること
        var resAlias = patcher.ApplyEdit(_root, new YamlEditRequest(
            "bizspec.yaml", ["summary"], "新しい概要", FileRevision.Read(manifestPath)));
        Assert.True(resAlias.Success, resAlias.ErrorMessage);
        var afterAlias = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(afterAlias.IsValid, string.Join(Environment.NewLine, afterAlias.Errors));
        Assert.Equal("共通名", afterAlias.Model!.Manifest.Name);
        Assert.Equal("新しい概要", afterAlias.Model.Manifest.Summary);
        Assert.Contains("name: &shared 共通名", File.ReadAllText(manifestPath));

        // 2. アンカー定義側 (name: &shared) を編集しても、外部エイリアス (summary: *shared) を壊さず独立更新できること
        File.WriteAllText(manifestPath, """
            schema_version: "0.1"
            name: &shared 共通名
            summary: *shared
            """);
        var resAnchor = patcher.ApplyEdit(_root, new YamlEditRequest(
            "bizspec.yaml", ["name"], "変更後の名前", FileRevision.Read(manifestPath)));
        Assert.True(resAnchor.Success, resAnchor.ErrorMessage);
        var afterAnchor = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(afterAnchor.IsValid, string.Join(Environment.NewLine, afterAnchor.Errors));
        Assert.Equal("変更後の名前", afterAnchor.Model!.Manifest.Name);
        Assert.Equal("共通名", afterAnchor.Model.Manifest.Summary);

        // 3. アンカー付きブロックスカラー (コメント付き) と明示タグ !!str 付きスカラー
        File.WriteAllText(manifestPath, """
            schema_version: "0.1"
            name: !!str 123
            summary: &blk | # 説明コメント
              1行目
              2行目
            """);
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);
        var resTag = patcher.ApplyEdit(_root, new YamlEditRequest(
            "bizspec.yaml", ["name"], "タグ付き更新", FileRevision.Read(manifestPath)));
        Assert.True(resTag.Success, resTag.ErrorMessage);
        var resBlock = patcher.ApplyEdit(_root, new YamlEditRequest(
            "bizspec.yaml", ["summary"], "更新1行目\n更新2行目\n", resTag.NewVersion));
        Assert.True(resBlock.Success, resBlock.ErrorMessage);
        var textAfterBlock = File.ReadAllText(manifestPath);
        Assert.Contains("# 説明コメント", textAfterBlock);
        var afterBlock = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(afterBlock.IsValid, string.Join(Environment.NewLine, afterBlock.Errors));
        Assert.Equal("タグ付き更新", afterBlock.Model!.Manifest.Name);
        Assert.Equal("更新1行目\n更新2行目\n", afterBlock.Model.Manifest.Summary.Replace("\r\n", "\n"));
    }

    [Fact]
    public void YamlTextPatcherHandlesSequenceAndMappingAliasesIncludingOptionalKeyInsertion()
    {
        Directory.CreateDirectory(Path.Combine(_root, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(_root, "business", "use-cases"));
        Directory.CreateDirectory(Path.Combine(_root, "systems", "app", "use-cases"));

        File.WriteAllText(Path.Combine(_root, "business", "actors.yaml"), "actors: [{ id: u, name: 担当者 }]\n");
        var objPath = Path.Combine(_root, "business", "objects.yaml");
        File.WriteAllText(objPath, """
            objects:
              - id: target
                name: 参照先
              - id: o1
                name: オブジェクト1
                relations:
                  - &rel1 { to: target, kind: association, label: 初期ラベル }
              - id: o2
                name: オブジェクト2
                relations:
                  - *rel1
            """);
        File.WriteAllText(Path.Combine(_root, "business", "tasks", "run.yaml"), """
            id: run
            name: 実行
            kind: service
            actor: u
            outcomes: [{ id: ok, name: 完了 }]
            """);
        var bucPath = Path.Combine(_root, "business", "use-cases", "flow.yaml");
        File.WriteAllText(bucPath, """
            id: flow
            name: 業務フロー
            preconditions: &shared_pre
              - 共通前提1
            nodes:
              - { id: s, kind: start }
              - { id: t, kind: task, task: run }
              - { id: e, kind: end, name: 完了 }
            transitions:
              - { id: tr1, from: s, to: t }
              - { id: tr2, from: t, outcome: ok, to: e }
            scenarios:
              - id: sc1
                name: 正常
                preconditions: *shared_pre
                path: [tr1, tr2]
            """);
        File.WriteAllText(Path.Combine(_root, "systems", "app", "system.yaml"), "id: app\nname: App\n");
        var sucPath = Path.Combine(_root, "systems", "app", "use-cases", "run.yaml");
        File.WriteAllText(sucPath, """
            id: run
            kind: service
            refines: run
            name: 実行処理
            nodes:
              - { id: s, kind: start }
              - { id: a1, kind: action, name: 処理1, description: 説明する }
              - { id: e, kind: end, outcome: ok }
            transitions:
              - { id: t1, from: s, to: a1 }
              - { id: t2, from: a1, to: e }
            scenarios:
              - id: sc1
                name: 正常
                outcome: ok
                path: [t1, t2]
            """);

        var before = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(before.IsValid, string.Join(Environment.NewLine, before.Errors));
        var patcher = new YamlTextPatcher();

        // シーケンスエイリアス (*shared_pre) 経由の編集で、元の preconditions が変わらないこと
        var resSeq = patcher.ApplyEdit(_root, new YamlEditRequest(
            "business/use-cases/flow.yaml",
            ["scenarios", "id=sc1", "preconditions", "0"],
            "シナリオ固有前提",
            FileRevision.Read(bucPath)));
        Assert.True(resSeq.Success, resSeq.ErrorMessage);

        // マッピングエイリアス (*rel1) 経由の既存キー編集＋省略キー新規挿入で、参照元が変わらないこと
        var resMapEdit = patcher.ApplyEdit(_root, new YamlEditRequest(
            "business/objects.yaml",
            ["objects", "id=o2", "relations", "0", "label"],
            "2番目のラベル",
            FileRevision.Read(objPath)));
        Assert.True(resMapEdit.Success, resMapEdit.ErrorMessage);

        var resMapInsert = patcher.ApplyEdit(_root, new YamlEditRequest(
            "business/objects.yaml",
            ["objects", "id=o2", "relations", "0", "multiplicity"],
            "1",
            resMapEdit.NewVersion));
        Assert.True(resMapInsert.Success, resMapInsert.ErrorMessage);

        var after = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(after.IsValid, string.Join(Environment.NewLine, after.Errors));
        var buc = Assert.Single(after.Model!.BusinessUseCases);
        Assert.Equal("共通前提1", buc.Preconditions[0]);
        Assert.Equal("シナリオ固有前提", buc.Scenarios[0].Preconditions[0]);
        var o1 = after.Model.Objects.Single(o => o.Id == "o1");
        var o2 = after.Model.Objects.Single(o => o.Id == "o2");
        Assert.Equal("初期ラベル", o1.Relations[0].Label);
        Assert.Null(o1.Relations[0].Multiplicity);
        Assert.Equal("2番目のラベル", o2.Relations[0].Label);
        Assert.Equal("1", o2.Relations[0].Multiplicity);
    }

    [Fact]
    public void ClassDiagramPatcherHandlesAnchorAndAliasAcrossNodesAndViews()
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        var layoutPath = Path.Combine(_root, "layouts/class-diagram.yaml");
        File.WriteAllText(layoutPath, """
            views:
              all:
                nodes:
                  a: &pos { x: 100, y: 100 }
                  b: *pos
              "group:core":
                nodes:
                  a: *pos
            """);

        var patcher = new ClassDiagramLayoutPatcher();
        var deserializer = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
            .Build();

        // 1. エイリアス側 b だけ移動しても a や他ビューが動かないこと
        var r1 = patcher.ApplyUpdate(_root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate>
            {
                ["a"] = new(100, 100),
                ["b"] = new(240, 180),
            },
            Reset: false,
            ExpectedVersion: FileRevision.Read(layoutPath)));
        Assert.True(r1.Success, r1.ErrorMessage);
        var l1 = deserializer.Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(File.ReadAllText(layoutPath));
        Assert.Equal(100, l1.Views["all"].Nodes["a"].X);
        Assert.Equal(240, l1.Views["all"].Nodes["b"].X);
        Assert.Equal(100, l1.Views["group:core"].Nodes["a"].X);

        // 2. アンカー定義側 a だけ移動しても他ビューの *pos が連動せず壊れないこと
        var r2 = patcher.ApplyUpdate(_root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate>
            {
                ["a"] = new(320, 140),
                ["b"] = new(240, 180),
            },
            Reset: false,
            ExpectedVersion: r1.NewVersion));
        Assert.True(r2.Success, r2.ErrorMessage);
        var l2 = deserializer.Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(File.ReadAllText(layoutPath));
        Assert.Equal(320, l2.Views["all"].Nodes["a"].X);
        Assert.Equal(100, l2.Views["group:core"].Nodes["a"].X);

        // 3. アンカー定義を含むビュー all をリセットしても、別ビューが参照していたアンカーが壊れないこと
        File.WriteAllText(layoutPath, """
            views:
              all:
                nodes:
                  a: &pos2 { x: 150, y: 160 }
              "group:core":
                nodes:
                  a: *pos2
            """);
        var r3 = patcher.ApplyUpdate(_root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate>(),
            Reset: true,
            ExpectedVersion: FileRevision.Read(layoutPath)));
        Assert.True(r3.Success, r3.ErrorMessage);
        var l3 = deserializer.Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(File.ReadAllText(layoutPath));
        Assert.False(l3.Views.ContainsKey("all"));
        Assert.Equal(150, l3.Views["group:core"].Nodes["a"].X);
        Assert.Equal(160, l3.Views["group:core"].Nodes["a"].Y);
    }

    [Fact]
    public void YamlTextPatcherHandlesNextLineAnchorTagCommentsEmptyTaggedScalarsAndShadowedAnchors()
    {
        var manifestPath = Path.Combine(_root, "bizspec.yaml");
        var patcher = new YamlTextPatcher();

        // 1. 改行後に値があるアンカー定義 (name: &a\n  old) + コメント保持
        File.WriteAllText(manifestPath, "schema_version: \"0.1\"\nname: &a # 名前コメント\n  元の名前\nsummary: *a\n");
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);
        var r1 = patcher.ApplyEdit(_root, new YamlEditRequest("bizspec.yaml", ["name"], "新しい名前", FileRevision.Read(manifestPath)));
        Assert.True(r1.Success, r1.ErrorMessage);
        var t1 = File.ReadAllText(manifestPath);
        Assert.Contains("# 名前コメント", t1);
        var v1 = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(v1.IsValid, string.Join(Environment.NewLine, v1.Errors));
        Assert.Equal("新しい名前", v1.Model!.Manifest.Name);
        Assert.Equal("元の名前", v1.Model.Manifest.Summary);

        // 2. 改行後に値がある明示タグ (name: !!str\n  123) と空タグスカラー (summary: !!str)
        File.WriteAllText(manifestPath, "schema_version: \"0.1\"\nname: !!str # タグコメント\n  123\nsummary: !!str\n");
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);
        var r2 = patcher.ApplyEdit(_root, new YamlEditRequest("bizspec.yaml", ["name"], "更新名", FileRevision.Read(manifestPath)));
        Assert.True(r2.Success, r2.ErrorMessage);
        var r3 = patcher.ApplyEdit(_root, new YamlEditRequest("bizspec.yaml", ["summary"], "追記概要", r2.NewVersion));
        Assert.True(r3.Success, r3.ErrorMessage);
        var t3 = File.ReadAllText(manifestPath);
        Assert.Contains("# タグコメント", t3);
        var v3 = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(v3.IsValid, string.Join(Environment.NewLine, v3.Errors));
        Assert.Equal("更新名", v3.Model!.Manifest.Name);
        Assert.Equal("追記概要", v3.Model.Manifest.Summary);

        // 3. 改行後にブロックスカラーがあるアンカー定義 (name: &a\n  |\n    old)
        File.WriteAllText(manifestPath, "schema_version: \"0.1\"\nname: &a\n  |\n    元の名前\nsummary: *a\n");
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);
        var r4 = patcher.ApplyEdit(_root, new YamlEditRequest("bizspec.yaml", ["name"], "変更後\n", FileRevision.Read(manifestPath)));
        Assert.True(r4.Success, r4.ErrorMessage);
        var v4 = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(v4.IsValid, string.Join(Environment.NewLine, v4.Errors));
        Assert.Equal("変更後\n", v4.Model!.Manifest.Name.Replace("\r\n", "\n"));
        Assert.Equal("元の名前\n", v4.Model.Manifest.Summary.Replace("\r\n", "\n"));

        // 4. 同名アンカー再定義 (shadowing) で無関係な前半のエイリアスを誤展開しないこと
        var actorsPath = Path.Combine(_root, "business", "actors.yaml");
        File.WriteAllText(actorsPath, """
            actors:
              - id: a1
                name: &n 名前1
                role: *n
              - id: a2
                name: &n 名前2
                role: *n
            """);
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);
        var r5 = patcher.ApplyEdit(_root, new YamlEditRequest("business/actors.yaml", ["actors", "id=a2", "name"], "変更2", FileRevision.Read(actorsPath)));
        Assert.True(r5.Success, r5.ErrorMessage);
        var actorsText = File.ReadAllText(actorsPath);
        Assert.Contains("name: &n 名前1", actorsText);
        Assert.Contains("role: *n", actorsText);
        var v5 = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(v5.IsValid, string.Join(Environment.NewLine, v5.Errors));
        Assert.Equal("名前1", v5.Model!.Actors[0].Name);
        Assert.Equal("名前1", v5.Model.Actors[0].Role);
        Assert.Equal("変更2", v5.Model.Actors[1].Name);
        Assert.Equal("名前2", v5.Model.Actors[1].Role);
    }

    [Fact]
    public void YamlTextPatcherHandlesBlockScalarTrailingBlankLinesAndSpaceOnlyLines()
    {
        var manifestPath = Path.Combine(_root, "bizspec.yaml");
        var patcher = new YamlTextPatcher();

        // 空行とコメントが続くブロックスカラーで末尾改行2つ以上を正確に往復しコメントも保持すること
        File.WriteAllText(manifestPath, "schema_version: \"0.1\"\nname: |+\n  元の名前\n\n# 保持コメント\nsummary: 概要\n");
        Assert.True(YamlModelValidator.LoadAndValidate(_root).IsValid);

        var r1 = patcher.ApplyEdit(_root, new YamlEditRequest("bizspec.yaml", ["name"], "新しい名前\n\n", FileRevision.Read(manifestPath)));
        Assert.True(r1.Success, r1.ErrorMessage);
        Assert.Contains("# 保持コメント", File.ReadAllText(manifestPath));
        var v1 = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(v1.IsValid, string.Join(Environment.NewLine, v1.Errors));
        Assert.Equal("新しい名前\n\n", v1.Model!.Manifest.Name.Replace("\r\n", "\n"));
        Assert.Equal("概要", v1.Model.Manifest.Summary);

        // 先頭行がスペースのみの複数行値も安全に往復できること
        var r2 = patcher.ApplyEdit(_root, new YamlEditRequest("bizspec.yaml", ["name"], "   \n2行目\n", r1.NewVersion));
        Assert.True(r2.Success, r2.ErrorMessage);
        var v2 = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(v2.IsValid, string.Join(Environment.NewLine, v2.Errors));
        Assert.Equal("   \n2行目\n", v2.Model!.Manifest.Name.Replace("\r\n", "\n"));
    }
}
