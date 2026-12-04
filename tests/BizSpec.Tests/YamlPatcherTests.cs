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
}
