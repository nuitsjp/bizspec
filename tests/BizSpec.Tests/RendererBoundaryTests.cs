using BizSpec.Core.Generation;
using BizSpec.Core.Models;

namespace BizSpec.Tests;

public sealed class RendererBoundaryTests
{
    private static BizSpecModel MakeModel(
        string name,
        List<Actor>? actors = null,
        List<BusinessObject>? objects = null,
        List<BusinessTask>? tasks = null,
        List<BusinessUseCase>? bucs = null,
        List<SystemDefinition>? systems = null,
        ClassDiagramLayout? layout = null) => new()
        {
            Manifest = new Manifest { Name = name },
            Actors = actors ?? [],
            Objects = objects ?? [],
            Tasks = tasks ?? [],
            BusinessUseCases = bucs ?? [],
            Systems = systems ?? [],
            ClassDiagramLayout = layout,
        };

    [Fact]
    public void BpmnRenderer_HandlesEmptyGraphAsymmetricParallelAndSyntheticGatewayHighlight()
    {
        var renderer = new BpmnSvgRenderer();
        var emptyModel = MakeModel("empty", actors: [new Actor { Id = "a", Name = "担当者" }]);
        var emptyBuc = new BusinessUseCase { Id = "empty", Name = "空業務" };
        var emptySvg = renderer.Render(emptyModel, emptyBuc);
        Assert.Contains("<svg ", emptySvg);

        // 非対称並行枝（1タスク枝 vs 2タスク枝）と 2作業結果タスク（xgw 合成エッジ）＋長い3行タスク名
        var model = MakeModel(
            "par",
            actors: [new Actor { Id = "staff", Name = "業務担当者" }],
            tasks:
            [
                new BusinessTask
                {
                    Id = "t1", Name = "受注受付内容の詳細確認と事前チェック実施タスク", Kind = "user", Actor = "staff",
                    Outcomes = [new TaskOutcome { Id = "ok", Name = "承認" }, new TaskOutcome { Id = "ng", Name = "却下" }],
                },
                new BusinessTask { Id = "t2", Name = "与信確認", Kind = "service", Actor = "staff", Outcomes = [new TaskOutcome { Id = "ok", Name = "完了" }] },
                new BusinessTask { Id = "t3", Name = "在庫引当", Kind = "service", Actor = "staff", Outcomes = [new TaskOutcome { Id = "ok", Name = "完了" }] },
                new BusinessTask { Id = "t4", Name = "出荷手配", Kind = "manual", Actor = "staff", Outcomes = [new TaskOutcome { Id = "ok", Name = "完了" }] },
            ]);
        var buc = new BusinessUseCase
        {
            Id = "order",
            Name = "受注処理",
            Nodes =
            [
                new BusinessNode { Id = "s", Kind = "start" },
                new BusinessNode { Id = "n1", Kind = "task", Task = "t1" },
                new BusinessNode { Id = "fk", Kind = "fork" },
                new BusinessNode { Id = "n2", Kind = "task", Task = "t2" },
                new BusinessNode { Id = "n3", Kind = "task", Task = "t3" },
                new BusinessNode { Id = "n4", Kind = "task", Task = "t4" },
                new BusinessNode { Id = "jn", Kind = "join" },
                new BusinessNode { Id = "e-ok", Kind = "end", Name = "完了" },
                new BusinessNode { Id = "e-ng", Kind = "end", Name = "却下" },
            ],
            Transitions =
            [
                new BusinessTransition { Id = "tr-s", From = "s", To = "n1" },
                new BusinessTransition { Id = "tr-ok", From = "n1", Outcome = "ok", To = "fk" },
                new BusinessTransition { Id = "tr-ng", From = "n1", Outcome = "ng", To = "e-ng" },
                new BusinessTransition { Id = "tr-f1", From = "fk", To = "n2" },
                new BusinessTransition { Id = "tr-f2", From = "fk", To = "n3" },
                new BusinessTransition { Id = "tr-34", From = "n3", Outcome = "ok", To = "n4" },
                new BusinessTransition { Id = "tr-2j", From = "n2", Outcome = "ok", To = "jn" },
                new BusinessTransition { Id = "tr-4j", From = "n4", Outcome = "ok", To = "jn" },
                new BusinessTransition { Id = "tr-je", From = "jn", To = "e-ok" },
            ],
        };

        var svg = renderer.Render(model, buc, highlightTransitions: new HashSet<string> { "tr-s", "tr-ok" });
        // 非対称並行枝の合流が誤ってループ（fl-loop）になっていないこと
        Assert.DoesNotContain("fl-loop", svg);
        // タスク→xgw 合成エッジ（data-tid なし）もハイライトされること
        Assert.Contains(System.Xml.Linq.XElement.Parse(svg).Descendants(), e => e.Name.LocalName == "path"
            && e.Attribute("data-tid") is null && e.Attribute("d") is not null
            && (e.Attribute("class")?.Value.Split(' ').Contains("is-highlighted") ?? false));
    }

