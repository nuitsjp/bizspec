using BizSpec.Core.Generation;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using System.Text.RegularExpressions;

namespace BizSpec.Tests;

public sealed class ConformanceTests
{
    [Fact]
    public void TwoSystemsYaml_ReusesLocalTransitionIdsWithoutSharingCoverage()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-conformance-" + Guid.NewGuid().ToString("N"));
        void Write(string file, string yaml)
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, yaml);
        }
        try
        {
            Write("bizspec.yaml", "schema_version: \"0.1\"\nname: Order and billing\n");
            Write("business/actors.yaml", "actors: [{ id: operator, name: Operator }]\n");
            Write("business/objects.yaml", "objects: []\n");
            foreach (var id in new[] { "order", "billing" })
            {
                Write($"business/tasks/{id}.yaml", $$"""
                    id: {{id}}
                    name: {{id}}
                    kind: service
                    actor: operator
                    outcomes:
                      - { id: done, name: Completed }
                    """);
                Write($"systems/{id}/system.yaml", $"id: {id}\nname: {id}\n");
                Write($"systems/{id}/use-cases/{id}-processing.yaml", $$"""
                    id: {{id}}-processing
                    kind: service
                    name: {{id}} processing
                    refines: {{id}}
                    nodes:
                      - { id: start, kind: start }
                      - { id: finish, kind: end, outcome: done }
                    transitions:
                      - { id: complete, from: start, to: finish }
                    scenarios:
                      - id: normal
                        name: Normal
                        outcome: done
                        path: [complete]
                        steps: [{ system: Complete processing }]
                    """);
            }
            var result = new ModelValidator().LoadAndValidate(root);
            Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
            var model = result.Model!;
            Assert.Equal(2, model.Systems.Count);
            foreach (var system in model.Systems)
            {
                var useCase = Assert.Single(system.SystemUseCases);
                var analysis = ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0]);
                Assert.Empty(analysis.Errors);
                Assert.Equal(new[] { "complete" }, analysis.ExecutedTransitions);
                var coverage = CoverageEvaluator.EvaluateSystemUseCase(model, system, useCase);
                Assert.Equal(1, coverage.TotalTransitions);
                Assert.Equal(1, coverage.CoveredTransitions);
                Assert.Equal(1, coverage.CoveredOutcomes);
            }
            model.Systems[1].SystemUseCases[0].Scenarios.Clear();
            Assert.Equal(0, CoverageEvaluator.EvaluateSystemUseCase(model, model.Systems[1], model.Systems[1].SystemUseCases[0]).CoveredTransitions);
            Assert.Equal(1, CoverageEvaluator.EvaluateSystemUseCase(model, model.Systems[0], model.Systems[0].SystemUseCases[0]).CoveredTransitions);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ParallelBranches_UseCausalPairsRegardlessOfInterleaving()
    {
        var flow = ParallelFlow();
        var scenario = flow.Scenarios[0];
        var first = ScenarioFlowAnalyzer.AnalyzeBusiness(flow, scenario);
        Assert.Empty(first.Errors);
        Assert.Equal(new[] { "begin", "stock", "credit", "stock-done", "credit-done", "finish" }, first.ExecutedTransitions);
        Assert.Equal(new[] { "done" }, first.EndNodes);
        Assert.Equal(new[] { "begin>credit", "begin>stock", "credit-done>finish", "credit>credit-done", "stock-done>finish", "stock>stock-done" },
            first.CausalPairs.Select(p => p.First + ">" + p.Second).Order(StringComparer.Ordinal));
        scenario.Path = ["begin", "credit", "credit-done", "stock", "stock-done", "finish"];
        var second = ScenarioFlowAnalyzer.AnalyzeBusiness(flow, scenario);
        Assert.Empty(second.Errors);
        Assert.Equal(first.CausalPairs.OrderBy(p => p.First).ThenBy(p => p.Second),
            second.CausalPairs.OrderBy(p => p.First).ThenBy(p => p.Second));
        var model = Model(flow);
        var coverage = CoverageEvaluator.EvaluateBusinessUseCase(model, flow);
        Assert.Equal(6, coverage.CoveredTransitions);
        Assert.Equal(6, coverage.CoveredPairs);
        Assert.Equal(0, coverage.UncoveredPairs);
        var svg = new BpmnSvgRenderer().Render(model, flow, second.ExecutedTransitions.ToHashSet());
        Assert.Equal(6, Regex.Matches(svg, "class=\"fl is-highlighted\"").Count);
        Assert.DoesNotContain("is-dimmed", svg);
    }

    [Fact]
    public void PrematureJoin_ProducesNoCoveredOrHighlightedTransitions()
    {
        var flow = ParallelFlow();
        flow.Scenarios[0].Path = ["begin", "stock", "stock-done", "finish"];
        var result = ScenarioFlowAnalyzer.AnalyzeBusiness(flow, flow.Scenarios[0]);
        Assert.Contains(result.Errors, e => e.Contains("並行合流 'join'") && e.Contains("credit-done"));
        Assert.Empty(result.ExecutedTransitions);
        var coverage = CoverageEvaluator.EvaluateBusinessUseCase(Model(flow), flow);
        Assert.Equal(0, coverage.CoveredTransitions);
        Assert.Equal(0, coverage.CoveredPairs);
        var validation = new ModelValidator().Validate(Model(flow));
        Assert.Contains(validation.Errors, e => e.Element == "scenario:complete" && e.Message.Contains("credit-done"));
    }

    [Fact]
    public void ApprovalReturnLoop_PreservesRepeatedTransitionsAndBothOutcomes()
    {
        var flow = new BusinessUseCase
        {
            Id = "approve", Name = "Approval",
            Nodes = [new() { Id = "start", Kind = "start" }, new() { Id = "review", Kind = "task", Task = "review" },
                new() { Id = "done", Kind = "end", Name = "Approved" }],
            Transitions = [new() { Id = "submit", From = "start", To = "review" },
                new() { Id = "revise", From = "review", To = "review", Outcome = "returned" },
                new() { Id = "approve", From = "review", To = "done", Outcome = "approved" }],
            Scenarios = [new() { Id = "resubmit", Name = "Resubmit", Path = ["submit", "revise", "revise", "approve"] }]
        };
        var analysis = ScenarioFlowAnalyzer.AnalyzeBusiness(flow, flow.Scenarios[0]);
        Assert.Empty(analysis.Errors);
        Assert.Equal(4, analysis.ExecutedTransitions.Count);
        Assert.Contains(("revise", "revise"), analysis.CausalPairs);
        Assert.Equal(new[] { "done" }, analysis.EndNodes);
        var coverage = CoverageEvaluator.EvaluateBusinessUseCase(Model(flow), flow);
        Assert.Equal(3, coverage.CoveredTransitions);
        Assert.Equal(3, coverage.CoveredPairs);
        Assert.Equal(1, coverage.UncoveredPairs); // direct submit>approve is not represented.
    }

    [Fact]
    public void ServiceRetry_ValidatesOutcomeAndSharesCoverageInterpretation()
    {
        var useCase = new SystemUseCase
        {
            Id = "charge", Kind = "service", Refines = "charge",
            Nodes = [new() { Id = "start", Kind = "start" }, new() { Id = "try", Kind = "decision" },
                new() { Id = "done", Kind = "end", Outcome = "paid" }],
            Transitions = [new() { Id = "begin", From = "start", To = "try" },
                new() { Id = "retry", From = "try", To = "try", Guard = "temporary failure" },
                new() { Id = "paid", From = "try", To = "done", Guard = "success" }],
            Scenarios = [new() { Id = "retry-success", Name = "Retry", Outcome = "paid", Path = ["begin", "retry", "paid"] }]
        };
        var system = new SystemDefinition { Id = "payment", SystemUseCases = [useCase] };
        var analysis = ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0]);
        Assert.Empty(analysis.Errors);
        Assert.Equal("paid", analysis.Outcome);
        Assert.Equal(new[] { "done" }, analysis.EndNodes);
        Assert.Equal(new[] { ("begin", "retry"), ("retry", "paid") }, analysis.CausalPairs);
        var model = Model(new BusinessUseCase());
        var coverage = CoverageEvaluator.EvaluateSystemUseCase(model, system, useCase);
        Assert.Equal(3, coverage.CoveredTransitions);
        Assert.Equal(2, coverage.CoveredPairs);
        useCase.Scenarios[0].Outcome = "failed";
        Assert.Contains(ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0]).Errors, e => e.Contains("一致しません"));
        Assert.Equal(0, CoverageEvaluator.EvaluateSystemUseCase(model, system, useCase).CoveredTransitions);
    }

    [Fact]
    public void SharedUi_GlobalInternalEventKeepsCurrentScreenAndUseCasesStayIndependent()
    {
        var ui = new UserInterface
        {
            Id = "portal", InitialScreen = "home",
            Transitions = [new() { Id = "open", From = "home", To = "form" },
                new() { Id = "help", From = "*", To = "*" }, new() { Id = "save", From = "form", To = "done" }]
        };
        var useCase = new SystemUseCase
        {
            Id = "entry", Kind = "user", Ui = "portal", Entry = "open", Scope = ["open", "help", "save"],
            Scenarios = [new() { Id = "with-help", Name = "Help", Outcome = "saved", Path = ["open", "help", "save"] }]
        };
        var analysis = ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0], ui);
        Assert.Empty(analysis.Errors);
        Assert.Equal(new[] { "done" }, analysis.EndNodes);
        Assert.Equal(3, analysis.ExecutedTransitions.Count);
        // 同一画面にとどまる内部遷移を挟んでも、前後の画面間遷移の 1-switch ペアを引き継ぐ
        Assert.Equal(new[] { ("open", "save") }, analysis.CausalPairs);
        // 画面内自己遷移を挟んだ場合も同様に引き継ぎ、ローカル遷移（*→画面）で移動した場合はリセットする
        ui.Transitions.Add(new() { Id = "edit", From = "form", To = "form" });
        ui.Transitions.Add(new() { Id = "jump", From = "*", To = "form" });
        useCase.Scope.Add("edit");
        useCase.Scope.Add("jump");
        useCase.Scenarios[0].Path = ["open", "edit", "save"];
        Assert.Equal(new[] { ("open", "save") }, ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0], ui).CausalPairs);
        useCase.Scenarios[0].Path = ["open", "jump", "save"];
        Assert.Empty(ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0], ui).CausalPairs);
        var other = new SystemUseCase { Id = "browse", Kind = "user", Ui = "portal", Entry = "open", Scope = ["open"] };
        var otherScenario = new SystemScenario { Path = ["open"], Outcome = "opened" };
        Assert.Equal(new[] { "form" }, ScenarioFlowAnalyzer.AnalyzeSystem(other, otherScenario, ui).EndNodes);
        useCase.Scenarios[0].Path = ["open", "help", "open"];
        var broken = ScenarioFlowAnalyzer.AnalyzeSystem(useCase, useCase.Scenarios[0], ui);
        Assert.Contains(broken.Errors, e => e.Contains("'open' (→form)") && e.Contains("連続していません"));
    }

    [Fact]
    public void CrossActorApprovalReturnYaml_ValidatesSchemaCoverageStatesAndHtml()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-approval-" + Guid.NewGuid().ToString("N"));
        void Write(string file, string yaml)
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, yaml);
        }
        try
        {
            Write("bizspec.yaml", "schema_version: \"0.1\"\nname: Expense approval\n");
            Write("business/actors.yaml", """
                actors:
                  - { id: applicant, name: 申請者 }
                  - { id: approver, name: 承認者 }
                """);
            Write("business/objects.yaml", """
                objects:
                  - id: expense-request
                    name: 経費申請
                    state_axes:
                      - id: status
                        name: 審査状態
                        states:
                          - { id: submitted, name: 申請済 }
                          - { id: returned, name: 差戻し }
                          - { id: approved, name: 承認済 }
                """);
            Write("business/tasks/submit-expense.yaml", """
                id: submit-expense
                name: 申請を提出する
                kind: manual
                actor: applicant
                objects:
                  - object: expense-request
                    access: [create, update]
                outcomes:
                  - id: submitted
                    name: 提出完了
                    state_changes:
                      - { object: expense-request, axis: status, state: submitted }
                """);
            Write("business/tasks/review-expense.yaml", """
                id: review-expense
                name: 申請を承認審査する
                kind: manual
                actor: approver
                objects:
                  - object: expense-request
                    access: [read, update]
                    precondition_states:
                      - { axis: status, state: submitted }
                outcomes:
                  - id: approved
                    name: 承認
                    state_changes:
                      - { object: expense-request, axis: status, state: approved }
                  - id: returned
                    name: 差戻し
                    state_changes:
                      - { object: expense-request, axis: status, state: returned }
                """);
            Write("business/use-cases/approve-expense.yaml", """
                id: approve-expense
                name: 経費申請の承認業務
                nodes:
                  - { id: start, kind: start }
                  - { id: submit, kind: task, task: submit-expense }
                  - { id: review, kind: task, task: review-expense }
                  - { id: approved-end, kind: end, name: 承認完了 }
                transitions:
                  - { id: begin, from: start, to: submit }
                  - { id: to-review, from: submit, outcome: submitted, to: review }
                  - { id: return-to-applicant, from: review, outcome: returned, to: submit }
                  - { id: finish-approved, from: review, outcome: approved, to: approved-end }
                scenarios:
                  - id: direct-approval
                    name: 一回で承認
                    path: [begin, to-review, finish-approved]
                  - id: resubmit-approval
                    name: 差戻し後に再申請して承認
                    path: [begin, to-review, return-to-applicant, to-review, finish-approved]
                """);

            var result = new ModelValidator().LoadAndValidate(root);
            Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
            var model = result.Model!;
            var buc = Assert.Single(model.BusinessUseCases);
            var coverage = CoverageEvaluator.EvaluateBusinessUseCase(model, buc);
            Assert.Equal(4, coverage.TotalTransitions);
            Assert.Equal(4, coverage.CoveredTransitions);
            Assert.Equal(4, coverage.CoveredPairs);
            Assert.Equal(0, coverage.UncoveredPairs);

            var html = new SingleFileHtmlBuilder().BuildDocument(model, isDevMode: false);
            Assert.Contains("経費申請（審査状態：申請済）", html);
            Assert.Contains("経費申請（審査状態：差戻し）", html);
            Assert.Contains("経費申請（審査状態：承認済）", html);
            Assert.Contains("申請者", html);
            Assert.Contains("承認者", html);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ParallelAndSharedUiAndRetryYaml_ValidatesEndToEndAndDeduplicatesSharedCoverage()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-e2e-" + Guid.NewGuid().ToString("N"));
        void Write(string file, string yaml)
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, yaml);
        }
        try
        {
            Write("bizspec.yaml", "schema_version: \"0.1\"\nname: Fulfillment\n");
            Write("business/actors.yaml", "actors: [{ id: clerk, name: 担当者 }]\n");
            Write("business/objects.yaml", "objects: [{ id: order, name: 受注 }]\n");
            Write("business/tasks/check-stock.yaml", """
                id: check-stock
                name: 在庫確認
                kind: user
                actor: clerk
                outcomes: [{ id: ok, name: 確保済 }]
                """);
            Write("business/tasks/check-credit.yaml", """
                id: check-credit
                name: 与信確認
                kind: service
                actor: clerk
                outcomes: [{ id: ok, name: 承認済 }]
                """);
            Write("business/tasks/confirm-order.yaml", """
                id: confirm-order
                name: 受注確定
                kind: user
                actor: clerk
                outcomes: [{ id: ok, name: 確定 }]
                """);
            Write("business/use-cases/fulfill.yaml", """
                id: fulfill
                name: 受注充足
                nodes:
                  - { id: s, kind: start }
                  - { id: fk, kind: fork }
                  - { id: st, kind: task, task: check-stock }
                  - { id: cr, kind: task, task: check-credit }
                  - { id: jn, kind: join }
                  - { id: cf, kind: task, task: confirm-order }
                  - { id: e, kind: end, name: 完了 }
                transitions:
                  - { id: t-start, from: s, to: fk }
                  - { id: t-st, from: fk, to: st }
                  - { id: t-cr, from: fk, to: cr }
                  - { id: t-st-ok, from: st, outcome: ok, to: jn }
                  - { id: t-cr-ok, from: cr, outcome: ok, to: jn }
                  - { id: t-cf, from: jn, to: cf }
                  - { id: t-end, from: cf, outcome: ok, to: e }
                scenarios:
                  - id: normal
                    name: 並行完了
                    path: [t-start, t-st, t-cr, t-st-ok, t-cr-ok, t-cf, t-end]
                """);
            Write("systems/oms/system.yaml", "id: oms\nname: 受注管理\n");
            Write("systems/oms/ui/portal.yaml", """
                id: portal
                name: 受注ポータル
                initial_screen: list
                screens:
                  - { id: list, name: 一覧 }
                  - { id: detail, name: 詳細 }
                transitions:
                  - { id: open-detail, from: list, to: detail, event: 受注を開く }
                  - { id: refresh, from: "*", to: "*", event: 再読込 }
                  - { id: reserve, from: detail, to: detail, event: 在庫引当 }
                  - { id: confirm, from: detail, to: list, event: 確定する }
                """);
            Write("systems/oms/use-cases/check-stock.yaml", """
                id: check-stock
                kind: user
                refines: check-stock
                name: 在庫確認画面操作
                ui: portal
                scope: [open-detail, refresh, reserve]
                entry: open-detail
                scenarios:
                  - id: s1
                    name: 在庫を引当てる
                    outcome: ok
                    path: [open-detail, refresh, reserve]
                    steps: [{ actor: 一覧から開いて引当てる }]
                """);
            Write("systems/oms/use-cases/confirm-order.yaml", """
                id: confirm-order
                kind: user
                refines: confirm-order
                name: 受注確定画面操作
                ui: portal
                scope: [open-detail, confirm]
                entry: open-detail
                scenarios:
                  - id: s1
                    name: 受注を確定する
                    outcome: ok
                    path: [open-detail, confirm]
                    steps: [{ actor: 一覧から開いて確定する }]
                """);
            Write("systems/oms/use-cases/check-credit.yaml", """
                id: check-credit
                kind: service
                refines: check-credit
                name: 与信照会サービス
                nodes:
                  - { id: start, kind: start }
                  - { id: call, kind: action, name: 外部与信照会, description: 外部 API へ照会する }
                  - { id: judge, kind: decision, name: 応答判定 }
                  - { id: done, kind: end, outcome: ok }
                transitions:
                  - { id: t1, from: start, to: call }
                  - { id: t2, from: call, to: judge }
                  - { id: retry, from: judge, guard: 一時障害, to: call }
                  - { id: pass, from: judge, guard: 正常, to: done }
                scenarios:
                  - id: retry-then-pass
                    name: 再試行後に承認
                    outcome: ok
                    path: [t1, t2, retry, t2, pass]
                    steps: [{ system: 一時障害後に再試行して承認する }]
                """);

            var result = new ModelValidator().LoadAndValidate(root);
            Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
            var model = result.Model!;
            var product = CoverageEvaluator.EvaluateProductCoverage(model);
            // BUC(7) + shared UI transitions deduplicated(4: open-detail, refresh, reserve, confirm) + service(4) = 15
            Assert.Equal(15, product.TotalTransitions);
            Assert.Equal(15, product.CoveredTransitions);

            var html = new SingleFileHtmlBuilder().BuildDocument(model, isDevMode: false);
            Assert.Contains("data-tid=\"retry\"", html);
            Assert.Contains("受注ポータル", html);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static BusinessUseCase ParallelFlow() => new()
    {
        Id = "fulfill", Name = "Fulfill",
        Nodes = [new() { Id = "start", Kind = "start" }, new() { Id = "fork", Kind = "fork" },
            new() { Id = "stock", Kind = "task", Task = "stock" }, new() { Id = "credit", Kind = "task", Task = "credit" },
            new() { Id = "join", Kind = "join" }, new() { Id = "done", Kind = "end", Name = "Ready" }],
        Transitions = [new() { Id = "begin", From = "start", To = "fork" },
            new() { Id = "stock", From = "fork", To = "stock" }, new() { Id = "credit", From = "fork", To = "credit" },
            new() { Id = "stock-done", From = "stock", To = "join", Outcome = "ok" },
            new() { Id = "credit-done", From = "credit", To = "join", Outcome = "ok" },
            new() { Id = "finish", From = "join", To = "done" }],
        Scenarios = [new() { Id = "complete", Name = "Complete", Path = ["begin", "stock", "credit", "stock-done", "credit-done", "finish"] }]
    };

    private static BizSpecModel Model(BusinessUseCase flow) => new()
    {
        Manifest = new() { Name = "Independent examples", SchemaVersion = "0.1" },
        Actors = [new() { Id = "staff", Name = "Staff" }], Objects = [],
        Tasks = new[] { "stock", "credit", "review" }.Select(id => new BusinessTask
        {
            Id = id, Name = id, Actor = "staff", Kind = "manual",
            Outcomes = id == "review" ? [new() { Id = "approved", Name = "Approved" }, new() { Id = "returned", Name = "Returned" }]
                : [new() { Id = "ok", Name = "Complete" }]
        }).ToList(),
        BusinessUseCases = [flow], Systems = []
    };

    [Fact]
    public void UiAndProductCoverage_IncludesUnscopedTransitionsAndSeparatesLayers()
    {
        var ui = new UserInterface
        {
            Id = "portal",
            Name = "ポータル",
            InitialScreen = "home",
            Screens =
            [
                new() { Id = "home", Name = "ホーム" },
                new() { Id = "form", Name = "入力" },
                new() { Id = "orphan", Name = "未使用画面" },
            ],
            Transitions =
            [
                new() { Id = "open", From = "home", To = "form", Event = "開く" },
                new() { Id = "back", From = "form", To = "home", Event = "戻る" },
                new() { Id = "unscoped-nav", From = "*", To = "orphan", Event = "未使用へ" },
            ],
        };
        var suc = new SystemUseCase
        {
            Id = "entry",
            Kind = "user",
            Name = "入力操作",
            Refines = "t1",
            Ui = "portal",
            Scope = ["open", "back"],
            Entry = "open",
            Scenarios =
            [
                new() { Id = "s1", Name = "往復", Outcome = "ok", Path = ["open", "back"] },
            ],
        };
        var sys = new SystemDefinition
        {
            Id = "sys1",
            Name = "業務システム",
            UserInterfaces = [ui],
            SystemUseCases = [suc],
        };
        var buc = new BusinessUseCase
        {
            Id = "buc1",
            Name = "受付業務",
            Nodes =
            [
                new() { Id = "st", Kind = "start" },
                new() { Id = "n1", Kind = "task", Task = "t1" },
                new() { Id = "ed", Kind = "end", Name = "完了" },
            ],
            Transitions =
            [
                new() { Id = "b1", From = "st", To = "n1" },
                new() { Id = "b2", From = "n1", To = "ed", Outcome = "ok" },
            ],
            Scenarios = [new() { Id = "bs1", Name = "正常", Path = ["b1", "b2"] }],
        };
        var model = new BizSpecModel
        {
            Manifest = new() { SchemaVersion = "0.1", Name = "Test" },
            Actors = [new() { Id = "staff", Name = "担当者" }],
            Objects = [],
            Tasks = [new() { Id = "t1", Name = "入力", Kind = "user", Actor = "staff", Outcomes = [new() { Id = "ok", Name = "完了" }] }],
            BusinessUseCases = [buc],
            Systems = [sys],
        };

        var uiCov = CoverageEvaluator.EvaluateUserInterface(model, sys, ui);
        Assert.Equal(2, uiCov.Coverage.CoveredTransitions);
        Assert.Equal(3, uiCov.Coverage.TotalTransitions);
        Assert.Single(uiCov.UnscopedTransitions, t => t.Id == "unscoped-nav");
        Assert.Single(uiCov.UnscopedScreens, s => s.Id == "orphan");

        var prod = CoverageEvaluator.EvaluateProductCoverage(model);
        Assert.Equal(4, prod.CoveredTransitions);
        Assert.Equal(5, prod.TotalTransitions);
        Assert.Equal(2, prod.BusinessLayer.CoveredTransitions);
        Assert.Equal(2, prod.BusinessLayer.TotalTransitions);
        Assert.Equal(2, prod.SystemLayer.CoveredTransitions);
        Assert.Equal(3, prod.SystemLayer.TotalTransitions);
    }

    [Fact]
    public void InitialStateAndPreconditionState_CountTowardStateReachability()
    {
        var model = new BizSpecModel
        {
            Manifest = new() { SchemaVersion = "0.1", Name = "StateReach" },
            Actors = [new() { Id = "staff", Name = "担当者" }],
            Objects =
            [
                new()
                {
                    Id = "req",
                    Name = "申請",
                    StateAxes =
                    [
                        new()
                        {
                            Id = "status",
                            Name = "状態",
                            InitialState = "draft",
                            States =
                            [
                                new() { Id = "draft", Name = "下書き" },
                                new() { Id = "submitted", Name = "申請済み" },
                                new() { Id = "approved", Name = "承認済み" },
                            ],
                        },
                    ],
                },
            ],
            Tasks =
            [
                new()
                {
                    Id = "submit",
                    Name = "申請する",
                    Kind = "manual",
                    Actor = "staff",
                    Objects = [new() { Object = "req", Access = ["create", "update"] }],
                    Outcomes =
                    [
                        new()
                        {
                            Id = "ok",
                            Name = "申請完了",
                            StateChanges = [new() { Object = "req", Axis = "status", State = "submitted" }],
                        },
                    ],
                },
                new()
                {
                    Id = "approve",
                    Name = "承認する",
                    Kind = "manual",
                    Actor = "staff",
                    Objects =
                    [
                        new()
                        {
                            Object = "req",
                            Access = ["read", "update"],
                            PreconditionStates = [new() { Axis = "status", State = "submitted" }],
                        },
                    ],
                    Outcomes =
                    [
                        new()
                        {
                            Id = "ok",
                            Name = "承認",
                            StateChanges = [new() { Object = "req", Axis = "status", State = "approved" }],
                        },
                    ],
                },
            ],
            BusinessUseCases =
            [
                new()
                {
                    Id = "flow",
                    Name = "申請承認",
                    Nodes =
                    [
                        new() { Id = "s", Kind = "start" },
                        new() { Id = "t1", Kind = "task", Task = "submit" },
                        new() { Id = "t2", Kind = "task", Task = "approve" },
                        new() { Id = "e", Kind = "end", Name = "完了" },
                    ],
                    Transitions =
                    [
                        new() { Id = "tr1", From = "s", To = "t1" },
                        new() { Id = "tr2", From = "t1", To = "t2", Outcome = "ok" },
                        new() { Id = "tr3", From = "t2", To = "e", Outcome = "ok" },
                    ],
                    Scenarios = [new() { Id = "sc1", Name = "正常", Path = ["tr1", "tr2", "tr3"] }],
                },
            ],
            Systems = [],
        };

        var cross = CoverageEvaluator.EvaluateBusinessCrossCoverage(model);
        Assert.Equal(3, cross.TotalStates);
        Assert.Equal(3, cross.CoveredStates);
        Assert.Contains(cross.ObjectStates, s => s.StateName == "下書き" && s.IsInitial && s.Covered);
    }
}
