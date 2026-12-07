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
        var model = Assert.IsType<BizSpec.Core.Models.BizSpecModel>(result.Model);
        Assert.Equal("bizspec", model.Manifest.Name);
        Assert.NotEmpty(model.Actors);
        Assert.NotEmpty(model.Objects);
        Assert.NotEmpty(model.Tasks);
        Assert.NotEmpty(model.BusinessUseCases);
        Assert.NotEmpty(model.Systems);
        Assert.NotEmpty(model.UserInterfaces);
        Assert.NotEmpty(model.SystemUseCases);

        // 全ユーザー作業・サービス作業が 1 対 1 でシステムユースケースに詳細化されていること
        var refinableTasks = model.Tasks
            .Where(t => t.Kind is "user" or "service")
            .Select(t => t.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        var refinedTasks = model.SystemUseCases
            .Select(s => s.Refines)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(refinableTasks, refinedTasks);
        // 自己記述モデルでは警告も情報も 0 件に収束していること（ADR-60）
        Assert.Empty(result.Warnings);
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
        Assert.Contains(result.Errors, e => e.FilePath == "systems/sys-a/use-cases/uc-a.yaml" && e.Element == "/scenarios/0/steps/0");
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

        var valid = new ModelValidator().LoadAndValidate(dir);
        Assert.True(valid.IsValid, string.Join(Environment.NewLine, valid.Errors));

        // from != "*" なのに to: "*" を指定した遷移はスキーマで拒否されること
        var uiPath = Path.Combine(dir, "systems", "sys-a", "ui", "ui-a.yaml");
        File.AppendAllText(uiPath, "\n  - { id: tr-bad, from: s1, event: 不正, to: \"*\" }\n");
        var invalid = new ModelValidator().LoadAndValidate(dir);
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Errors, e => e.FilePath == "systems/sys-a/ui/ui-a.yaml" && e.Element == "/transitions/2/from");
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
              - { first: tr1, second: tr2, reason: "対象外の理由" }
              - { first: tr2, second: tr1, reason: "非連続" }
            scenarios: []
            """);

        var result = new ModelValidator().LoadAndValidate(dir);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("連続する遷移ではありません"));
        var file = Path.Combine(dir, "business", "use-cases", "b1.yaml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("対象外の理由", ""));
        var invalidShape = new ModelValidator().LoadAndValidate(dir);
        Assert.Contains(invalidShape.Errors, e => e.Element == "/excluded_pairs/0/reason");
    }

    [Fact]
    public void Validate_ParallelForkJoin_RequiresBothBranchesAndCountsCausalPairs()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: orders\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - { id: staff, name: 担当者, role: 受注処理 }\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "check-stock.yaml"), """
            id: check-stock
            name: 在庫確認
            kind: manual
            actor: staff
            summary: 在庫を確認する
            outcomes:
              - { id: ok, name: 確認完了 }
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "check-credit.yaml"), """
            id: check-credit
            name: 与信確認
            kind: manual
            actor: staff
            summary: 与信を確認する
            outcomes:
              - { id: ok, name: 確認完了 }
            """);

        // 1. 片枝だけで join を抜けるシナリオはエラーになること
        var bucPath = Path.Combine(dir, "business", "use-cases", "fulfill-order.yaml");
        File.WriteAllText(bucPath, """
            id: fulfill-order
            name: 受注処理
            summary: 在庫確認と与信確認を並行実行する
            trigger: 注文を受けた
            nodes:
              - { id: start, kind: start }
              - { id: fork, kind: fork }
              - { id: stock, kind: task, task: check-stock }
              - { id: credit, kind: task, task: check-credit }
              - { id: join, kind: join }
              - { id: done, kind: end, name: 受注完了 }
            transitions:
              - { id: tr-start, from: start, to: fork }
              - { id: tr-to-stock, from: fork, to: stock }
              - { id: tr-stock-done, from: stock, outcome: ok, to: join }
              - { id: tr-to-credit, from: fork, to: credit }
              - { id: tr-credit-done, from: credit, outcome: ok, to: join }
              - { id: tr-finish, from: join, to: done }
            scenarios:
              - id: only-stock
                name: 在庫のみ
                purpose: 不正ケース
                path: [tr-start, tr-to-stock, tr-stock-done, tr-finish]
                steps: ["在庫のみ確認"]
                expected: "完了"
            """);

        var badRes = new ModelValidator().LoadAndValidate(dir);
        Assert.False(badRes.IsValid);
        Assert.Contains(badRes.Errors, e => e.Message.Contains("並行合流 'join'") && e.Message.Contains("tr-credit-done"));

        // 2. 両枝を 1 シナリオで実行すると合格し、遷移 6/6・連続2遷移 6/6（因果ペア）になること
        File.WriteAllText(bucPath, """
            id: fulfill-order
            name: 受注処理
            summary: 在庫確認と与信確認を並行実行する
            trigger: 注文を受けた
            nodes:
              - { id: start, kind: start }
              - { id: fork, kind: fork }
              - { id: stock, kind: task, task: check-stock }
              - { id: credit, kind: task, task: check-credit }
              - { id: join, kind: join }
              - { id: done, kind: end, name: 受注完了 }
            transitions:
              - { id: tr-start, from: start, to: fork }
              - { id: tr-to-stock, from: fork, to: stock }
              - { id: tr-stock-done, from: stock, outcome: ok, to: join }
              - { id: tr-to-credit, from: fork, to: credit }
              - { id: tr-credit-done, from: credit, outcome: ok, to: join }
              - { id: tr-finish, from: join, to: done }
            scenarios:
              - id: parallel-sequential
                name: 両枝実行（順次）
                purpose: 在庫確認と与信確認の両方完了後に終了する
                path: [tr-start, tr-to-stock, tr-stock-done, tr-to-credit, tr-credit-done, tr-finish]
                steps: ["在庫確認と与信確認を並行実行して合流後に終了する"]
                expected: "受注完了"
              - id: parallel-interleaved
                name: 両枝実行（交互）
                purpose: 交互に進めても合流できることを確認する
                path: [tr-start, tr-to-stock, tr-to-credit, tr-credit-done, tr-stock-done, tr-finish]
                steps: ["在庫と与信を交互に進める"]
                expected: "受注完了"
            """);

        var goodRes = new ModelValidator().LoadAndValidate(dir);
        Assert.True(goodRes.IsValid, string.Join(Environment.NewLine, goodRes.Errors));
        var cov = CoverageEvaluator.EvaluateBusinessUseCase(goodRes.Model!, goodRes.Model!.BusinessUseCases[0]);
        Assert.Equal(6, cov.TotalTransitions);
        Assert.Equal(6, cov.CoveredTransitions);
        Assert.Equal(6, cov.EffectiveTotalPairs);
        Assert.Equal(6, cov.CoveredPairs);
        Assert.Equal(0, cov.UncoveredPairs);
    }

    [Fact]
    public void Validate_CorruptedLayoutYaml_ReportsWarningWithoutBlockingLogicalModel()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business"));
        Directory.CreateDirectory(Path.Combine(dir, "layouts"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: layout-warn\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects:\n  - { id: order, name: 注文 }\n");
        File.WriteAllText(Path.Combine(dir, "layouts", "class-diagram.yaml"), "views:\n  all:\n    edges:\n      - label: \"broken\nunclosed\n");

        var res = new ModelValidator().LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));
        Assert.NotNull(res.Model);
        Assert.Null(res.Model!.ClassDiagramLayout);
        Assert.NotEmpty(res.Warnings);
        Assert.Contains(res.Warnings, w => w.FilePath == "layouts/class-diagram.yaml");
    }

    [Fact]
    public void Coverage_SharedUiTransitions_DeduplicatedAcrossSystemUseCases()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "order-sys", "ui"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "order-sys", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: shared-ui\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - { id: user, name: 担当者, role: 操作 }\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "task-a.yaml"), """
            id: task-a
            name: 作業A
            kind: user
            actor: user
            outcomes:
              - { id: done, name: 完了 }
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "task-b.yaml"), """
            id: task-b
            name: 作業B
            kind: user
            actor: user
            outcomes:
              - { id: done, name: 完了 }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "order-sys", "system.yaml"), "id: order-sys\nname: 受注システム\n");
        File.WriteAllText(Path.Combine(dir, "systems", "order-sys", "ui", "console.yaml"), """
            id: console
            name: 受注画面
            initial_screen: list
            screens:
              - { id: list, name: 一覧 }
              - { id: edit, name: 編集 }
            transitions:
              - { id: tr-open, from: list, event: 開く, to: edit }
              - { id: tr-save, from: edit, event: 保存, to: list }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "order-sys", "use-cases", "uc-a.yaml"), """
            id: uc-a
            kind: user
            refines: task-a
            ui: console
            name: ユースケースA
            scope: [tr-open, tr-save]
            entry: tr-open
            scenarios:
              - id: sc-a
                name: 確認済み
                outcome: done
                path: [tr-open, tr-save]
                steps:
                  - { actor: 開いて保存する, system: 一覧へ戻る }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "order-sys", "use-cases", "uc-b.yaml"), """
            id: uc-b
            kind: user
            refines: task-b
            ui: console
            name: ユースケースB
            scope: [tr-open, tr-save]
            entry: tr-open
            scenarios: []
            """);

        var res = new ModelValidator().LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));

        var summary = CoverageEvaluator.EvaluateProductCoverage(res.Model!);
        Assert.Equal(2, summary.TotalTransitions);
        Assert.Equal(2, summary.CoveredTransitions);
    }

    [Fact]
    public void DefUseCoverage_DetectsCrossBucPairsAndRespectsParallelCausality()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: defuse-test\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - { id: staff, name: 担当者 }\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
            objects:
              - { id: master, name: マスター }
              - { id: order, name: 受注 }
            """);
        // マスターメンテ側（update のみ）と業務利用側（read のみ）を別 BUC に分離（ADR-17 検知対象）
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "edit-master.yaml"), """
            id: edit-master
            name: マスター更新
            kind: manual
            actor: staff
            objects: [{ object: master, access: [update] }]
            outcomes: [{ id: done, name: 完了 }]
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "use-master.yaml"), """
            id: use-master
            name: マスター参照
            kind: manual
            actor: staff
            objects: [{ object: master, access: [read] }]
            outcomes: [{ id: done, name: 完了 }]
            """);
        // 並行枝に配置される order の write / read タスク（因果関係なし）
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "write-order.yaml"), """
            id: write-order
            name: 受注書込
            kind: manual
            actor: staff
            objects: [{ object: order, access: [update] }]
            outcomes: [{ id: done, name: 完了 }]
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "read-order.yaml"), """
            id: read-order
            name: 受注読取
            kind: manual
            actor: staff
            objects: [{ object: order, access: [read] }]
            outcomes: [{ id: done, name: 完了 }]
            """);
        File.WriteAllText(Path.Combine(dir, "business", "use-cases", "maint.yaml"), """
            id: maint
            name: マスターメンテ
            nodes:
              - { id: s, kind: start }
              - { id: t, kind: task, task: edit-master }
              - { id: e, kind: end, name: 終了 }
            transitions:
              - { id: go, from: s, to: t }
              - { id: fin, from: t, outcome: done, to: e }
            scenarios:
              - { id: sc1, name: 正常系, path: [go, fin] }
            """);
        File.WriteAllText(Path.Combine(dir, "business", "use-cases", "parallel-order.yaml"), """
            id: parallel-order
            name: 並行受注処理
            nodes:
              - { id: s, kind: start }
              - { id: fk, kind: fork }
              - { id: tw, kind: task, task: write-order }
              - { id: tr, kind: task, task: read-order }
              - { id: jn, kind: join }
              - { id: mu, kind: task, task: use-master }
              - { id: e, kind: end, name: 終了 }
            transitions:
              - { id: t-s, from: s, to: fk }
              - { id: t-w, from: fk, to: tw }
              - { id: t-r, from: fk, to: tr }
              - { id: t-wj, from: tw, outcome: done, to: jn }
              - { id: t-rj, from: tr, outcome: done, to: jn }
              - { id: t-jm, from: jn, to: mu }
              - { id: t-me, from: mu, outcome: done, to: e }
            scenarios:
              - { id: sc-par, name: 正常系, path: [t-s, t-w, t-wj, t-r, t-rj, t-jm, t-me] }
            """);

        var res = new ModelValidator().LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));

        var cross = CoverageEvaluator.EvaluateBusinessCrossCoverage(res.Model!);
        // 1. 別 BUC に分かれた (master: edit-master -> use-master) が未確認として検出されること
        var masterPair = Assert.Single(cross.DefUsePairs, p => p.ObjectId == "master");
        Assert.False(masterPair.Covered);
        Assert.Equal("edit-master", masterPair.WriterTaskId);
        Assert.Equal("use-master", masterPair.ReaderTaskId);

        // 2. 並行枝の (order: write-order -> read-order) は記述順で前にあっても因果関係がないため未確認のままになること
        var orderPair = Assert.Single(cross.DefUsePairs, p => p.ObjectId == "order");
        Assert.False(orderPair.Covered);
    }

    [Fact]
    public void Validate_ServiceNodeArityAndImplicitBranchAreRejected()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "core", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: arity\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: [{ id: sys, name: System }]\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "run.yaml"), """
            id: run
            name: 実行
            kind: service
            actor: sys
            outcomes: [{ id: ok, name: 成功 }, { id: ng, name: 失敗 }]
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "core", "system.yaml"), "id: core\nname: Core\n");
        // action から 2 本分岐（decision なしの暗黙分岐）＋ merge 入力 1 本
        File.WriteAllText(Path.Combine(dir, "systems", "core", "use-cases", "run.yaml"), """
            id: run
            kind: service
            refines: run
            name: 実行処理
            nodes:
              - { id: s, kind: start }
              - { id: a1, kind: action, name: 処理1, description: 実行する }
              - { id: m1, kind: merge }
              - { id: e1, kind: end, outcome: ok }
              - { id: e2, kind: end, outcome: ng }
            transitions:
              - { id: t1, from: s, to: a1 }
              - { id: t2, from: a1, to: m1 }
              - { id: t3, from: a1, to: e2 }
              - { id: t4, from: m1, to: e1 }
            """);

        var res = new ModelValidator().LoadAndValidate(dir);
        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.Element == "node:a1" && e.Message.Contains("ちょうど 1 本"));
        Assert.Contains(res.Errors, e => e.Element == "node:m1" && e.Message.Contains("2 本以上"));
    }

    [Fact]
    public void CliApp_HandlesHelpUnknownOptionsAndInvalidExportGracefully()
    {
        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        Assert.Equal(0, BizSpec.Cli.CliApp.Run(["validate", "--help"], out1, err1));
        Assert.Contains("bizspec validate", out1.ToString());

        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        Assert.Equal(0, BizSpec.Cli.CliApp.Run(["export", "--help"], out2, err2));
        Assert.Equal(0, BizSpec.Cli.CliApp.Run(["serve", "--help"], out2, err2));

        using var out3 = new StringWriter();
        using var err3 = new StringWriter();
        Assert.Equal(2, BizSpec.Cli.CliApp.Run(["validate", "--unknown"], out3, err3));
        Assert.Equal(2, BizSpec.Cli.CliApp.Run(["export", "spec", "-o", ""], out3, err3));
        Assert.Equal(2, BizSpec.Cli.CliApp.Run(["serve", "spec", "--port", "99999"], out3, err3));
        Assert.Equal(2, BizSpec.Cli.CliApp.Run(["unknown-cmd"], out3, err3));

        // 存在しないモデルディレクトリーへの export はクラッシュせず終了コード 1
        using var out4 = new StringWriter();
        using var err4 = new StringWriter();
        Assert.Equal(1, BizSpec.Cli.CliApp.Run(["export", Path.Combine(Path.GetTempPath(), "no-such-dir-" + Guid.NewGuid().ToString("N"))], out4, err4));
    }

    [Fact]
    public void Validate_StaleExcludedPair_ReportsInfoWithoutFailingValidation()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "app", "ui"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "app", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: stale-ex\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: [{ id: u, name: User }]\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t-user.yaml"), """
            id: t-user
            name: User task
            kind: user
            actor: u
            outcomes: [{ id: done, name: Done }]
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t-svc.yaml"), """
            id: t-svc
            name: Service task
            kind: service
            actor: u
            outcomes: [{ id: done, name: Done }]
            """);
        File.WriteAllText(Path.Combine(dir, "business", "use-cases", "flow.yaml"), """
            id: flow
            name: Flow
            nodes:
              - { id: s, kind: start }
              - { id: tu, kind: task, task: t-user }
              - { id: ts, kind: task, task: t-svc }
              - { id: e, kind: end, name: End }
            transitions:
              - { id: b1, from: s, to: tu }
              - { id: b2, from: tu, outcome: done, to: ts }
              - { id: b3, from: ts, outcome: done, to: e }
            excluded_pairs:
              - { first: b1, second: b2, reason: 旧除外理由 }
            scenarios:
              - id: sc1
                name: Happy
                path: [b1, b2, b3]
                steps: ["a"]
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "app", "system.yaml"), "id: app\nname: App\n");
        File.WriteAllText(Path.Combine(dir, "systems", "app", "ui", "main.yaml"), """
            id: main
            name: Main UI
            initial_screen: s1
            screens:
              - { id: s1, name: S1 }
              - { id: s2, name: S2 }
              - { id: s3, name: S3 }
            transitions:
              - { id: u1, from: s1, event: Next, to: s2 }
              - { id: u2, from: s2, event: Finish, to: s3 }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "app", "use-cases", "t-user.yaml"), """
            id: t-user
            kind: user
            refines: t-user
            ui: main
            name: User UC
            scope: [u1, u2]
            entry: u1
            excluded_pairs:
              - { first: u1, second: u2, reason: 旧除外理由 }
            scenarios:
              - id: us1
                name: User happy
                outcome: done
                path: [u1, u2]
                steps: [{ actor: click, system: show }]
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "app", "use-cases", "t-svc.yaml"), """
            id: t-svc
            kind: service
            refines: t-svc
            name: Service UC
            nodes:
              - { id: s, kind: start }
              - { id: a1, kind: action, name: Do, description: Desc }
              - { id: e, kind: end, outcome: done }
            transitions:
              - { id: s1, from: s, to: a1 }
              - { id: s2, from: a1, to: e }
            excluded_pairs:
              - { first: s1, second: s2, reason: 旧除外理由 }
            scenarios:
              - id: ss1
                name: Service happy
                outcome: done
                path: [s1, s2]
                steps: [{ system: run }]
            """);

        var res = new ModelValidator().LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));
        Assert.Contains(res.Warnings, d => d.FilePath == "business/use-cases/flow.yaml"
            && d.Message.Contains("b1 -> b2")
            && d.Message.Contains("削除できます")
            && d.TargetRoute == "/business/use-cases/flow"
            && d.TargetAnchor == "sec-coverage");
        Assert.Contains(res.Warnings, d => d.FilePath == "systems/app/use-cases/t-user.yaml"
            && d.Message.Contains("u1 -> u2")
            && d.Message.Contains("削除できます")
            && d.TargetRoute == "/systems/app/use-cases/t-user"
            && d.TargetAnchor == "sec-coverage");
        Assert.Contains(res.Warnings, d => d.FilePath == "systems/app/use-cases/t-svc.yaml"
            && d.Message.Contains("s1 -> s2")
            && d.Message.Contains("削除できます")
            && d.TargetRoute == "/systems/app/use-cases/t-svc"
            && d.TargetAnchor == "sec-coverage");
    }

    [Fact]
    public void Validate_DirectModelCall_ChecksRequiredEmptyFields()
    {
        var model = new BizSpec.Core.Models.BizSpecModel
        {
            Manifest = new BizSpec.Core.Models.Manifest { SchemaVersion = "", Name = "" },
            Actors = [new BizSpec.Core.Models.Actor { Id = "a1", Name = "" }],
            Objects =
            [
                new BizSpec.Core.Models.BusinessObject
                {
                    Id = "o1",
                    Name = "",
                    StateAxes = [new BizSpec.Core.Models.StateAxis { Id = "ax1", Name = "", States = [] }],
                },
            ],
            Tasks = [],
            BusinessUseCases = [],
            Systems =
            [
                new BizSpec.Core.Models.SystemDefinition
                {
                    Id = "sys1",
                    Name = "",
                    UserInterfaces =
                    [
                        new BizSpec.Core.Models.UserInterface
                        {
                            Id = "ui1",
                            Name = "",
                            InitialScreen = "s1",
                            Screens = [new BizSpec.Core.Models.Screen { Id = "s1", Name = "" }],
                            Transitions = [new BizSpec.Core.Models.ScreenTransition { Id = "tr1", From = "s1", To = "s1", Event = "" }],
                        },
                    ],
                },
            ],
        };

        var res = new ModelValidator().Validate(model);
        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.Element == "schema_version");
        Assert.Contains(res.Errors, e => e.Element == "name");
        Assert.Contains(res.Errors, e => e.Element == "actor:a1");
        Assert.Contains(res.Errors, e => e.Element == "object:o1");
        Assert.Contains(res.Errors, e => e.Element == "object:o1.ax1" && e.Message.Contains("1 件以上"));
        Assert.Contains(res.Errors, e => e.Element == "screen:s1");
        Assert.Contains(res.Errors, e => e.Element == "transition:tr1" && e.Message.Contains("event"));
    }

    [Fact]
    public void Validate_GraphReachabilityStartArityStateIntegrityAndLayoutWarnings()
    {
        var model = new BizSpec.Core.Models.BizSpecModel
        {
            Manifest = new() { SchemaVersion = "0.1", Name = "EdgeCases", SourceFile = "bizspec.yaml" },
            Actors = [new() { Id = "a1", Name = "担当", SourceFile = "business/actors.yaml" }],
            Objects =
            [
                new()
                {
                    Id = "o1",
                    Name = "申請",
                    Group = "本体",
                    SourceFile = "business/objects.yaml",
                    StateAxes =
                    [
                        new()
                        {
                            Id = "st",
                            Name = "状態",
                            InitialState = "missing-init",
                            States = [new() { Id = "open", Name = "受付" }, new() { Id = "done", Name = "完了" }],
                        },
                    ],
                },
            ],
            Tasks =
            [
                new()
                {
                    Id = "t1",
                    Name = "参照作業",
                    Kind = "manual",
                    Actor = "a1",
                    SourceFile = "business/tasks/t1.yaml",
                    Objects =
                    [
                        new()
                        {
                            Object = "o1",
                            Access = ["read"],
                            PreconditionStates =
                            [
                                new() { Axis = "st", State = "open" },
                                new() { Axis = "st", State = "done" },
                            ],
                        },
                    ],
                    Outcomes =
                    [
                        new()
                        {
                            Id = "ok",
                            Name = "完了",
                            StateChanges =
                            [
                                new() { Object = "o1", Axis = "st", State = "open" },
                                new() { Object = "o1", Axis = "st", State = "done" },
                            ],
                        },
                    ],
                },
                new()
                {
                    Id = "t2",
                    Name = "孤立作業",
                    Kind = "manual",
                    Actor = "a1",
                    SourceFile = "business/tasks/t2.yaml",
                    Outcomes = [new() { Id = "ok", Name = "完了" }],
                },
            ],
            BusinessUseCases =
            [
                new()
                {
                    Id = "buc1",
                    Name = "異常フロー",
                    SourceFile = "business/use-cases/buc1.yaml",
                    Nodes =
                    [
                        new() { Id = "s1", Kind = "start" },
                        new() { Id = "s2", Kind = "start" },
                        new() { Id = "n1", Kind = "task", Task = "t1" },
                        new() { Id = "e1", Kind = "end", Name = "終了" },
                    ],
                    Transitions =
                    [
                        new() { Id = "tr1", From = "s1", To = "n1" },
                        new() { Id = "tr2", From = "s1", To = "e1" },
                        new() { Id = "tr3", From = "n1", To = "e1", Outcome = "ok" },
                    ],
                },
                new()
                {
                    Id = "buc2",
                    Name = "孤立ループ",
                    SourceFile = "business/use-cases/buc2.yaml",
                    Nodes =
                    [
                        new() { Id = "s", Kind = "start" },
                        new() { Id = "n2", Kind = "task", Task = "t2" },
                        new() { Id = "e", Kind = "end", Name = "終了" },
                    ],
                    Transitions =
                    [
                        new() { Id = "tr1", From = "s", To = "e" },
                        new() { Id = "tr2", From = "n2", To = "n2", Outcome = "ok" },
                    ],
                },
            ],
            Systems = [],
            ClassDiagramLayout = new()
            {
                Views = new(StringComparer.Ordinal)
                {
                    ["group:存在しないグループ"] = new()
                    {
                        Nodes = new(StringComparer.Ordinal) { ["ghost-obj"] = new() { X = 10, Y = 10 } },
                    },
                },
            },
        };

        var res = new ModelValidator().Validate(model);
        Assert.False(res.IsValid);
        Assert.Contains(res.Errors, e => e.Element == "object:o1.st.initial_state");
        Assert.Contains(res.Errors, e => e.Element == "objects:o1.precondition_states" && e.Message.Contains("重複"));
        Assert.Contains(res.Errors, e => e.Element == "outcomes:ok.state_changes" && e.Message.Contains("重複"));
        Assert.Contains(res.Errors, e => e.Element == "outcomes:ok.state_changes" && e.Message.Contains("create または update"));
        Assert.Contains(res.Errors, e => e.FilePath == "business/use-cases/buc1.yaml" && e.Message.Contains("1 つだけ"));
        Assert.Contains(res.Errors, e => e.FilePath == "business/use-cases/buc1.yaml" && e.Element == "node:s1" && e.Message.Contains("ちょうど 1 本"));
        Assert.Contains(res.Errors, e => e.FilePath == "business/use-cases/buc2.yaml" && e.Element == "node:n2" && e.Message.Contains("到達できません"));
        Assert.Contains(res.Warnings, w => w.FilePath == "layouts/class-diagram.yaml" && w.Message.Contains("存在しないグループ"));
        Assert.Contains(res.Warnings, w => w.FilePath == "layouts/class-diagram.yaml" && w.Message.Contains("ghost-obj"));
    }

    [Fact]
    public void Load_UppercaseYamlExtension_ReportsExplicitNamingError()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: ext-case\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: [{ id: a1, name: 担当 }]\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t1.YAML"), "id: t1\nname: 作業\nkind: manual\nactor: a1\noutcomes: [{ id: ok, name: 完了 }]\n");

        var res = new ModelValidator().LoadAndValidate(dir);
        if (OperatingSystem.IsWindows())
        {
            Assert.False(res.IsValid);
            Assert.Contains(res.Errors, e => e.Message.Contains("小文字の '.yaml'"));
        }
    }
}
