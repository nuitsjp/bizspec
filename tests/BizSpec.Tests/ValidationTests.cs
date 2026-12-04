using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class ValidationTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bizspec-tests-" + Guid.NewGuid().ToString("N"));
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
    public void Validate_RepositorySpec_PassesWithFullRefinement()
    {
        var validator = new ModelValidator();
        var result = validator.LoadAndValidate(FindRepoSpecDir());

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.NotNull(result.Model);
        Assert.Equal("bizspec", result.Model!.Manifest.Name);
        Assert.Equal(2, result.Model.Actors.Count);
        Assert.Equal(36, result.Model.Objects.Count);
        Assert.Equal(4, result.Model.Tasks.Count);
        Assert.Single(result.Model.BusinessUseCases);
        Assert.Single(result.Model.Systems);
        Assert.Equal("bizspec-tool", result.Model.Systems[0].Id);
        Assert.Single(result.Model.UserInterfaces);
        Assert.Equal(3, result.Model.SystemUseCases.Count);
        Assert.Empty(result.Infos);
    }

    [Fact]
    public void Validate_SyntaxAndFilenameMismatch_ReportsErrors()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: broken\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - id: dev\n    name: 開発者\n    role: 書く\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        // ファイル名と id が不一致
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "wrong-name.yaml"), """
            id: actual-id
            name: 作業A
            kind: manual
            actor: dev
            summary: 概要
            outcomes:
              - id: done
                name: 完了
            """);
        // YAML 構文エラー
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "bad-yaml.yaml"), "id: [unclosed\n");

        var result = new ModelValidator().LoadAndValidate(dir);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.FilePath == "business/tasks/wrong-name.yaml" && e.Message.Contains("一致していません"));
        Assert.Contains(result.Errors, e => e.FilePath == "business/tasks/bad-yaml.yaml" && e.Message.Contains("構文"));
    }

    [Fact]
    public void Validate_StructuralErrors_ReportsAllRuleViolationsDeterministically()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "core-sys", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: test\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - id: sys\n    name: システム\n    role: 実行\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "systems", "core-sys", "system.yaml"), "id: core-sys\nname: コアシステム\nsummary: 概要\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "run.yaml"), """
            id: run
            name: 実行
            kind: service
            actor: sys
            summary: 実行する
            outcomes:
              - id: ok
                name: 成功
              - id: ng
                name: 失敗
            """);
        // ng 作業結果の遷移欠落 + 非連結 path
        File.WriteAllText(Path.Combine(dir, "business", "use-cases", "flow.yaml"), """
            id: flow
            name: フロー
            summary: 概要
            trigger: 開始
            nodes:
              - id: start
                kind: start
              - id: run
                kind: task
                task: run
              - id: done
                kind: end
                name: 完了
            transitions:
              - { id: t1, from: start, to: run }
              - { id: t2, from: run, outcome: ok, to: done }
            scenarios:
              - id: bad-path
                name: 不正経路
                purpose: 検証
                path: [t2, t1]
                steps: ["a"]
                expected: "b"
            """);
        // ng 終了節点が欠落したサービスユースケース
        File.WriteAllText(Path.Combine(dir, "systems", "core-sys", "use-cases", "run.yaml"), """
            id: run
            kind: service
            refines: run
            name: 実行
            summary: 概要
            trigger: 実行
            nodes:
              - id: start
                kind: start
              - id: step1
                kind: action
                name: 処理
                description: 説明する
              - id: end-ok
                kind: end
                outcome: ok
            transitions:
              - { id: t1, from: start, to: step1 }
              - { id: t2, from: step1, to: end-ok }
            scenarios:
              - id: s1
                name: 正常
                purpose: 確認
                outcome: ok
                path: [t1, t2]
                steps:
                  - system: 処理する
                expected: "完了"
            """);

        var validator = new ModelValidator();
        var r1 = validator.LoadAndValidate(dir);
        var r2 = validator.LoadAndValidate(dir);

        Assert.False(r1.IsValid);
        Assert.Contains(r1.Errors, e => e.Message.Contains("作業結果 'ng'") && e.Message.Contains("ちょうど 1 本"));
        Assert.Contains(r1.Errors, e => e.Message.Contains("連続していません"));
        Assert.Contains(r1.Errors, e => e.FilePath == "systems/core-sys/use-cases/run.yaml" && e.Message.Contains("作業結果 'ng'"));
        // 決定論的ソート順
        Assert.Equal(r1.Diagnostics.Select(d => d.ToString()), r2.Diagnostics.Select(d => d.ToString()));
    }

    [Fact]
    public void Validate_CrossSystemUiReference_ReportsError()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "sys-a", "ui"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "sys-b", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: multi\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - id: user\n    name: 利用者\n    role: 操作\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t1.yaml"), """
            id: t1
            name: 作業1
            kind: user
            actor: user
            summary: 概要
            outcomes:
              - id: done
                name: 完了
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "system.yaml"), "id: sys-a\nname: システムA\n");
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "ui", "ui-a.yaml"), """
            id: ui-a
            name: UI-A
            description: 説明
            initial_screen: s1
            screens:
              - { id: s1, name: 画面1, description: 説明 }
            transitions:
              - { id: tr1, from: s1, event: 操作, to: s1 }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "sys-b", "system.yaml"), "id: sys-b\nname: システムB\n");
        File.WriteAllText(Path.Combine(dir, "systems", "sys-b", "use-cases", "uc-b.yaml"), """
            id: uc-b
            kind: user
            refines: t1
            ui: ui-a
            name: UC-B
            summary: 概要
            trigger: 開始
            scope: [tr1]
            entry: tr1
            scenarios:
              - id: sc1
                name: 正常
                purpose: 確認
                outcome: done
                path: [tr1]
                steps:
                  - actor: 操作する
                    system: 画面を更新する
                expected: "完了"
            """);

        var result = new ModelValidator().LoadAndValidate(dir);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.FilePath == "systems/sys-b/use-cases/uc-b.yaml" && e.Message.Contains("別システム 'sys-a'"));
    }

    [Fact]
    public void Validate_ObjectCyclicInheritanceAndInvalidRelation_ReportsErrors()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business"));
        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: cycle\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
            objects:
              - id: a
                name: A
                extends: b
                relations:
                  - to: missing-obj
                    kind: composition
              - id: b
                name: B
                extends: a
            """);

        var result = new ModelValidator().LoadAndValidate(dir);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("循環しています"));
        Assert.Contains(result.Errors, e => e.Message.Contains("未定義のビジネスオブジェクト 'missing-obj'"));
    }

    [Fact]
    public void Validate_SystemScenarioEmptyStep_ReportsError()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "sys-a", "ui"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "sys-a", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: empty-step\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - id: user\n    name: 利用者\n    role: 操作\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t1.yaml"), """
            id: t1
            name: 作業1
            kind: user
            actor: user
            summary: 概要
            outcomes:
              - id: done
                name: 完了
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "system.yaml"), "id: sys-a\nname: システムA\n");
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "ui", "ui-a.yaml"), """
            id: ui-a
            name: UI-A
            description: 説明
            initial_screen: s1
            screens:
              - { id: s1, name: 画面1, description: 説明 }
            transitions:
              - { id: tr1, from: s1, event: 操作, to: s1 }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "use-cases", "uc-a.yaml"), """
            id: uc-a
            kind: user
            refines: t1
            ui: ui-a
            name: UC-A
            summary: 概要
            trigger: 開始
            scope: [tr1]
            entry: tr1
            scenarios:
              - id: sc1
                name: 空ステップあり
                purpose: 確認
                outcome: done
                path: [tr1]
                steps:
                  - actor: ""
                    system: ""
                expected: "完了"
            """);

        var result = new ModelValidator().LoadAndValidate(dir);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.FilePath == "systems/sys-a/use-cases/uc-a.yaml" && e.Message.Contains("actor と system が両方空"));
    }

    [Fact]
    public void Validate_UiCommonInternalTransition_ValidatesContinuityAndRejectsInvalidWildcardTo()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "sys-a", "ui"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "sys-a", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: common-tr\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - id: user\n    name: 利用者\n    role: 操作\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t1.yaml"), """
            id: t1
            name: 作業1
            kind: user
            actor: user
            summary: 概要
            outcomes:
              - id: done
                name: 完了
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "system.yaml"), "id: sys-a\nname: システムA\n");
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "ui", "ui-a.yaml"), """
            id: ui-a
            name: UI-A
            description: 説明
            initial_screen: s1
            screens:
              - { id: s1, name: 画面1, description: 説明 }
              - { id: s2, name: 画面2, description: 説明 }
            transitions:
              - { id: tr-common, from: "*", event: 共通操作, to: "*" }
              - { id: tr-move, from: s1, event: 移動, to: s2 }
              - { id: tr-bad, from: s1, event: 不正, to: "*" }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "sys-a", "use-cases", "uc-a.yaml"), """
            id: uc-a
            kind: user
            refines: t1
            ui: ui-a
            name: UC-A
            summary: 概要
            trigger: 開始
            scope: [tr-common, tr-move]
            entry: tr-common
            scenarios:
              - id: sc1
                name: 共通操作経由
                purpose: 確認
                outcome: done
                path: [tr-common, tr-move, tr-common]
                steps:
                  - actor: 操作する
                    system: 応答する
                expected: "完了"
            """);

        var result = new ModelValidator().LoadAndValidate(dir);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.FilePath == "systems/sys-a/ui/ui-a.yaml" && e.Message.Contains("遷移先画面 '*'"));
        Assert.DoesNotContain(result.Errors, e => e.Message.Contains("連続していません"));
    }

    [Fact]
    public void Coverage_RepositorySpec_ReachesFullTransitionAndPairCoverageWithExclusions()
    {
        var result = new ModelValidator().LoadAndValidate(FindRepoSpecDir());
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var model = result.Model!;

        var buc = model.BusinessUseCases.Single(b => b.Id == "specification-agreement");
        var bucCov = CoverageEvaluator.EvaluateBusinessUseCase(model, buc);
        Assert.Equal(10, bucCov.TotalTransitions);
        Assert.Equal(10, bucCov.CoveredTransitions);
        Assert.Equal(13, bucCov.CoveredPairs);
        Assert.Equal(3, bucCov.ExcludedPairs);
        Assert.Equal(0, bucCov.UncoveredPairs);

        var sys = model.Systems.Single(s => s.Id == "bizspec-tool");
        foreach (var suc in sys.SystemUseCases)
        {
            var cov = CoverageEvaluator.EvaluateSystemUseCase(model, sys, suc);
            Assert.Equal(cov.TotalTransitions, cov.CoveredTransitions);
            Assert.Equal(0, cov.UncoveredPairs);
            Assert.Equal(cov.TotalOutcomes, cov.CoveredOutcomes);
        }

        var cross = CoverageEvaluator.EvaluateBusinessCrossCoverage(model);
        Assert.True(cross.TotalDefUse > 0);
        Assert.Equal(cross.TotalDefUse, cross.CoveredDefUse);
        Assert.True(cross.TotalStates > 0);
        Assert.True(cross.CoveredStates > 0);
    }

    [Fact]
    public void Validate_ExcludedPairs_RejectsMissingReasonAndDisconnectedPair()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: ex-pair\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - id: u\n    name: U\n    role: R\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t1.yaml"), """
            id: t1
            name: T1
            kind: manual
            actor: u
            summary: S
            outcomes:
              - { id: ok, name: OK }
            """);
        File.WriteAllText(Path.Combine(dir, "business", "use-cases", "b1.yaml"), """
            id: b1
            name: B1
            summary: S
            trigger: T
            nodes:
              - { id: s, kind: start }
              - { id: t1, kind: task, task: t1 }
              - { id: e, kind: end, name: E }
            transitions:
              - { id: tr1, from: s, to: t1 }
              - { id: tr2, from: t1, outcome: ok, to: e }
            excluded_pairs:
              - { first: tr1, second: tr2, reason: "" }
              - { first: tr2, second: tr1, reason: "非連続" }
            scenarios: []
            """);

        var result = new ModelValidator().LoadAndValidate(dir);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("reason（除外理由）が必要"));
        Assert.Contains(result.Errors, e => e.Message.Contains("連続する遷移ではありません"));
    }
}
