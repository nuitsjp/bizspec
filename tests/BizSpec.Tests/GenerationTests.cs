using BizSpec.Cli;
using BizSpec.Core.Generation;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class GenerationTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bizspec-gen-tests-" + Guid.NewGuid().ToString("N"));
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

    private static string FindRepoSpecDir()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        while (cur is not null)
        {
            var candidate = Path.Combine(cur.FullName, "spec", "bizspec.yaml");
            if (File.Exists(candidate)) return Path.Combine(cur.FullName, "spec");
            cur = cur.Parent;
        }
        throw new DirectoryNotFoundException("Repository spec/ directory not found.");
    }

    [Fact]
    public void Export_RepositorySpec_ProducesSingleSelfContainedHtmlWithAllViews()
    {
        var validation = new ModelValidator().LoadAndValidate(FindRepoSpecDir());
        Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Errors));

        var outFile = Path.Combine(CreateTempDir(), "spec.html");
        new SingleFileHtmlBuilder().ExportToFile(validation.Model!, outFile);

        Assert.True(File.Exists(outFile));
        var html = File.ReadAllText(outFile);

        // 全ルートが 1 ファイルに含まれる（トップ=1.ビジネス + オブジェクト/作業 + 2.システム + 2.1.システム1 + シナリオ専用画面）
        Assert.Contains("data-route=\"/\"", html);
        Assert.DoesNotContain("data-route=\"/business\"", html);
        Assert.Contains("data-route=\"/business/objects\"", html);
        Assert.Contains("data-route=\"/business/tasks\"", html);
        Assert.Contains("data-route=\"/business/use-cases/specification-agreement\"", html);
        Assert.Contains("data-route=\"/business/use-cases/specification-agreement/scenarios/happy-path\"", html);
        Assert.Contains("data-route=\"/systems\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/ui/bizspec-cli-viewer\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/use-cases/design-business-layer\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/use-cases/design-business-layer/scenarios/design-business-happy\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/use-cases/refine-system-layer\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/use-cases/refine-system-layer/scenarios/refine-system-happy\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/use-cases/share-docs\"", html);
        Assert.Contains("data-route=\"/systems/bizspec-tool/use-cases/share-docs/scenarios/share-docs-happy\"", html);
        Assert.Contains("1. ビジネス", html);
        Assert.Contains("2. システム", html);
        Assert.Contains("2.1. bizspec ツール", html);
        Assert.Contains("uc bizspec", html);
        Assert.Contains("ビジネスユースケース図", html);
        Assert.Contains("アクター一覧", html);
        Assert.Contains("class bizspec", html);
        Assert.Contains("ビジネスオブジェクト図（クラス図）", html);
        Assert.Contains("cd-tri", html);
        Assert.Contains("cd-dia-comp", html);

        // 図・操作UI・シナリオ専用ページの静的経路ハイライト・検索・詳細リンク印・自然な折り返し
        Assert.Contains("<svg ", html);
        Assert.Contains("data-action=\"fullscreen\"", html);
        Assert.Contains("data-action=\"zoom-in\"", html);
        Assert.Contains("data-diagram-status", html);
        Assert.Contains("is-highlighted", html);
        Assert.Contains("次のシナリオ →", html);
        Assert.Contains("data-nav-search", html);
        Assert.Contains("詳細 ↗", html);
        Assert.Contains("stm bizspec ライブUI・CLI", html);
        Assert.DoesNotContain(">ライブU<", html);
        Assert.DoesNotContain(">（ラ<", html);

        // 単一 HTML 全体で SVG marker id が重複していないこと
        var markerIds = System.Text.RegularExpressions.Regex.Matches(html, "<marker id=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.Equal(markerIds.Count, markerIds.Distinct(StringComparer.Ordinal).Count());

        // 配布モードでは開発用インライン編集属性・レイアウト編集属性を出さない & ADR-25 遵守
        Assert.DoesNotContain("data-edit-file=", html);
        Assert.DoesNotContain("data-edit-toggle", html);
        Assert.DoesNotContain("data-layout-toggle", html);
        Assert.DoesNotContain("data-node-id=", html);
        Assert.DoesNotContain("[start-design", html);
        Assert.DoesNotContain("path:", html);
    }

    [Fact]
    public void Export_BusinessOnlyModel_SkipsSystemLayerCleanly()
    {
        var modelDir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(modelDir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(modelDir, "business", "use-cases"));

        File.WriteAllText(Path.Combine(modelDir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: biz-only\n");
        File.WriteAllText(Path.Combine(modelDir, "business", "actors.yaml"), "actors:\n  - id: staff\n    name: 担当者\n    role: 作業する\n");
        File.WriteAllText(Path.Combine(modelDir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(modelDir, "business", "tasks", "work.yaml"), """
            id: work
            name: 確認作業
            kind: manual
            actor: staff
            summary: 確認する
            outcomes:
              - id: done
                name: 完了
                postconditions: ["確認済み"]
            """);
        File.WriteAllText(Path.Combine(modelDir, "business", "use-cases", "simple.yaml"), """
            id: simple
            name: 簡易業務
            summary: 業務概要
            trigger: 依頼を受けた
            nodes:
              - id: start
                kind: start
              - id: work
                kind: task
                task: work
              - id: done
                kind: end
                name: 完了
                postconditions: ["完了した"]
            transitions:
              - { id: t1, from: start, to: work }
              - { id: t2, from: work, outcome: done, to: done }
            scenarios:
              - id: s1
                name: 完了する
                purpose: 確認
                path: [t1, t2]
                steps: ["確認する"]
                expected: "完了"
            """);

        var validation = new ModelValidator().LoadAndValidate(modelDir);
        Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Errors));

        var outFile = Path.Combine(CreateTempDir(), "biz-only.html");
        new SingleFileHtmlBuilder().ExportToFile(validation.Model!, outFile);

        var html = File.ReadAllText(outFile);
        Assert.Contains("data-route=\"/\"", html);
        Assert.Contains("data-route=\"/business/use-cases/simple\"", html);
        Assert.DoesNotContain("data-route=\"/systems\"", html);
    }

    [Fact]
    public void Export_IsDeterministic_ByteIdenticalAcrossRuns()
    {
        var validation = new ModelValidator().LoadAndValidate(FindRepoSpecDir());
        Assert.True(validation.IsValid);

        var dir = CreateTempDir();
        var file1 = Path.Combine(dir, "a.html");
        var file2 = Path.Combine(dir, "b.html");
        var builder = new SingleFileHtmlBuilder();
        builder.ExportToFile(validation.Model!, file1);
        builder.ExportToFile(validation.Model!, file2);

        Assert.Equal(File.ReadAllBytes(file1), File.ReadAllBytes(file2));
    }

    [Fact]
    public void Cli_ValidateAndExport_ReturnExpectedExitCodes()
    {
        var specDir = FindRepoSpecDir();
        var outFile = Path.Combine(CreateTempDir(), "spec.html");

        var sw1 = new StringWriter();
        var err1 = new StringWriter();
        var code1 = CliApp.Run(["validate", specDir], sw1, err1);
        Assert.Equal(0, code1);
        Assert.Contains("構造検証合格", sw1.ToString());

        var sw2 = new StringWriter();
        var err2 = new StringWriter();
        var code2 = CliApp.Run(["export", specDir, "-o", outFile], sw2, err2);
        Assert.Equal(0, code2);
        Assert.True(File.Exists(outFile));

        var sw3 = new StringWriter();
        var err3 = new StringWriter();
        var code3 = CliApp.Run(["validate", Path.Combine(CreateTempDir(), "nonexistent")], sw3, err3);
        Assert.Equal(1, code3);
        Assert.Contains("ERROR", err3.ToString());
    }
}