    [Fact]
    public void ActivityRenderer_HandlesEmptyGraphMultiDecisionCollisionAndSelfLoops()
    {
        var renderer = new ActivitySvgRenderer();
        var model = MakeModel(
            "svc",
            tasks:
            [
                new BusinessTask
                {
                    Id = "check", Name = "検査", Kind = "service", Actor = "sys",
                    Outcomes = [new TaskOutcome { Id = "ok", Name = "成功" }, new TaskOutcome { Id = "ng", Name = "失敗" }],
                },
            ]);
        var emptySuc = new SystemUseCase { Id = "empty", Kind = "service", Refines = "check", Name = "空処理" };
        Assert.Contains("<svg ", renderer.Render(model, emptySuc));

        var suc = new SystemUseCase
        {
            Id = "check",
            Kind = "service",
            Refines = "check",
            Name = "多段分岐処理",
            Nodes =
            [
                new ServiceNode { Id = "s", Kind = "start" },
                new ServiceNode { Id = "d1", Kind = "decision", Name = "判定1" },
                new ServiceNode { Id = "a1", Kind = "action", Name = "長いアクション名称の折り返し確認用処理ボックス", Description = "説明" },
                new ServiceNode { Id = "d2", Kind = "decision", Name = "判定2" },
                new ServiceNode { Id = "a2", Kind = "action", Name = "分岐A", Description = "説明" },
                new ServiceNode { Id = "a3", Kind = "action", Name = "分岐B", Description = "説明" },
                new ServiceNode { Id = "m", Kind = "merge" },
                new ServiceNode { Id = "e1", Kind = "end", Outcome = "ok" },
                new ServiceNode { Id = "e2", Kind = "end", Outcome = "ng" },
            ],
            Transitions =
            [
                new ServiceTransition { Id = "t0", From = "s", To = "d1" },
                new ServiceTransition { Id = "t1", From = "d1", Guard = "通常", To = "a1" },
                new ServiceTransition { Id = "t2", From = "d1", Guard = "例外", To = "e2" },
                new ServiceTransition { Id = "t3", From = "a1", To = "d2" },
                new ServiceTransition { Id = "t4", From = "d2", Guard = "A", To = "a2" },
                new ServiceTransition { Id = "t5", From = "d2", Guard = "B", To = "a3" },
                new ServiceTransition { Id = "t6", From = "a2", To = "m" },
                new ServiceTransition { Id = "t7", From = "a3", To = "m" },
                new ServiceTransition { Id = "t8", From = "m", To = "e1" },
                new ServiceTransition { Id = "t-self1", From = "a1", To = "a1" },
                new ServiceTransition { Id = "t-self2", From = "a1", To = "a1" },
            ],
        };
        var svg = renderer.Render(model, suc, highlightTransitions: new HashSet<string> { "t0", "t1" });
        Assert.Contains("<svg ", svg);
        Assert.Contains("is-highlighted", svg);
        Assert.Contains("is-dimmed", svg);
    }

    [Fact]
    public void StateMachineRenderer_SingleColumnLongTransitionFitsInsideViewBox()
    {
        var renderer = new StateMachineSvgRenderer();
        var ui = new UserInterface
        {
            Id = "ui",
            Name = "単列UI",
            InitialScreen = "s1",
            Screens =
            [
                new Screen { Id = "s1", Name = "画面1" },
                new Screen { Id = "s2", Name = "画面2" },
                new Screen { Id = "s3", Name = "画面3" },
            ],
            Transitions =
            [
                new ScreenTransition { Id = "t12", From = "s1", Event = "次へ", To = "s2" },
                new ScreenTransition { Id = "t23", From = "s2", Event = "次へ", To = "s3" },
                new ScreenTransition { Id = "t13", From = "s1", Event = "一気に最終確認画面へ移動する長い操作", To = "s3" },
            ],
        };
        var svg = renderer.Render(ui, scopeTransitions: new HashSet<string> { "t12", "t23", "t13" }, entryTransitionId: "t12", highlightTransitions: new HashSet<string> { "t23" });
        Assert.Contains("<svg ", svg);
        // 始点遷移 t12 が未ハイライトのため始点マーカーもディミングされること
        Assert.Contains("class=\"fa2c is-dimmed\"", svg);
    }

