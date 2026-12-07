using BizSpec.Core.Editing;

namespace BizSpec.Tests;

public sealed class YamlPatcherTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bizspec-patch-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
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
    public void PatchText_PreservesCommentsFormattingAndFlowStyle()
    {
        const string yaml = """
            # 先頭コメントを保持する
            id: sample
            name: 元の名前
            transitions:
              - { id: t1, from: start, to: end }
            scenarios:
              - id: s1
                name: シナリオ1
                steps:
                  - 最初の手順
                  - 二番目の手順
            """;

        var patcher = new YamlTextPatcher();
        var updated1 = patcher.PatchText(yaml, ["name"], "新しい名前", out var err1);
        Assert.Null(err1);
        Assert.NotNull(updated1);
        Assert.Contains("# 先頭コメントを保持する", updated1);
        Assert.Contains("- { id: t1, from: start, to: end }", updated1);
        Assert.Contains("name: 新しい名前", updated1);

        var updated2 = patcher.PatchText(updated1!, ["scenarios", "id=s1", "steps", "1"], "更新: コロン付き手順", out var err2);
        Assert.Null(err2);
        Assert.NotNull(updated2);
        Assert.Contains("# 先頭コメントを保持する", updated2);
        Assert.Contains("- { id: t1, from: start, to: end }", updated2);
        Assert.Contains("\"更新: コロン付き手順\"", updated2);
    }

    [Fact]
    public void PatchText_UpdatesActorAndSystemStepFieldsInSystemScenario()
    {
        const string yaml = """
            id: sample-uc
            scenarios:
              - id: s1
                steps:
                  - actor: 元のアクター操作
                    system: 元のシステム応答
            """;

        var patcher = new YamlTextPatcher();
        var updated1 = patcher.PatchText(yaml, ["scenarios", "id=s1", "steps", "0", "actor"], "新しいアクター操作", out var err1);
        Assert.Null(err1);
        Assert.NotNull(updated1);
        Assert.Contains("actor: 新しいアクター操作", updated1);
        Assert.Contains("system: 元のシステム応答", updated1);

        var updated2 = patcher.PatchText(updated1!, ["scenarios", "id=s1", "steps", "0", "system"], "新しいシステム応答", out var err2);
        Assert.Null(err2);
        Assert.NotNull(updated2);
        Assert.Contains("actor: 新しいアクター操作", updated2);
        Assert.Contains("system: 新しいシステム応答", updated2);
    }

    [Fact]
    public void ApplyEdit_RejectsPathTraversalOutsideModelRoot()
    {
        var root = CreateTempDir();
        var outside = Path.Combine(Directory.GetParent(root)!.FullName, "outside-" + Guid.NewGuid().ToString("N") + ".yaml");
        File.WriteAllText(outside, "name: secret\n");
        try
        {
            var patcher = new YamlTextPatcher();
            var res = patcher.ApplyEdit(root, new YamlEditRequest("../" + Path.GetFileName(outside), ["name"], "hacked"));
            Assert.False(res.Success);
            Assert.Contains("モデルディレクトリー外", res.ErrorMessage);
            Assert.Equal("name: secret\n", File.ReadAllText(outside));
        }
        finally
        {
            if (File.Exists(outside)) File.Delete(outside);
        }
    }

    [Fact]
    public void PatchText_InsertsMissingOptionalKeysInBlockAndFlowMappings()
    {
        const string blockYaml = """
            id: sample-uc
            name: 受注処理
            scenarios:
              - id: sc1
                name: 正常系
                path: [t1]
            """;

        var patcher = new YamlTextPatcher();
        var withSummary = patcher.PatchText(blockYaml, ["summary"], "新しく追記した概要", out var err1);
        Assert.Null(err1);
        Assert.NotNull(withSummary);
        Assert.Contains("summary: 新しく追記した概要", withSummary);

        var withExpected = patcher.PatchText(withSummary!, ["scenarios", "id=sc1", "expected"], "完了状態になる", out var err2);
        Assert.Null(err2);
        Assert.NotNull(withExpected);
        Assert.Contains("expected: 完了状態になる", withExpected);

        const string flowYaml = """
            screens:
              - { id: s1, name: 画面1 }
            """;
        var withDesc = patcher.PatchText(flowYaml, ["screens", "id=s1", "description"], "後から足した説明", out var err3);
        Assert.Null(err3);
        Assert.NotNull(withDesc);
        Assert.Contains("{ id: s1, name: 画面1, description: 後から足した説明 }", withDesc);
    }

    [Fact]
    public void PatchText_PreservesInlineCommentsOnLiteralAndFoldedBlockScalars()
    {
        const string yaml = """
            id: sample
            summary: | # 説明コメント
              元の概要1行目
              元の概要2行目
            description: >- # 折りたたみコメント
              元の説明文
            name: サンプル
            """;

        var patcher = new YamlTextPatcher();
        var updated1 = patcher.PatchText(yaml, ["summary"], "新しい概要", out var err1);
        Assert.Null(err1);
        Assert.NotNull(updated1);
        Assert.Contains("# 説明コメント", updated1);
        Assert.Contains("# 折りたたみコメント", updated1);
        Assert.Contains("新しい概要", updated1);

        var updated2 = patcher.PatchText(updated1!, ["description"], "更新後の説明文", out var err2);
        Assert.Null(err2);
        Assert.NotNull(updated2);
        Assert.Contains("# 説明コメント", updated2);
        Assert.Contains("# 折りたたみコメント", updated2);
        Assert.Contains("更新後の説明文", updated2);
    }

    [Fact]
    public void ClassDiagramLayoutPatcher_EscapesNewlineInEdgeLabelAndStaysParseable()
    {
        var root = CreateTempDir();
        var layoutDir = Path.Combine(root, "layouts");
        Directory.CreateDirectory(layoutDir);
        File.WriteAllText(Path.Combine(layoutDir, "class-diagram.yaml"), """
            views:
              all:
                nodes:
                  a: { x: 100, y: 100 }
                  b: { x: 400, y: 100 }
                edges:
                  - from: a
                    to: b
                    label: "first\nsecond"
            """);

        var patcher = new ClassDiagramLayoutPatcher();
        var res = patcher.ApplyUpdate(root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate> { ["a"] = new(150, 120) }, ExpectedVersion: FileRevision.Read(Path.Combine(layoutDir, "class-diagram.yaml"))));

        Assert.True(res.Success, res.ErrorMessage);
        var written = File.ReadAllText(Path.Combine(layoutDir, "class-diagram.yaml"));
        Assert.Contains("label: \"first\\nsecond\"", written);

        // 再読み込みしても壊れておらず、ラベルの改行値がそのまま復元されること
        var deserializer = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.UnderscoredNamingConvention.Instance)
            .Build();
        var reloaded = deserializer.Deserialize<BizSpec.Core.Models.ClassDiagramLayout>(written);
        Assert.Equal("first\nsecond", reloaded.Views["all"].Edges[0].Label);
        Assert.Equal(150, reloaded.Views["all"].Nodes["a"].X);
    }

    [Fact]
    public void ClassDiagramLayoutPatcher_PreservesNewlineAfterBlockScalarAndTypedTagOnAliasDetach()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-block-layout-" + Guid.NewGuid().ToString("N"));
        _tempDirs.Add(root);
        var layoutDir = Path.Combine(root, "layouts");
        Directory.CreateDirectory(layoutDir);
        var layoutPath = Path.Combine(layoutDir, "class-diagram.yaml");
        File.WriteAllText(layoutPath, """
            views:
              all:
                nodes:
                  a:
                    x: 100
                    y: 100
                  b:
                    x: 400
                    y: 100
                edges:
                  - &e1
                    from: a
                    to: b
                    hide: !!bool "false"
                    label: |
                      複数行ラベル
                    points: [[200, 100]]
                  - *e1
            """);

        var patcher = new ClassDiagramLayoutPatcher();
        var res = patcher.ApplyUpdate(root, new ClassDiagramLayoutUpdateRequest(
            "all",
            new Dictionary<string, NodeLayoutUpdate> { ["a"] = new(120, 100), ["b"] = new(420, 100) },
            ExpectedVersion: FileRevision.Read(layoutPath)));

        Assert.True(res.Success, res.ErrorMessage);
        var written = File.ReadAllText(layoutPath);
        var diags = BizSpec.Core.Loading.YamlSchemaValidator.Validate("layouts/class-diagram.yaml", written);
        Assert.Empty(diags);
    }

    [Fact]
    public void PatchText_EmptyTaggedScalarWithInlineComment_PreservesCommentAndValidYaml()
    {
        var yaml = "schema_version: \"0.1\"\nname: sample\nsummary: !!str # inline comment\n";
        var patcher = new YamlTextPatcher();
        var patched = patcher.PatchText(yaml, ["summary"], "追記概要", out var err);

        Assert.Null(err);
        Assert.NotNull(patched);
        Assert.Contains("summary: !!str 追記概要 # inline comment", patched);
    }
}
