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
        Assert.DoesNotContain("data-route=\"/business/tasks\"", html);
        Assert.Contains("<h2>作業一覧</h2>", html);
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
            var stepsIdx = viewHtml.IndexOf("<dt>手順</dt>", StringComparison.Ordinal);
            Assert.True(purposeIdx >= 0 && precondIdx > purposeIdx && diagramIdx > precondIdx && stepsIdx > diagramIdx,
                $"Unexpected section order in {route}: purpose={purposeIdx}, precond={precondIdx}, diagram={diagramIdx}, steps={stepsIdx}");
        }

        // システムシナリオの手順が # / アクター / システム の2列表形式で描画されること
        var sysScMatch = System.Text.RegularExpressions.Regex.Match(
            html,
            "<article class=\"view\" data-route=\"/systems/bizspec-tool/use-cases/design-business-layer/scenarios/design-business-happy\"[^>]*>.*?</article>",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(sysScMatch.Success);
        Assert.Contains("<table class=\"step-table\">", sysScMatch.Value);
        Assert.Contains("<th class=\"step-num\">#</th><th class=\"step-col\">アクター</th><th class=\"step-col\">システム</th>", sysScMatch.Value);

        // サイドメニューにビジネス・システムシナリオが含まれ、初期状態は2階層目まで展開（1階層目のみ is-open）であること
        Assert.Contains("class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"business\"", html);
        Assert.Contains("class=\"nav-group nav-tree is-open\" data-nav-group data-nav-tree=\"systems\"", html);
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
        Assert.Contains(" / 最新図をライブ反映", html);
        Assert.Contains("内部遷移（画面内操作）", html);
        Assert.Contains("連続2遷移 13/13 (100%・対象外 3)", html);
        Assert.Contains("網羅状況の詳細", html);
        Assert.Contains("ビジネスレイヤー横断の網羅状況", html);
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

    [Fact]
    public void Export_RendersPreconditionStatesAndStateChangesInDocument()
    {
        string BuildModelAndRender(string preState, string outcomeState, string endState)
        {
            var dir = CreateTempDir();
            Directory.CreateDirectory(Path.Combine(dir, "business", "tasks"));
            Directory.CreateDirectory(Path.Combine(dir, "business", "use-cases"));

            File.WriteAllText(Path.Combine(dir, "bizspec.yaml"), "schema_version: \"0.1\"\nname: state-doc\n");
            File.WriteAllText(Path.Combine(dir, "business", "actors.yaml"), "actors:\n  - { id: staff, name: 担当者, role: 審査 }\n");
            File.WriteAllText(Path.Combine(dir, "business", "objects.yaml"), """
                objects:
                  - id: order
                    name: 注文
                    state_axes:
                      - id: status
                        name: 進行状態
                        states:
                          - { id: draft, name: 下書き }
                          - { id: submitted, name: 申請済み }
                          - { id: reviewed, name: 審査済み }
                          - { id: confirmed, name: 確定済み }
                """);
            File.WriteAllText(Path.Combine(dir, "business", "tasks", "review.yaml"), $$"""
                id: review
                name: 注文審査
                kind: manual
                actor: staff
                summary: 注文を審査する
                objects:
                  - object: order
                    access: [read, update]
                    precondition_states:
                      - { axis: status, state: {{preState}} }
                outcomes:
                  - id: ok
                    name: 審査通過
                    state_changes:
                      - { object: order, axis: status, state: {{outcomeState}} }
                """);
            File.WriteAllText(Path.Combine(dir, "business", "use-cases", "order-flow.yaml"), $$"""
                id: order-flow
                name: 受注フロー
                summary: 注文を審査して確定する
                trigger: 注文が届いた
                nodes:
                  - { id: start, kind: start }
                  - { id: review, kind: task, task: review }
                  - id: done
                    kind: end
                    name: 受注完了
                    state_changes:
                      - { object: order, axis: status, state: {{endState}} }
                transitions:
                  - { id: t1, from: start, to: review }
                  - { id: t2, from: review, outcome: ok, to: done }
                scenarios:
                  - id: s1
                    name: 正常
                    purpose: 確認
                    path: [t1, t2]
                    steps: ["審査する"]
                    expected: "完了"
                """);

            var val = new ModelValidator().LoadAndValidate(dir);
            Assert.True(val.IsValid, string.Join(Environment.NewLine, val.Errors));
            return new SingleFileHtmlBuilder().BuildDocument(val.Model!, isDevMode: false);
        }

        var html1 = BuildModelAndRender("submitted", "reviewed", "confirmed");
        var html2 = BuildModelAndRender("draft", "confirmed", "reviewed");

        Assert.NotEqual(html1, html2);
        Assert.Contains("前提状態", html1);
        Assert.Contains("状態変更", html1);
        Assert.Contains("注文（進行状態：申請済み）", html1);
        Assert.Contains("注文（進行状態：審査済み）", html1);
        Assert.Contains("注文（進行状態：確定済み）", html1);
        Assert.Contains("注文（進行状態：下書き）", html2);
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
                steps:
                  - { system: Check and retry }
            """);

        var res = new ModelValidator().LoadAndValidate(dir);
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
        var retryEdge = System.Text.RegularExpressions.Regex.Match(svg, "<path class=\"[^\"]*fl-loop[^\"]*\" data-tid=\"tr-retry\" d=\"([^\"]+)\"");
        Assert.True(retryEdge.Success, "Retry back-edge should be rendered with fl-loop class.");
        var yMatches = System.Text.RegularExpressions.Regex.Matches(retryEdge.Groups[1].Value, "[ML][0-9.]+ ([0-9.]+)");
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

        var res = new ModelValidator().LoadAndValidate(dir);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));

        var html = new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: true);
        Assert.Contains("data-layout-view=\"all\"", html);
        Assert.Contains("data-layout-view=\"group:all\"", html);
        Assert.Contains("data-layout-view=\"group:other\"", html);
    }
}