    [Fact]
    public void StateMachineRenderer_DrawsSideMenuTransitionsAsUnlabeledStubs()
    {
        const string menuEvent = "メニューの「業務の設定」の下から設定項目を選んで開く長いメニュー操作";
        UserInterface MakeUi(bool withMenu)
        {
            var transitions = new List<ScreenTransition>
            {
                new() { Id = "t12", From = "s1", Event = "次へ", To = "s2" },
                new() { Id = "t-export", From = "*", Event = "書き出す", To = "*" },
            };
            if (withMenu)
            {
                transitions.Add(new() { Id = "t-nav", From = "*", Event = menuEvent, Effect = "設定画面を表示", To = "s2" });
            }
            return new UserInterface
            {
                Id = "ui",
                Name = "メニュー付きUI",
                InitialScreen = "s1",
                Screens = [new Screen { Id = "s1", Name = "画面1" }, new Screen { Id = "s2", Name = "画面2" }],
                Transitions = transitions,
            };
        }

        var renderer = new StateMachineSvgRenderer();
        var withMenu = renderer.Render(MakeUi(true));
        var withoutMenu = renderer.Render(MakeUi(false));

        // 操作名はツールチップにだけ出し、図にはメニューの印と凡例を描く
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(withMenu, System.Text.RegularExpressions.Regex.Escape(menuEvent)));
        Assert.Contains($"<title>{menuEvent} / 設定画面を表示</title>", withMenu);
        Assert.Contains("class=\"stm-menu\"", withMenu);
        Assert.Contains("サイドメニューから直接開ける画面", withMenu);
        Assert.DoesNotContain("サイドメニューから直接開ける画面", withoutMenu);

        // 操作名の長さで図の幅が広がらない
        static double ViewBoxWidth(string svg) =>
            double.Parse(System.Text.RegularExpressions.Regex.Match(svg, "viewBox=\"0 0 ([\\d.]+) ").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(ViewBoxWidth(withMenu) - ViewBoxWidth(withoutMenu) <= 40, $"{ViewBoxWidth(withMenu)} vs {ViewBoxWidth(withoutMenu)}");
    }

