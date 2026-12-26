using BizSpec.Yaml.Loading;
using BizSpec.Cli;
using BizSpec.Document;
using BizSpec.Core.Validation;
using static BizSpec.Tests.ViewerHtml;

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
            TemporaryFolder.Delete(dir);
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
        var validation = YamlModelValidator.LoadAndValidate(FindRepoSpecDir());
        Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Errors));

        var outFile = Path.Combine(CreateTempDir(), "spec.html");
        new SingleFileHtmlBuilder().ExportToFile(validation.Model!, outFile);

        Assert.True(File.Exists(outFile));
        var html = File.ReadAllText(outFile);

        // 全モデル要素に対応するルートが 1 ファイルに含まれること
        var model = validation.Model!;
        Assert.Contains("data-route=\"/\"", html);
        Assert.Contains("data-route=\"/business\"", html);
        Assert.Contains("data-route=\"/review\"", html);
        Assert.Contains("data-route=\"/business/objects\"", html);
        foreach (var obj in model.Objects)
        {
            Assert.Contains($"data-route=\"/business/objects/{obj.Id}\" data-parent-route=\"/business/objects\"", html);
            Assert.Contains($"<a class=\"nav-link nav-item-scenario\" data-nav-route=\"/business/objects/{obj.Id}\" href=\"#/business/objects/{obj.Id}\">", html);
        }
        Assert.DoesNotContain("data-route=\"/business/tasks\"", html);
        Assert.Contains("<h2>作業一覧</h2>", html);
        foreach (var buc in model.BusinessUseCases)
        {
            Assert.Contains($"data-route=\"/business/use-cases/{buc.Id}\"", html);
            foreach (var sc in buc.Scenarios)
            {
                Assert.Contains($"data-route=\"/business/use-cases/{buc.Id}/scenarios/{sc.Id}\"", html);
            }
        }
        Assert.Contains("data-route=\"/systems\"", html);
        foreach (var sys in model.Systems)
        {
            Assert.Contains($"data-route=\"/systems/{sys.Id}\"", html);
            foreach (var ui in sys.UserInterfaces)
            {
                Assert.Contains($"data-route=\"/systems/{sys.Id}/ui/{ui.Id}\"", html);
            }
            foreach (var suc in sys.SystemUseCases)
            {
                Assert.Contains($"data-route=\"/systems/{sys.Id}/use-cases/{suc.Id}\"", html);
                foreach (var sc in suc.Scenarios)
                {
                    Assert.Contains($"data-route=\"/systems/{sys.Id}/use-cases/{suc.Id}/scenarios/{sc.Id}\"", html);
                }
            }
        }
        Assert.Contains("data-nav-route=\"/\" href=\"#/\">概要</a>", html);
        Assert.Contains("data-nav-route=\"/business\" href=\"#/business\">業務</a>", html);
        Assert.Contains("data-nav-route=\"/business/objects\" href=\"#/business/objects\">業務データ</a>", html);
        Assert.Contains("data-nav-route=\"/review\" href=\"#/review\">確認事項</a>", html);
        Assert.Contains("data-nav-route=\"/systems\" href=\"#/systems\">システム</a>", html);
        Assert.Contains("data-nav-route=\"/tests\" href=\"#/tests\">テスト</a>", html);
        Assert.Contains("data-route=\"/tests\"", html);
        Assert.DoesNotContain("data-route=\"/tests/", html);
        Assert.DoesNotContain("href=\"#/tests/", html);
        Assert.Contains("<h1>bizspec ツール</h1>", html);
        Assert.DoesNotContain("1. ビジネス", html);
        Assert.DoesNotContain("2. システム", html);
        Assert.DoesNotContain("2.1. bizspec ツール", html);
        Assert.Contains("<span class=\"diagram-frame-tab-label\">uc bizspec</span>", html);
        Assert.Contains("アクター一覧", html);
        Assert.DoesNotContain("第 1 部", html);
        Assert.DoesNotContain("第 2 部", html);
        Assert.DoesNotContain("概念構造とクラス図は", html);
        Assert.DoesNotContain("class=\"diagram-toolbar\"", html);
        Assert.Contains("<span class=\"diagram-frame-tab-label\">uc bizspec ツール</span>", html);
        Assert.Contains("data-nav=\"#/systems/bizspec-tool/use-cases/design-business-layer\"", html);
        Assert.Contains("data-nav=\"#/systems/bizspec-tool/use-cases/refine-system-layer\"", html);
        Assert.Contains("data-nav=\"#/systems/bizspec-tool/use-cases/share-docs\"", html);
        // ステートマシン図の画面ボックスからも画面仕様ページへ移動できること（ADR-60）
        Assert.Contains("class=\"stm-screen-link\" data-nav=\"#/systems/bizspec-tool/ui/bizspec-cli-viewer/screens/business-object\"", html);
        // 網羅状況の詳細表・横断表・全画面共通遷移表・扱う情報に詳細ページへのリンクがあること
        var uiPage = PageHtml(html, "/systems/bizspec-tool/ui/bizspec-cli-viewer");
        Assert.Contains("<a href=\"#/systems/bizspec-tool/ui/bizspec-cli-viewer/screens/business-object\">個別ビジネスオブジェクト</a>", uiPage);
        Assert.Contains("<a href=\"#/systems/bizspec-tool/use-cases/design-business-layer/scenarios/design-business-happy\">", uiPage);
        var bizTop = PageHtml(html, "/business");
        Assert.Contains("data-anchor=\"task-design-business-layer\"", bizTop);
        var testsTop = PageHtml(html, "/tests");
        Assert.Contains("対象外・省略理由の一覧", testsTop);
        Assert.Contains("<a href=\"#/business/use-cases/specification-agreement\">仕様の作成と合意</a>", testsTop);
        Assert.Contains("<a href=\"#/systems/bizspec-tool/use-cases/share-docs/scenarios/share-docs-happy\">", testsTop);
        var sucPage = PageHtml(html, "/systems/bizspec-tool/use-cases/design-business-layer");
        Assert.Contains("<a href=\"#/business/objects/logical-model\">論理モデル</a>", sucPage);
        Assert.Contains("<dt>事後条件</dt>", sucPage);
        Assert.Contains("<span class=\"diagram-frame-tab-label\">class bizspec</span>", html);
        Assert.Contains("<span class=\"diagram-frame-tab-label\">bpmn 仕様の作成と合意</span>", html);
        Assert.Contains("<span class=\"diagram-frame-tab-label\">stm bizspec ライブUI</span>", html);
        Assert.DoesNotContain("class=\"doc\"", html);

        // システムユースケース図には詳細化対象タスクのアクターのみが表示されること（bizspec ツールでは開発者のみ、関係者は非表示）
        var sysUcSvgMatch = System.Text.RegularExpressions.Regex.Match(
            html,
            "<svg[^>]*aria-label=\"bizspec ツール システムユースケース図\"[^>]*>.*?</svg>");
        Assert.True(sysUcSvgMatch.Success);
        Assert.Contains(">開発者<", sysUcSvgMatch.Value);
        Assert.DoesNotContain(">関係者<", sysUcSvgMatch.Value);

        // ユースケース・シナリオ各ページで目的・事前条件が中心となる図より前に配置されていること
        foreach (var route in new[]
        {
            "/business/use-cases/specification-agreement/scenarios/happy-path",
            "/systems/bizspec-tool/use-cases/design-business-layer/scenarios/design-business-happy",
        })
        {
            var articleMatch = System.Text.RegularExpressions.Regex.Match(
                html,
                $"<article class=\"view\" data-route=\"{System.Text.RegularExpressions.Regex.Escape(route)}\"[^>]*>.*?</article>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            Assert.True(articleMatch.Success, $"Route not found: {route}");
            var viewHtml = articleMatch.Value;
            var purposeIdx = viewHtml.IndexOf("<dt>目的</dt>", StringComparison.Ordinal);
            var precondIdx = viewHtml.IndexOf("<dt>事前条件</dt>", StringComparison.Ordinal);
            var diagramIdx = viewHtml.IndexOf("<div class=\"diagram-card\"", StringComparison.Ordinal);
            var stepsIdx = viewHtml.IndexOf("<h2>手順", StringComparison.Ordinal);
            Assert.True(purposeIdx >= 0 && precondIdx > purposeIdx && diagramIdx > precondIdx && stepsIdx > diagramIdx,
                $"Unexpected section order in {route}: purpose={purposeIdx}, precond={precondIdx}, diagram={diagramIdx}, steps={stepsIdx}");
        }

        // ユーザーシナリオの経路導出手順表に「システムの振る舞い」列が含まれること（ADR-62）
        var sysScMatch = System.Text.RegularExpressions.Regex.Match(
            html,
            "<article class=\"view\" data-route=\"/systems/bizspec-tool/use-cases/design-business-layer/scenarios/design-business-happy\"[^>]*>.*?</article>",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(sysScMatch.Success);
        Assert.Contains("<h2>手順（画面と操作）</h2>", sysScMatch.Value);
        Assert.Contains("<th>システムの振る舞い</th>", sysScMatch.Value);

        // サイドメニューにビジネス・システムシナリオが含まれ、初期状態は2階層目まで展開（1階層目のみ is-open）であること
        Assert.Contains("class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"business\"", html);
        Assert.Contains("class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"systems\"", html);
        Assert.Contains("class=\"nav-group nav-tree\" data-nav-group data-nav-tree=\"objects\"", html);
        Assert.Contains("class=\"nav-tree\" data-nav-tree=\"buc:specification-agreement\"", html);
        Assert.Contains("class=\"nav-subgroup nav-tree\" data-nav-subgroup data-nav-tree=\"sys:bizspec-tool\"", html);
        Assert.Contains("class=\"nav-tree\" data-nav-tree=\"suc:bizspec-tool:design-business-layer\"", html);
        Assert.Contains("data-nav-route=\"/business/use-cases/specification-agreement/scenarios/happy-path\"", html);
        Assert.Contains("data-nav-route=\"/systems/bizspec-tool/use-cases/design-business-layer/scenarios/design-business-happy\"", html);
        Assert.Contains("data-nav-route=\"/systems/bizspec-tool/ui/bizspec-cli-viewer\" href=\"#/systems/bizspec-tool/ui/bizspec-cli-viewer\">画面遷移</a>", html);
        Assert.DoesNotContain("<div class=\"nav-subheading\">ユーザーインターフェース</div>", html);
        Assert.DoesNotContain("<div class=\"nav-subheading\">システムユースケース</div>", html);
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
        Assert.Contains("stm bizspec ライブUI", html);
        Assert.Contains("stm-it-ev", html);
        Assert.Contains("stm-sub-div", html);
        Assert.Contains("fl-local", html);
        Assert.Contains(" / 直した文言を保存して表示に反映", html);
        Assert.Contains("内部遷移（画面内操作）", html);
        foreach (var buc in model.BusinessUseCases)
        {
            var cov = CoverageEvaluator.EvaluateBusinessUseCase(model, buc);
            if (cov.Pairs.Count > 0)
            {
                var eff = cov.EffectiveTotalPairs;
                var pct = eff > 0 ? (int)Math.Round(cov.CoveredPairs * 100.0 / eff) : 100;
                var exText = cov.ExcludedPairs > 0 ? $"・対象外 {cov.ExcludedPairs}" : "";
                Assert.Contains($"連続2遷移 {cov.CoveredPairs}/{eff} ({pct}%{exText})", html);
            }
        }
        Assert.Contains("網羅状況の詳細", html);
        Assert.Contains("対象外・省略理由の一覧", html);
        Assert.Contains("stm-comp", html);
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
        // path:is(...) は配布 CSS の SVG セレクター。ここで調べるのは仕様本文に出た YAML だけ。
        Assert.DoesNotContain("path:", html[html.IndexOf("<main ", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)]);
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
                postconditions: [{ id: pc-1, text: "確認済み" }]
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
                postconditions: [{ id: pc-1, text: "完了した" }]
            transitions:
              - { id: t1, from: start, to: work }
              - { id: t2, from: work, outcome: done, to: done }
            scenarios:
              - id: s1
                name: 完了する
                purpose: 確認
                path: [t1, t2]
                expected: "完了"
            """);

        var validation = YamlModelValidator.LoadAndValidate(modelDir);
        Assert.True(validation.IsValid, string.Join(Environment.NewLine, validation.Errors));

        var outFile = Path.Combine(CreateTempDir(), "biz-only.html");
        new SingleFileHtmlBuilder().ExportToFile(validation.Model!, outFile);

        var html = File.ReadAllText(outFile);
        Assert.Contains("data-route=\"/\"", html);
        Assert.Contains("data-route=\"/business/use-cases/simple\"", html);
        Assert.DoesNotContain("data-route=\"/systems\"", html);
    }

    [Fact]
    public void BusinessSteps_ShareTheSamePathButKeepRepeatedTransitions()
    {
        var model = YamlModelValidator.LoadAndValidate(FindRepoSpecDir()).Model!;
        var useCase = model.BusinessUseCases.Single(b => b.Id == "specification-agreement");
        var original = useCase.Scenarios.Single(s => s.Id == "revisit-business-during-refinement");
        useCase.Scenarios.Add(new()
        {
            Id = "same-path", Name = "同じ手順", Path = [.. original.Path], Expected = original.Expected,
        });
        useCase.Scenarios.Add(new()
        {
            Id = "repeat", Name = "もう一度見直す", Expected = original.Expected,
            Path = ["start-design", "business-completed", "revisit-business", .. original.Path.Skip(1)],
        });

        var html = new SingleFileHtmlBuilder().BuildAppMarkup(model, false);
        string Page(string id) => PageHtml(html, $"/business/use-cases/{useCase.Id}/scenarios/{id}");
        static string Reference(string page, string kind) =>
            page.Split($"data-{kind}-ref=\"", StringSplitOptions.None)[1].Split('"')[0];
        var source = Page(original.Id);
        var steps = Reference(source, "steps");
        Assert.Contains($"<template id=\"{steps}\">", source);
        Assert.Equal(steps, Reference(Page("same-path"), "steps"));
        Assert.DoesNotContain("<template id=\"steps-", Page("same-path"));
        Assert.Equal(Reference(source, "diagram"), Reference(Page("repeat"), "diagram"));
        Assert.NotEqual(steps, Reference(Page("repeat"), "steps"));
    }

    [Fact]
    public void Export_IsDeterministic_ByteIdenticalAcrossRuns()
    {
        var validation = YamlModelValidator.LoadAndValidate(FindRepoSpecDir());
        Assert.True(validation.IsValid);

        var dir = CreateTempDir();
        var file1 = Path.Combine(dir, "a.html");
        var file2 = Path.Combine(dir, "b.html");
        var builder = new SingleFileHtmlBuilder();
        builder.ExportToFile(validation.Model!, file1);
        builder.ExportToFile(validation.Model!, file2);

        var expected = builder.BuildDocument(validation.Model!, isDevMode: false).Replace("\r\n", "\n");
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(file1));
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

    [Fact]
    public void Export_RendersDecisionTableDerivedStepsPostconditionsAndTestsChapter()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "app", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: decision-doc\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - { id: sys, name: 審査システム, role: 審査 }\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects:\n  - { id: order, name: 注文 }\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "review.yaml"), """
            id: review
            name: 注文審査
            kind: service
            actor: sys
            summary: 注文を審査する
            objects:
              - object: order
                access: [read]
            decision_table:
              conditions: [区分, 金額]
              rules:
                - { id: r1, when: [既存, 100万円未満], outcome: ok }
                - { id: r2, when: [新規, 100万円以上], outcome: ng, excluded: 画面入力で制限される }
            outcomes:
              - id: ok
                name: 審査通過
                postconditions:
                  - id: pc-1
                    text: 注文が審査通過になっている
              - id: ng
                name: 審査却下
                postconditions:
                  - id: pc-1
                    text: 注文が却下されている
            """);
        File.WriteAllText(Path.Combine(dir, "business", "use-cases", "order-flow.yaml"), """
            id: order-flow
            name: 受注フロー
            summary: 注文を審査する
            trigger: 注文が届いた
            nodes:
              - { id: start, kind: start }
              - { id: review, kind: task, task: review }
              - { id: done, kind: end, name: 受注完了 }
              - { id: stop, kind: end, name: 審査却下, terminate: true }
            transitions:
              - { id: t1, from: start, to: review }
              - { id: t2, from: review, outcome: ok, to: done }
              - { id: t3, from: review, outcome: ng, to: stop }
            scenarios:
              - id: s1
                name: 正常
                purpose: 確認
                rules: [{ task: review, rule: r1 }]
                path: [t1, t2]
                expected: "完了"
              - id: s2
                name: 却下
                purpose: 確認
                path: [t1, t3]
                expected: "却下"
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "app", "system.yaml"), "id: app\nname: 受注システム\n");
        File.WriteAllText(Path.Combine(dir, "systems", "app", "use-cases", "review.yaml"), """
            id: review
            kind: service
            refines: review
            name: 注文審査サービス
            nodes:
              - { id: s, kind: start }
              - { id: a, kind: action, name: 金額を判定する, description: 顧客区分と金額から判定する }
              - { id: d, kind: decision, name: 審査可否 }
              - { id: e1, kind: end, outcome: ok }
              - { id: e2, kind: end, outcome: ng }
            transitions:
              - { id: st1, from: s, to: a }
              - { id: st2, from: a, to: d }
              - { id: st3, from: d, guard: 基準内, to: e1 }
              - { id: st4, from: d, guard: 基準超過, to: e2 }
            scenarios:
              - id: sc1
                name: 通過
                rules: [r1]
                outcome: ok
                path: [st1, st2, st3]
                expected: 通過する
              - id: sc2
                name: 却下
                outcome: ng
                path: [st1, st2, st4]
                expected: 却下する
            """);

        var val = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(val.IsValid, string.Join(Environment.NewLine, val.Errors));
        var html = new SingleFileHtmlBuilder().BuildDocument(val.Model!, isDevMode: false);

        // システムUCに作業結果の事後条件と判断表が反映されること
        var sucPage = PageHtml(html, "/systems/app/use-cases/review");
        Assert.Contains("注文が審査通過になっている", sucPage);
        Assert.Contains("判断規則", sucPage);
        Assert.Contains("100万円未満", sucPage);

        // テスト章と対象外理由一覧・ビジネス/システムのシナリオページが描画されること
        var testsPage = PageHtml(html, "/tests");
        Assert.Contains("判断規則確認", testsPage);
        Assert.Contains("画面入力で制限される", testsPage);
        var businessScenario = PageHtml(html, "/business/use-cases/order-flow/scenarios/s1");
        Assert.Contains("business/order-flow/s1", businessScenario);
        Assert.Contains("全体終了", PageHtml(html, "/business/use-cases/order-flow/scenarios/s2"));
        var systemScenario = PageHtml(html, "/systems/app/use-cases/review/scenarios/sc1");
        Assert.Contains("app/review/sc1", systemScenario);
        Assert.Contains("金額を判定する", systemScenario);

        // CSV にビジネスとシステムの両方が出力されること
        var csv = TestCaseCsvBuilder.Build(val.Model!);
        Assert.Contains("business/order-flow/s1", csv);
        Assert.Contains("app/review/sc1", csv);
        Assert.Contains("注文が審査通過になっている", csv);
    }

    [Fact]
    public void StateMachineSvg_SeparatesMultipleParallelTransitionsBetweenSameScreens()
    {
        var ui = new BizSpec.Core.Models.UserInterface
        {
            Id = "order-console",
            Name = "Order console",
            InitialScreen = "edit",
            Screens =
            [
                new BizSpec.Core.Models.Screen { Id = "edit", Name = "Edit order" },
                new BizSpec.Core.Models.Screen { Id = "completed", Name = "Completed" },
            ],
            Transitions =
            [
                new BizSpec.Core.Models.ScreenTransition { Id = "tr-save", From = "edit", Event = "Save order", To = "completed" },
                new BizSpec.Core.Models.ScreenTransition { Id = "tr-cancel", From = "edit", Event = "Cancel edit", To = "completed" },
            ],
        };

        var svg = new StateMachineSvgRenderer().Render(ui);
        Assert.Contains("Save order", svg);
        Assert.Contains("Cancel edit", svg);

        var savePath = System.Text.RegularExpressions.Regex.Match(svg, "data-tid=\"tr-save\"[^>]*\\sd=\"([^\"]+)\"");
        var cancelPath = System.Text.RegularExpressions.Regex.Match(svg, "data-tid=\"tr-cancel\"[^>]*\\sd=\"([^\"]+)\"");
        Assert.True(savePath.Success);
        Assert.True(cancelPath.Success);
        Assert.NotEqual(savePath.Groups[1].Value, cancelPath.Groups[1].Value);
    }

    [Fact]
    public void ActivitySvg_OrdersRetryLoopLeftToRightAndRoutesBackEdgeAbove()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "order-service", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: retry-test\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - { id: sched, name: Scheduler, role: Run }\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "validate-order.yaml"), """
            id: validate-order
            name: Validate order
            kind: service
            actor: sched
            outcomes:
              - { id: ok, name: Completed }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "order-service", "system.yaml"), "id: order-service\nname: Order service\n");
        // decision を check より先に定義しても、実行順（start -> check -> decision -> end）に並ぶこと
        File.WriteAllText(Path.Combine(dir, "systems", "order-service", "use-cases", "validate-order.yaml"), """
            id: validate-order
            kind: service
            refines: validate-order
            name: Validate order
            nodes:
              - { id: start, kind: start }
              - { id: judge, kind: decision, name: Result }
              - { id: check, kind: action, name: Check order, description: Check }
              - { id: end-ok, kind: end, outcome: ok }
            transitions:
              - { id: tr-start, from: start, to: check }
              - { id: tr-to-judge, from: check, to: judge }
              - { id: tr-retry, from: judge, guard: Retry required, to: check }
              - { id: tr-valid, from: judge, guard: Valid, to: end-ok }
            scenarios:
              - id: sc-retry
                name: Retry validation
                outcome: ok
                path: [tr-start, tr-to-judge, tr-retry, tr-to-judge, tr-valid]
            """);

        var res = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));

        var svg = new ActivitySvgRenderer().Render(res.Model!, res.Model!.SystemUseCases[0]);
        var actionRect = System.Text.RegularExpressions.Regex.Match(svg, "<rect class=\"fb\" x=\"([0-9.]+)\" y=\"([0-9.]+)\"");
        var decisionPoly = System.Text.RegularExpressions.Regex.Match(svg, "<polygon class=\"fb\" points=\"([0-9.]+),([0-9.]+)");
        Assert.True(actionRect.Success);
        Assert.True(decisionPoly.Success);

        var actionX = double.Parse(actionRect.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var actionTopY = double.Parse(actionRect.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        var decisionCx = double.Parse(decisionPoly.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(actionX < decisionCx, $"Expected Check order ({actionX}) to be left of decision ({decisionCx}).");

        // 後退辺 tr-retry が fl-loop クラスかつ actionTopY より上側を通ること
        var retryEdge = Assert.Single(System.Xml.Linq.XElement.Parse(svg).Descendants(),
            e => e.Name.LocalName == "path" && (string?)e.Attribute("data-tid") == "tr-retry");
        Assert.Contains("fl-loop", retryEdge.Attribute("class")!.Value.Split(' '));
        var yMatches = System.Text.RegularExpressions.Regex.Matches(retryEdge.Attribute("d")!.Value, "[ML][0-9.]+ ([0-9.]+)");
        var minY = yMatches.Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Min();
        Assert.True(minY < actionTopY, $"Expected retry loop track ({minY}) to route above action box ({actionTopY}).");
    }

    [Fact]
    public void ClassDiagram_SeparatesGroupNamedAllFromOverviewView()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business"));
        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: group-all\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
            objects:
              - { id: o1, name: Obj1, group: all }
              - { id: o2, name: Obj2, group: other }
            """);

        var res = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));

        var html = new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: true);
        Assert.Contains("data-layout-view=\"all\"", html);
        Assert.Contains("data-layout-view=\"group:all\"", html);
        Assert.Contains("data-layout-view=\"group:other\"", html);
    }

    [Fact]
    public void BuildDocument_DevMode_EmitsInlineEditAttributesForTransitionsObjectsAndServiceGuards()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "app", "ui"));
        Directory.CreateDirectory(Path.Combine(dir, "systems", "app", "use-cases"));

        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: inline-all\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: [{ id: u, name: 利用者 }]\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
            objects:
              - id: order
                name: 注文
                attributes:
                  - { name: 金額, type: 数値 }
                relations:
                  - { to: item, kind: composition, label: 明細を持つ }
              - id: item
                name: 明細
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t-user.yaml"), """
            id: t-user
            name: 注文入力
            kind: user
            actor: u
            outcomes: [{ id: ok, name: 完了 }]
            """);
        File.WriteAllText(Path.Combine(dir, "business", "tasks", "t-svc.yaml"), """
            id: t-svc
            name: 注文検査
            kind: service
            actor: u
            outcomes: [{ id: ok, name: 正常 }, { id: ng, name: 異常 }]
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "app", "system.yaml"), "id: app\nname: App\n");
        File.WriteAllText(Path.Combine(dir, "systems", "app", "ui", "ui1.yaml"), """
            id: ui1
            name: 注文UI
            initial_screen: s1
            screens:
              - { id: s1, name: 入力画面 }
              - { id: s2, name: 確認画面 }
            transitions:
              - { id: tr-go, from: s1, event: 確認へ, effect: 入力検証, to: s2 }
            """);
        File.WriteAllText(Path.Combine(dir, "systems", "app", "use-cases", "t-svc.yaml"), """
            id: t-svc
            kind: service
            refines: t-svc
            name: 注文検査処理
            nodes:
              - { id: s, kind: start }
              - { id: d, kind: decision, name: 判定 }
              - { id: e1, kind: end, outcome: ok }
              - { id: e2, kind: end, outcome: ng }
            transitions:
              - { id: st1, from: s, to: d }
              - { id: st2, from: d, guard: 有効, to: e1 }
              - { id: st3, from: d, guard: 無効, to: e2 }
            """);

        var res = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));

        var devHtml = new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: true);
        var prodHtml = new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: false);

        // 配布モードではインライン編集属性を出力せず、サービス分岐条件の表は表示する
        Assert.DoesNotContain("data-edit-file=", prodHtml);
        Assert.Contains("<h2>分岐条件</h2>", prodHtml);
        Assert.Contains("有効", prodHtml);

        // 開発モードでは画面間遷移 event/effect、オブジェクト属性・関係ラベル、サービス遷移 guard が編集可能
        Assert.Contains("data-edit-path=\"[&quot;transitions&quot;,&quot;id=tr-go&quot;,&quot;event&quot;]\"", devHtml);
        Assert.Contains("data-edit-path=\"[&quot;transitions&quot;,&quot;id=tr-go&quot;,&quot;effect&quot;]\"", devHtml);
        Assert.Contains("data-edit-path=\"[&quot;objects&quot;,&quot;id=order&quot;,&quot;attributes&quot;,&quot;0&quot;,&quot;name&quot;]\"", devHtml);
        Assert.Contains("data-edit-path=\"[&quot;objects&quot;,&quot;id=order&quot;,&quot;attributes&quot;,&quot;0&quot;,&quot;type&quot;]\"", devHtml);
        Assert.Contains("data-edit-path=\"[&quot;transitions&quot;,&quot;id=st2&quot;,&quot;guard&quot;]\"", devHtml);

        // 実際に YamlTextPatcher で全項目を書き戻せることを検証
        var patcher = new BizSpec.Yaml.Editing.YamlTextPatcher();
        void AssertEdit(string file, string[] path, string newValue)
        {
            var full = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
            var editRes = patcher.ApplyEdit(dir, new BizSpec.Yaml.Editing.YamlEditRequest(
                file, path, newValue, BizSpec.Yaml.Editing.FileRevision.Read(full)));
            Assert.True(editRes.Success, $"{file} [{string.Join(",", path)}]: {editRes.ErrorMessage}");
        }

        AssertEdit("systems/app/ui/ui1.yaml", ["transitions", "id=tr-go", "event"], "確認画面へ進む");
        AssertEdit("systems/app/ui/ui1.yaml", ["transitions", "id=tr-go", "effect"], "入力を検証する");
        AssertEdit("business/objects.yaml", ["objects", "id=order", "attributes", "0", "name"], "合計金額");
        AssertEdit("business/objects.yaml", ["objects", "id=order", "relations", "0", "label"], "商品明細を持つ");
        AssertEdit("systems/app/use-cases/t-svc.yaml", ["transitions", "id=st2", "guard"], "検査合格");

        var after = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(after.IsValid, string.Join(Environment.NewLine, after.Errors));
    }

    [Fact]
    public void BuildDocument_ObjectPages_ShowAttributeDescriptionsAndListShowsNameAndDescriptionOnly()
    {
        var dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "business"));
        File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: object-pages\n");
        File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors: [{ id: u, name: 利用者 }]\n");
        File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
            objects:
              - id: party
                name: 取引先
                group: 取引
                stereotype: abstract
                attributes:
                  - { name: 名称, type: 文字列, description: 請求書に印字する正式名称 }
              - id: customer
                name: 顧客
                group: 取引
                extends: party
                description: 注文する取引先。
                attributes:
                  - { name: 顧客番号, type: 文字列, description: 社内で一意の番号 }
                  - name: 与信枠
                relations:
                  - { to: order, kind: association, multiplicity: "0..*" }
              - id: order
                name: 注文
                group: 受注
            """);

        var res = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));
        var html = new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: false);

        // サイドメニューのビジネスオブジェクトの下に、一覧と同じ順（グループの順、グループの中は定義の順）でページへのリンクを並べる
        var navStart = html.IndexOf("data-nav-tree=\"objects\"", StringComparison.Ordinal);
        Assert.True(navStart >= 0);
        var nav = html[navStart..html.IndexOf("</div></div>", navStart, StringComparison.Ordinal)];
        Assert.Equal(
            ["party", "customer", "order"],
            System.Text.RegularExpressions.Regex.Matches(nav, "data-nav-route=\"/business/objects/([^\"]+)\"").Select(m => m.Groups[1].Value));

        // 一覧は名前と説明だけにし、名前からページへリンクする
        var list = PageHtml(html, "/business/objects");
        Assert.Contains("<th class=\"col-name\">ビジネスオブジェクト</th><th>説明</th></tr>", list);
        Assert.Contains("<td class=\"col-name\"><a href=\"#/business/objects/customer\">顧客</a></td><td>注文する取引先。</td></tr>", list);
        Assert.DoesNotContain("社内で一意の番号", list);

        // ページには、継承元、属性の型と説明、状態軸を出す。書いていない値は「—」にする
        var page = PageHtml(html, "/business/objects/customer");
        Assert.Contains("<a href=\"#/business/objects\">業務データ</a>", page);
        Assert.Contains("<h1>顧客</h1>", page);
        Assert.Contains("<p class=\"lead\">注文する取引先。</p>", page);
        Assert.Contains("<dt>グループ</dt><dd>取引</dd><dt>継承元</dt><dd><a href=\"#/business/objects/party\">取引先</a></dd>", page);
        Assert.Contains("<td class=\"col-name\">顧客番号</td><td>文字列</td><td>社内で一意の番号</td>", page);
        Assert.Contains("<td class=\"col-name\">与信枠</td><td>—</td><td>—</td>", page);
        // 関係は、自身と継承・関係で直接つながるビジネスオブジェクトだけのクラス図で示し、相手の箱から相手のページを開ける
        Assert.Contains("aria-label=\"class 顧客 クラス図\"", page);
        Assert.Contains("data-nav=\"#/business/objects/order\"", page);
        Assert.Contains("data-nav=\"#/business/objects/party\"", page);
        Assert.DoesNotContain("data-nav=\"#/business/objects/customer\"", page);
        Assert.Contains("data-nav=\"#/business/objects/customer\"", PageHtml(html, "/business/objects/order"));
        Assert.Contains("<dt>ステレオタイプ</dt><dd>«abstract»</dd>", PageHtml(html, "/business/objects/party"));
        Assert.Contains("<p class=\"note\">属性はまだ定義されていません。</p>", PageHtml(html, "/business/objects/order"));

        // ライブ UI では、書いていない属性の説明もページから書き込める
        var dev = PageHtml(new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: true), "/business/objects/customer");
        Assert.Contains("data-edit-path=\"[&quot;objects&quot;,&quot;id=customer&quot;,&quot;attributes&quot;,&quot;1&quot;,&quot;description&quot;]\" data-empty=\"1\"", dev);
        var file = Path.Combine(dir, "business", "objects.yaml");
        var save = new BizSpec.Yaml.Editing.YamlTextPatcher().ApplyEdit(dir, new BizSpec.Yaml.Editing.YamlEditRequest(
            "business/objects.yaml", ["objects", "id=customer", "attributes", "1", "description"], "月末時点の与信の上限額",
            BizSpec.Yaml.Editing.FileRevision.Read(file)));
        Assert.True(save.Success, save.ErrorMessage);
        var reloaded = YamlModelValidator.LoadAndValidate(dir);
        Assert.True(reloaded.IsValid, string.Join(Environment.NewLine, reloaded.Errors));
        Assert.Equal("月末時点の与信の上限額", reloaded.Model!.Objects.Single(o => o.Id == "customer").Attributes[1].Description);
    }

}