    [Fact]
    public void StateMachineRenderer_PlacesLongSameColumnLabelsWithoutOverlap()
    {
        // a→c と c→a は同じ列の 2 段離れた画面を結び、ラベルの第一候補が同じ段になる
        var ui = new UserInterface
        {
            Id = "ui",
            Name = "長い遷移",
            InitialScreen = "a",
            Screens =
            [
                new Screen { Id = "a", Name = "画面A" },
                new Screen { Id = "b", Name = "画面B" },
                new Screen { Id = "c", Name = "画面C" },
                new Screen { Id = "d", Name = "画面D" },
            ],
            Transitions =
            [
                new ScreenTransition { Id = "t-ab", From = "a", Event = "次へ", To = "b" },
                new ScreenTransition { Id = "t-bc", From = "b", Event = "次へ", To = "c" },
                new ScreenTransition { Id = "t-ad", From = "a", Event = "詳細を開く", To = "d" },
                new ScreenTransition { Id = "t-ac", From = "a", Event = "一覧から最終確認へ進む", Effect = "最終確認を表示", To = "c" },
                new ScreenTransition { Id = "t-ca", From = "c", Event = "最初の画面へ戻る", Effect = "画面Aを表示", To = "a" },
            ],
        };

        foreach (var svg in new[]
        {
            new StateMachineSvgRenderer().Render(ui),
            new StateMachineSvgRenderer().Render(ui, scopeTransitions: new HashSet<string> { "t-ac", "t-ca" }, entryTransitionId: "t-ac", highlightTransitions: new HashSet<string> { "t-ca" }),
        })
        {
            var pills = System.Text.RegularExpressions.Regex.Matches(svg, "<g class=\"pill\"><rect x=\"([-\\d.]+)\" y=\"([-\\d.]+)\" width=\"([\\d.]+)\" height=\"([\\d.]+)\"")
                .Select(m => Enumerable.Range(1, 4).Select(i => double.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray())
                .ToList();
            Assert.Contains("最終確認を表示", svg);
            Assert.Contains("画面Aを表示", svg);
            for (var i = 0; i < pills.Count; i++)
            {
                for (var j = i + 1; j < pills.Count; j++)
                {
                    var (p, q) = (pills[i], pills[j]);
                    var overlaps = p[0] < q[0] + q[2] && q[0] < p[0] + p[2] && p[1] < q[1] + q[3] && q[1] < p[1] + p[3];
                    Assert.False(overlaps, $"ラベルが重なっています: ({string.Join(", ", p)}) と ({string.Join(", ", q)})");
                }
            }
        }
    }

    [Fact]
    public void ClassDiagramRenderer_HandlesLongLabelsNegativeCoordsCyclicAggregationAndSelfRelations()
    {
        var renderer = new ClassDiagramSvgRenderer();
        var model = MakeModel(
            "cls",
            objects:
            [
                new BusinessObject
                {
                    Id = "a", Name = "オブジェクトA",
                    Relations =
                    [
                        new ObjectRelation { To = "a", Kind = "association", Label = "自己参照1" },
                        new ObjectRelation { To = "a", Kind = "association", Label = "自己参照2" },
                        new ObjectRelation { To = "b", Kind = "aggregation", Label = new string('長', 120) },
                    ],
                },
                new BusinessObject
                {
                    Id = "b", Name = "オブジェクトB",
                    Relations = [new ObjectRelation { To = "a", Kind = "composition", Label = "循環参照" }],
                },
            ],
            layout: new ClassDiagramLayout
            {
                Views = new()
                {
                    ["all"] = new ClassDiagramViewLayout
                    {
                        Nodes = new()
                        {
                            ["a"] = new NodeLayout { X = -50, Y = -20 },
                            ["b"] = new NodeLayout { X = 250, Y = 100 },
                        },
                    },
                },
            });

        var svg = renderer.Render(model);
        Assert.Contains("<svg ", svg);
        Assert.Contains("cd-dia-agg", svg);
        Assert.Contains("集約", svg);
        // 負座標に合わせて viewBox の開始 X が負側へ拡張されていること
        Assert.Contains("viewBox=\"-", svg);
    }

    [Fact]
    public void UseCaseDiagramRenderer_RendersBusinessAndSystemDiagrams()
    {
        var renderer = new UseCaseDiagramSvgRenderer();
        var model = MakeModel(
            "app",
            actors: [new Actor { Id = "u", Name = "利用者" }],
            tasks: [new BusinessTask { Id = "t1", Name = "登録", Kind = "user", Actor = "u", Outcomes = [new TaskOutcome { Id = "ok", Name = "完了" }] }],
            bucs:
            [
                new BusinessUseCase
                {
                    Id = "b1", Name = "業務1",
                    Nodes = [new BusinessNode { Id = "n1", Kind = "task", Task = "t1" }],
                },
            ],
            systems:
            [
                new SystemDefinition
                {
                    Id = "s1", Name = "システム1",
                    SystemUseCases = [new SystemUseCase { Id = "suc1", Name = "登録画面", Kind = "user", Refines = "t1" }],
                },
            ]);
        Assert.Contains("業務1", renderer.Render(model));
        Assert.Contains("登録画面", renderer.RenderSystem(model, model.Systems[0]));
    }

    [Fact]
    public void StateMachineRenderer_UncoveredTransitionUsesUncoveredMarker()
    {
        var ui = new UserInterface
        {
            Id = "ui",
            Name = "未確認遷移UI",
            InitialScreen = "s1",
            Screens =
            [
                new Screen { Id = "s1", Name = "画面1" },
                new Screen { Id = "s2", Name = "画面2" },
            ],
            Transitions =
            [
                new ScreenTransition { Id = "t-cov", From = "s1", Event = "進む", To = "s2" },
                new ScreenTransition { Id = "t-unc", From = "s2", Event = "戻る", To = "s1" },
            ],
        };

        var svg = new StateMachineSvgRenderer().Render(
            ui,
            scopeTransitions: new HashSet<string> { "t-cov", "t-unc" },
            entryTransitionId: "t-cov",
            coveredTransitions: new HashSet<string> { "t-cov" });

        Assert.Contains("class=\"fmunc\"", svg);
        Assert.Contains("fl-uncovered", svg);
        Assert.Contains("marker-end=\"url(#munc-ui__t-cov)\"", svg);
    }
}
