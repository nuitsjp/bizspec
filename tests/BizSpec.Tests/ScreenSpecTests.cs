using BizSpec.Yaml.Editing;
using BizSpec.Document;
using BizSpec.Yaml.Loading;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using static BizSpec.Tests.ViewerHtml;

namespace BizSpec.Tests;

public sealed class ScreenSpecTests : IDisposable
{
    private const string PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";
    // 生の文字列の改行はソースファイルの改行コードに従うため、LF にそろえてから一部を書き換える
    private static readonly string FormSpec = """
        id: form
        image: form.png
        items:
          - id: order-no
            name: 受注番号
            kind: display
            control: ラベル
            object: order
            attribute: 番号
            type: 文字列
            length: 10
          - id: amount
            name: 金額
            kind: input
            control: テキストボックス
            object: order
            attribute: 金額
            type: 数値
            length: "9"
            required: true
            initial: 0
            validations:
              - id: range
                rule: 1以上の整数であること
                message: amount-range
          - id: lines
            name: 明細
            kind: display
            control: 表
            items:
              - id: product
                name: 商品
                kind: display
                object: order
                attribute: 登録日
          - id: submit
            name: 確定ボタン
            kind: action
            control: ボタン
            transitions: [confirm, refresh, reject]
        messages:
          - id: amount-range
            text: 金額は1以上で入力してください。
            condition: 金額が0以下のとき
        """.ReplaceLineEndings("\n");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bizspec-screen-" + Guid.NewGuid().ToString("N"));

    public ScreenSpecTests()
    {
        Write("bizspec.yaml", "schema_version: \"0.1\"\nname: Orders\n");
        Write("business/actors.yaml", "actors: [{ id: clerk, name: 担当者 }]\n");
        Write("business/objects.yaml", """
            objects:
              - id: record
                name: 記録
                attributes: [{ name: 登録日 }]
              - id: order
                name: 受注
                extends: record
                attributes: [{ name: 番号 }, { name: 金額 }]
            """);
        Write("business/tasks/enter-order.yaml", """
            id: enter-order
            name: 受注入力
            kind: user
            actor: clerk
            outcomes: [{ id: ok, name: 入力済 }]
            """);
        Write("systems/oms/system.yaml", "id: oms\nname: 受注管理\n");
        Write("systems/oms/ui/portal.yaml", """
            id: portal
            name: 受注ポータル
            initial_screen: list
            screens:
              - { id: list, name: 一覧 }
              - { id: form, name: 受注入力画面, description: 受注を入力する。 }
            transitions:
              - { id: open-form, from: list, to: form, event: 新規作成 }
              - { id: refresh, from: "*", to: "*", event: 再読込 }
              - { id: confirm, from: form, to: list, event: 確定する, effect: 受注を保存 }
              - { id: reject, from: form, to: form, event: "確定する [入力エラー]", effect: メッセージを表示 }
            """);
        Write("systems/oms/use-cases/enter-order.yaml", """
            id: enter-order
            kind: user
            refines: enter-order
            name: 受注入力操作
            summary: 受注を入力して確定する。
            ui: portal
            scope: [open-form, reject, confirm]
            entry: open-form
            scenarios:
              - id: retry
                name: 入力エラーから確定
                outcome: ok
                path: [open-form, reject, confirm]
                inputs:
                  - transition: reject
                    values:
                      # 数値は引用符で囲まなくても入力値として書ける
                      - { item: amount, value: 0, violates: range }
                  - transition: confirm
                    values:
                      - { item: amount, value: 1200 }
            """);
        Write("systems/oms/ui/portal/form.yaml", FormSpec);
        File.WriteAllBytes(Path.Combine(_root, "systems/oms/ui/portal/form.png"), Convert.FromBase64String(PngBase64));
    }

    public void Dispose()
    {
        TemporaryFolder.Delete(_root);
    }

    private void Write(string file, string yaml)
    {
        var path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, yaml);
    }

    [Fact]
    public void DuplicateTransitionInAnExcludedPairIsReportedWithoutEvaluatingAnInvalidGraph()
    {
        const string file = "systems/oms/ui/portal.yaml";
        Write(file, File.ReadAllText(Path.Combine(_root, file)) + """

              - { id: refresh, from: list, to: form, event: 重複 }
            excluded_pairs:
              - { first: open-form, second: confirm, reason: 検査対象外 }
            """);

        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.Contains(result.Errors, e => e.FilePath == file && e.Message.Contains("画面遷移 ID 'refresh' が重複"));
    }

    [Fact]
    public void RevalidationReflectsRemovedUseCasesAndRecomputesInputCoverage()
    {
        Write("systems/oms/ui/portal/form.yaml", FormSpec.Replace("message: amount-range",
            "message: amount-range\n        excluded: 対象外"));
        var first = YamlModelValidator.LoadAndValidate(_root);
        Assert.Contains(first.Warnings, warning => warning.Element == "item:amount" && warning.Message.Contains("retry"));
        var model = first.Model!;
        Assert.Single(model.SystemUseCases);
        Assert.Equal(1, CoverageEvaluator.EvaluateInputValidationCoverage(model).Covered);

        model.Systems.Single().SystemUseCases.Clear();
        var next = new ModelValidator().Validate(model);
        Assert.True(next.IsValid);
        Assert.Empty(model.SystemUseCases);
        Assert.DoesNotContain(next.Warnings, warning => warning.Message.Contains("retry"));
        Assert.Equal(1, CoverageEvaluator.EvaluateInputValidationCoverage(model).Excluded);
        Assert.Equal(0, CoverageEvaluator.EvaluateProductCoverage(model).SystemLayer.CoveredTransitions);
    }

    [Fact]
    public void RevalidationUsesTheContainingSystemForScreenReferences()
    {
        Write("layouts/screens.yaml", """
            items:
              - {system: oms, ui: portal, screen: form, item: product, x: 20, y: 70}
            """);
        var model = YamlModelValidator.LoadAndValidate(_root).Model!;
        model.Systems.Single().Id = "new-system";
        model.ScreenLayout!.Items.Single().System = "new-system";

        var result = new ModelValidator().Validate(model);
        Assert.True(result.IsValid, string.Join("\n", result.Errors));
        var html = new SingleFileHtmlBuilder().BuildDocument(model, isDevMode: false);
        Assert.Contains("#/systems/new-system/ui/portal/screens/form?anchor=item-product", html);
        Assert.Contains("#/systems/new-system/use-cases/enter-order", html);
        Assert.DoesNotContain("#/systems/oms/", html);
    }

    [Fact]
    public void ScreenLayoutLoadsNestedItemPositionsAndRendersLinks()
    {
        Write("layouts/screens.yaml", """
            items:
              - {system: oms, ui: portal, screen: form, item: product, x: 10.25, y: 90}
              - {system: oms, ui: portal, screen: form, item: amount, x: 70, y: 35}
            """);

        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join("\n", result.Errors));
        Assert.Contains("layouts/screens.yaml", result.Model!.FileVersions.Keys);
        Assert.Equal(10.25, result.Model.ScreenLayout!.Items[0].X);

        var html = new SingleFileHtmlBuilder().BuildDocument(result.Model, isDevMode: false);
        Assert.Contains("data-screen-item=\"item-product\" style=\"left:10.25%;top:90%\"", html);
        Assert.Contains("#/systems/oms/ui/portal/screens/form?anchor=item-product", html);
        Assert.Contains("data-screen-item-detail=\"item-amount\"", html);
        Assert.Contains("#/systems/oms/use-cases/enter-order/scenarios/retry\"", html);
    }

    [Theory]
    [InlineData("  - {system: oms, ui: portal, screen: form, item: none, x: 1, y: 1}")]
    [InlineData("  - {system: oms, ui: portal, screen: form, item: amount, x: 101, y: 1}")]
    [InlineData("  - {system: oms, ui: portal, screen: form, item: amount, x: 0, y: 100}\n" +
                "  - {system: oms, ui: portal, screen: form, item: amount, x: 1, y: 1}")]
    public void ScreenLayoutRejectsInvalidReferencesCoordinatesAndDuplicateItems(string entries)
    {
        Write("layouts/screens.yaml", "items:\n" + entries + "\n");

        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.Contains(result.Errors, error => error.FilePath == "layouts/screens.yaml");
    }

    [Fact]
    public void ValidScreenSpec_LoadsNestedItemsImageAndRendersPage()
    {
        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var ui = Assert.Single(result.Model!.UserInterfaces);
        var spec = Assert.Single(ui.ScreenSpecs);
        Assert.Equal("systems/oms/ui/portal/form.yaml", spec.SourceFile);
        Assert.Equal("image/png", spec.ImageData!.MediaType);
        Assert.Equal(Convert.FromBase64String(PngBase64), spec.ImageData.Content);
        Assert.Equal("10", spec.Items[0].Length);
        Assert.Equal(["order-no", "amount", "lines", "product", "submit"], spec.AllItems().Select(i => i.Id));

        var html = new SingleFileHtmlBuilder().BuildDocument(result.Model!, isDevMode: false);
        Assert.Contains("data-route=\"/systems/oms/ui/portal/screens/form\" data-parent-route=\"/systems/oms/ui/portal\"", html);
        Assert.Contains("data-route=\"/systems/oms/ui/portal/screens/list\"", html);
        Assert.Contains("<a href=\"#/systems/oms/ui/portal/screens/form\">受注入力画面</a>", html);
        // サイドメニューでは画面遷移の下に画面を一覧する
        Assert.Contains("data-nav-tree=\"ui:oms:portal\"", html);
        Assert.Contains("<a class=\"nav-link nav-item-scenario\" data-nav-route=\"/systems/oms/ui/portal/screens/form\" href=\"#/systems/oms/ui/portal/screens/form\">受注入力画面</a>", html);
        Assert.Contains($"src=\"data:image/png;base64,{PngBase64}\"", html);
        var page = PageHtml(html, "/systems/oms/ui/portal/screens/form");
        Assert.Contains("<span class=\"nowrap\">3-1</span>", page);
        Assert.Contains("<a href=\"#/business/objects/order\">受注</a>", page);
        Assert.Contains($"href=\"#/business/objects/order?anchor={Uri.EscapeDataString("attribute-金額")}\">金額</a>", page);
        Assert.Contains($"href=\"#/business/objects/record?anchor={Uri.EscapeDataString("attribute-登録日")}\">登録日</a>", page);
        Assert.Contains("必須", page);
        Assert.Contains("1以上の整数であること", page);
        Assert.DoesNotContain("（range）", page);
        Assert.Contains("メッセージ「金額は1以上で入力してください。」", page);
        Assert.DoesNotContain("amount-range", page);
        Assert.Contains("金額が0以下のとき", page);
        Assert.Contains("確定ボタン", page);
        Assert.Contains("受注を保存", page);
        Assert.Contains("再読込", page);
        Assert.Contains("<a href=\"#/systems/oms/use-cases/enter-order\">受注入力操作</a>", page);
        Assert.Contains("この画面の画面仕様は未記述です。", PageHtml(html, "/systems/oms/ui/portal/screens/list"));
    }

    [Fact]
    public void DevMode_EmitsEditPathsForNestedItemsAndPatcherSavesThem()
    {
        var model = YamlModelValidator.LoadAndValidate(_root).Model!;
        var html = new SingleFileHtmlBuilder().BuildDocument(model, isDevMode: true);
        var nestedPath = "[&quot;items&quot;,&quot;id=lines&quot;,&quot;items&quot;,&quot;id=product&quot;,&quot;name&quot;]";
        Assert.Contains($"data-edit-file=\"systems/oms/ui/portal/form.yaml\" data-edit-path=\"{nestedPath}\"", html);

        Assert.True(YamlSchemaValidator.IsKnownModelFile("systems/oms/ui/portal/form.yaml"));
        var file = Path.Combine(_root, "systems/oms/ui/portal/form.yaml");
        var patcher = new YamlTextPatcher();
        var rename = patcher.ApplyEdit(_root, new YamlEditRequest(
            "systems/oms/ui/portal/form.yaml", ["items", "id=lines", "items", "id=product", "name"], "商品名",
            FileRevision.Hash(File.ReadAllText(file))));
        Assert.True(rename.Success, rename.ErrorMessage);
        var insert = patcher.ApplyEdit(_root, new YamlEditRequest(
            "systems/oms/ui/portal/form.yaml", ["items", "id=lines", "items", "id=product", "control"], "ラベル",
            rename.NewVersion));
        Assert.True(insert.Success, insert.ErrorMessage);

        var reloaded = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(reloaded.IsValid, string.Join(Environment.NewLine, reloaded.Errors));
        var product = reloaded.Model!.UserInterfaces[0].ScreenSpecs[0].Items[2].Items[0];
        Assert.Equal("商品名", product.Name);
        Assert.Equal("ラベル", product.Control);
    }

    [Fact]
    public void SemanticErrors_AreReportedWithFileAndItem()
    {
        Write("systems/oms/ui/portal/form.yaml", FormSpec
            .Replace("attribute: 金額", "attribute: 単価")
            .Replace("object: order\n        attribute: 登録日", "object: customer")
            .Replace("message: amount-range", "message: missing-message")
            .Replace("transitions: [confirm, refresh, reject]", "transitions: [open-form, unknown]")
            .Replace("  - id: submit", "  - id: amount\n    name: 重複\n    kind: display\n  - id: submit"));
        Write("systems/oms/ui/portal/detail.yaml", "id: detail\nitems: [{ id: x, name: X, kind: display }]\n");

        var errors = YamlModelValidator.LoadAndValidate(_root).Errors;
        const string form = "systems/oms/ui/portal/form.yaml";
        Assert.Contains(errors, e => e.FilePath == form && e.Element == "item:amount" && e.Message.Contains("属性 '単価'"));
        Assert.Contains(errors, e => e.FilePath == form && e.Element == "item:product" && e.Message.Contains("'customer'"));
        Assert.Contains(errors, e => e.FilePath == form && e.Element == "item:amount" && e.Message.Contains("'missing-message'"));
        Assert.Contains(errors, e => e.FilePath == form && e.Element == "item:submit" && e.Message.Contains("'open-form' の遷移元"));
        Assert.Contains(errors, e => e.FilePath == form && e.Element == "item:submit" && e.Message.Contains("'unknown'"));
        Assert.Contains(errors, e => e.FilePath == form && e.Element == "item:amount" && e.Message.Contains("重複"));
        Assert.Contains(errors, e => e.FilePath == "systems/oms/ui/portal/detail.yaml" && e.Message.Contains("対応する画面"));
    }

    [Fact]
    public void LoaderErrors_ReportMissingImageOrphanDirectoryAndDuplicateAttribute()
    {
        File.Delete(Path.Combine(_root, "systems/oms/ui/portal/form.png"));
        Write("systems/oms/ui/kiosk/top.yaml", "id: top\nitems: [{ id: x, name: X, kind: display }]\n");
        Write("business/objects.yaml", "objects: [{ id: order, name: 受注, attributes: [{ name: 番号 }, { name: 番号 }] }]\n");

        var errors = YamlModelValidator.LoadAndValidate(_root).Errors;
        Assert.Contains(errors, e => e.FilePath == "systems/oms/ui/portal/form.yaml" && e.Element == "image" && e.Message.Contains("見つかりません"));
        Assert.Contains(errors, e => e.FilePath == "systems/oms/ui/kiosk" && e.Message.Contains("kiosk.yaml"));

        File.WriteAllBytes(Path.Combine(_root, "systems/oms/ui/portal/form.png"), Convert.FromBase64String(PngBase64));
        Directory.Delete(Path.Combine(_root, "systems/oms/ui/kiosk"), recursive: true);
        errors = YamlModelValidator.LoadAndValidate(_root).Errors;
        Assert.Contains(errors, e => e.FilePath == "business/objects.yaml" && e.Message.Contains("属性名 '番号' が重複"));

        // ユーザーインターフェースのファイルがスキーマ違反のときは、画面仕様のディレクトリーの所有者がないとは言わない
        Write("systems/oms/ui/portal.yaml", "id: portal\nname: 受注ポータル\nunknown: x\n");
        errors = YamlModelValidator.LoadAndValidate(_root).Errors;
        Assert.Contains(errors, e => e.FilePath == "systems/oms/ui/portal.yaml");
        Assert.DoesNotContain(errors, e => e.Message.Contains("に対応するユーザーインターフェース"));
    }

    [Fact]
    public void LoaderErrors_ReportScreenSpecDirectoryDifferingOnlyInCase()
    {
        // 大文字と小文字を区別しないファイルシステムでも名前を変えられるよう、別名を経由する
        var uiDir = Path.Combine(_root, "systems/oms/ui");
        Directory.Move(Path.Combine(uiDir, "portal"), Path.Combine(uiDir, "portal-tmp"));
        Directory.Move(Path.Combine(uiDir, "portal-tmp"), Path.Combine(uiDir, "Portal"));

        var errors = YamlModelValidator.LoadAndValidate(_root).Errors;
        Assert.Contains(errors, e => e.FilePath == "systems/oms/ui/Portal" && e.Message.Contains("'Portal.yaml'"));
    }

    [Fact]
    public void ScenarioInputs_AreResolvedToScreenItemsAndLinkedToValidations()
    {
        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var ui = result.Model!.UserInterfaces[0];
        var sc = result.Model.SystemUseCases[0].Scenarios[0];
        var inputs = ScenarioInputAnalyzer.Analyze(sc, ui).Inputs;
        Assert.Equal([("form", "amount", "range"), ("form", "amount", (string?)null)],
            inputs.Select(x => (x.ScreenId, x.Item.Id, x.Violates?.Id)));

        var html = new SingleFileHtmlBuilder().BuildDocument(result.Model, isDevMode: false);
        var scenarioPage = PageHtml(html, "/systems/oms/use-cases/enter-order/scenarios/retry");
        // 手順（画面と操作）の表：path の画面遷移ごとに、その時点の画面・入力値・操作の画面項目・システムの振る舞い・遷移先を並べる
        Assert.Contains("<h2>手順（画面と操作）</h2>", scenarioPage);
        var rows = scenarioPage.Split("<tr>").Where(r => r.Contains("<span class=\"nowrap\">")).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Contains("<a href=\"#/systems/oms/ui/portal/screens/list\">一覧</a>", rows[0]);
        Assert.Contains("新規作成", rows[0]);
        Assert.Contains("金額：0", rows[1]);
        Assert.Contains("入力チェック違反：1以上の整数であること（メッセージ「金額は1以上で入力してください。」）", rows[1]);
        Assert.DoesNotContain("amount-range", rows[1]);
        Assert.Contains("確定ボタン", rows[1]);
        Assert.Contains("現在画面を維持", rows[1]);
        Assert.Contains("金額：1200", rows[2]);
        Assert.Contains("<a href=\"#/systems/oms/ui/portal/screens/list\">一覧</a>", rows[2]);
        var formPage = PageHtml(html, "/systems/oms/ui/portal/screens/form");
        Assert.Contains("確認シナリオ：<a href=\"#/systems/oms/use-cases/enter-order/scenarios/retry\">入力エラーから確定</a>", formPage);
        Assert.Contains("<th>通るシナリオ</th>", formPage);
        Assert.Contains("<a href=\"#/systems/oms/use-cases/enter-order/scenarios/retry\">入力エラーから確定</a></td>", formPage);

        // ビジネスオブジェクトのページに、属性ごとに画面項目を出す。継承元の属性は継承元のページに出す
        var orderPage = PageHtml(html, "/business/objects/order");
        Assert.Contains("<td class=\"col-name\">金額</td><td><a href=\"#/systems/oms/ui/portal/screens/form?anchor=item-amount\">受注入力画面</a>「金額」（入力）", orderPage);
        Assert.DoesNotContain("「商品」", orderPage);
        Assert.Contains("<td class=\"col-name\">登録日</td><td><a href=\"#/systems/oms/ui/portal/screens/form?anchor=item-product\">受注入力画面</a>「商品」（表示）", PageHtml(html, "/business/objects/record"));

        var dev = new SingleFileHtmlBuilder().BuildDocument(result.Model, isDevMode: true);
        var valuePath = "[&quot;scenarios&quot;,&quot;id=retry&quot;,&quot;inputs&quot;,&quot;1&quot;,&quot;values&quot;,&quot;0&quot;,&quot;value&quot;]";
        Assert.Contains($"data-edit-path=\"{valuePath}\"", dev);
        var file = Path.Combine(_root, "systems/oms/use-cases/enter-order.yaml");
        var save = new YamlTextPatcher().ApplyEdit(_root, new YamlEditRequest(
            "systems/oms/use-cases/enter-order.yaml", ["scenarios", "id=retry", "inputs", "1", "values", "0", "value"], "980",
            FileRevision.Hash(File.ReadAllText(file))));
        Assert.True(save.Success, save.ErrorMessage);
        var reloaded = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(reloaded.IsValid, string.Join(Environment.NewLine, reloaded.Errors));
        Assert.Equal("980", reloaded.Model!.SystemUseCases[0].Scenarios[0].Inputs[1].Values[0].Value);
    }

    [Fact]
    public void InputValidationCoverage_CountsConfirmedExcludedAndUncoveredChecks()
    {
        Write("systems/oms/ui/portal/form.yaml", FormSpec.Replace(
            "message: amount-range\n",
            "message: amount-range\n      - id: max\n        rule: 999999999以下であること\n      - id: digits\n        rule: 数字だけであること\n        excluded: 数字しか入らない入力欄のため、画面から違反できない。\n"));

        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        var report = CoverageEvaluator.EvaluateInputValidationCoverage(result.Model!);
        Assert.Equal(
            [("range", PairCoverageStatus.Covered), ("max", PairCoverageStatus.Uncovered), ("digits", PairCoverageStatus.Excluded)],
            report.Entries.Select(e => (e.Validation.Id, e.Status)));
        Assert.Equal((1, 2, 1), (report.Covered, report.EffectiveTotal, report.Excluded));

        var html = new SingleFileHtmlBuilder().BuildDocument(result.Model!, isDevMode: false);
        var uiPage = PageHtml(html, "/systems/oms/ui/portal");
        Assert.Contains("入力チェックの確認状況（確認済み 1/2・対象外 1）", uiPage);
        var rows = uiPage[uiPage.IndexOf("入力チェックの確認状況", StringComparison.Ordinal)..].Split("<tr>").Skip(2).ToList();
        Assert.Contains("999999999以下であること", rows[0]);
        Assert.Contains("未確認", rows[0]);
        Assert.Contains("対象外", rows[1]);
        Assert.Contains("数字しか入らない入力欄のため、画面から違反できない。", rows[1]);
        Assert.Contains("<a href=\"#/systems/oms/use-cases/enter-order/scenarios/retry\">入力エラーから確定</a>", rows[2]);
        Assert.Contains("対象外：数字しか入らない入力欄のため、画面から違反できない。", PageHtml(html, "/systems/oms/ui/portal/screens/form"));
        var dev = new SingleFileHtmlBuilder().BuildDocument(result.Model!, isDevMode: true);
        Assert.Contains("[&quot;items&quot;,&quot;id=amount&quot;,&quot;validations&quot;,&quot;2&quot;,&quot;excluded&quot;]", dev);

        var stdout = new StringWriter();
        Assert.Equal(0, BizSpec.Cli.CliApp.Run(["validate", _root], stdout, new StringWriter()));
        Assert.Contains("入力チェック確認=1/2 (対象外=1)", stdout.ToString());
    }

    [Fact]
    public void InputValidationCoverage_ReportsExcludedCheckConfirmedByScenario()
    {
        Write("systems/oms/ui/portal/form.yaml", FormSpec.Replace(
            "message: amount-range\n",
            "message: amount-range\n        excluded: 確かめない。\n"));

        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Contains(result.Warnings, d => d.FilePath == "systems/oms/ui/portal/form.yaml"
            && d.Element == "item:amount"
            && d.Message.Contains("'range'")
            && d.Message.Contains("'retry'")
            && d.DisplayMessage.Contains("金額")
            && d.DisplayMessage.Contains("入力エラーから確定")
            && !d.DisplayMessage.Contains("range")
            && d.TargetRoute == "/systems/oms/ui/portal/screens/form"
            && d.TargetAnchor == "item-amount");
        Assert.Equal(PairCoverageStatus.Covered, Assert.Single(CoverageEvaluator.EvaluateInputValidationCoverage(result.Model!).Entries).Status);
    }

    [Fact]
    public void ExportTests_WritesOneRowPerPathStepForUserAndServiceScenarios()
    {
        Write("business/tasks/nightly.yaml", """
            id: nightly
            name: 夜間集計
            kind: service
            actor: clerk
            outcomes: [{ id: done, name: 集計済 }]
            """);
        Write("systems/oms/use-cases/nightly.yaml", """
            id: nightly
            kind: service
            refines: nightly
            name: 夜間集計処理
            nodes:
              - { id: start, kind: start }
              - { id: sum, kind: action, name: 受注を集計する, description: 当日の受注を集計する }
              - { id: judge, kind: decision, name: 集計結果 }
              - { id: end, kind: end, outcome: done }
            transitions:
              - { id: t1, from: start, to: sum }
              - { id: t2, from: sum, to: judge }
              - { id: t3, from: judge, guard: 集計成功, to: end }
              - { id: t4, from: judge, guard: 集計失敗, to: sum }
            scenarios:
              - id: ok
                name: 集計成功
                outcome: done
                path: [t1, t2, t3]
            """);
        var output = Path.Combine(_root, "out", "cases.csv");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.True(BizSpec.Cli.CliApp.Run(["export-tests", _root, "-o", output], stdout, stderr) == 0, stderr.ToString());
        Assert.Contains("テストケースを書き出しました", stdout.ToString());

        var bytes = File.ReadAllBytes(output);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var csv = File.ReadAllText(output);
        Assert.StartsWith("テストケースID,種別,対象,ユースケース,シナリオ,目的,事前条件,確認する判断規則,手順,画面・担い手,入力値,操作の画面項目・作業,操作・イベント,期待する応答・事後条件,期待結果,終わり方,fingerprint\r\n", csv);
        var rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[1..];
        Assert.Equal(6, rows.Length);
        Assert.StartsWith("systems/oms/enter-order/retry,システム,受注管理,受注入力操作,入力エラーから確定,", rows[0]);
        Assert.Contains(",1,一覧,,,新規作成,遷移先：受注入力画面,", rows[0]);
        // 違反する入力値には入力チェックを添え、期待する応答にメッセージを含める
        Assert.Contains(",2,受注入力画面,金額：0（入力チェック違反：1以上の整数であること）,確定ボタン,確定する [入力エラー],\"メッセージを表示\nメッセージ「金額は1以上で入力してください。」を表示する\n現在画面を維持\",", rows[1]);
        Assert.Contains(",3,受注入力画面,金額：1200,確定ボタン,確定する,\"受注を保存\n遷移先：一覧\",", rows[2]);
        Assert.Matches(",作業結果「入力済」,[a-f0-9]{64}$", rows[2]);
        Assert.StartsWith("systems/oms/nightly/ok,システム,受注管理,夜間集計処理,集計成功,", rows[3]);
        Assert.Contains(",1,,,開始,開始,受注を集計する：当日の受注を集計する,", rows[3]);
        Assert.Contains(",2,,,受注を集計する,受注を集計する,集計結果,", rows[4]);
        Assert.Contains(",3,,,集計結果,集計結果 [集計成功],終了（集計済）,", rows[5]);
        Assert.Matches(",作業結果「集計済」,[a-f0-9]{64}$", rows[5]);
    }

    [Fact]
    public void Warnings_DeterministicallyVerifyOperationAndTransitionLinksWithReasons()
    {
        Write("systems/oms/ui/portal/form.yaml", FormSpec
            .Replace("transitions: [confirm, refresh, reject]", "transitions: [confirm, refresh]")
            .Replace("  - id: submit", "  - id: cancel\n    name: 取消ボタン\n    kind: action\n  - id: submit"));

        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        const string form = "systems/oms/ui/portal/form.yaml";
        Assert.Contains(result.Warnings, d => d.FilePath == form
            && d.Element == "transition:reject"
            && d.Message.Contains("操作の画面項目がありません")
            && d.DisplayMessage.Contains("確定する [入力エラー]")
            && !d.DisplayMessage.Contains("reject")
            && d.TargetRoute == "/systems/oms/ui/portal/screens/form"
            && d.TargetAnchor == "op-reject");
        Assert.Contains(result.Warnings, d => d.FilePath == form
            && d.Element == "item:cancel"
            && d.Message.Contains("画面遷移を指していません")
            && d.DisplayMessage.Contains("取消ボタン")
            && !d.DisplayMessage.Contains("cancel")
            && d.TargetRoute == "/systems/oms/ui/portal/screens/form"
            && d.TargetAnchor == "item-cancel");
        Assert.DoesNotContain(result.Warnings, d => d.Element == "transition:confirm");

        // 理由付き対象外宣言（no_operation_item / no_transition）を記述すれば警告は 0 件になり、仕様書に理由が表示される
        Write("systems/oms/ui/portal.yaml", """
            id: portal
            name: 受注ポータル
            initial_screen: list
            screens:
              - { id: list, name: 一覧 }
              - { id: form, name: 受注入力画面, description: 受注を入力する。 }
            transitions:
              - { id: open-form, from: list, to: form, event: 新規作成 }
              - { id: refresh, from: "*", to: "*", event: 再読込 }
              - { id: confirm, from: form, to: list, event: 確定する, effect: 受注を保存 }
              - { id: reject, from: form, to: form, event: "確定する [入力エラー]", effect: メッセージを表示, no_operation_item: 入力検査の自動判定で発火するため、画面項目を持たない。 }
            """);
        Write("systems/oms/ui/portal/form.yaml", FormSpec
            .Replace("transitions: [confirm, refresh, reject]", "transitions: [confirm, refresh]")
            .Replace("  - id: submit", "  - id: cancel\n    name: 取消ボタン\n    kind: action\n    no_transition: 入力欄の初期化のみ行い画面遷移しない。\n  - id: submit"));

        var resolved = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(resolved.IsValid, string.Join(Environment.NewLine, resolved.Errors));
        Assert.Empty(resolved.Warnings);

        var html = new SingleFileHtmlBuilder().BuildDocument(resolved.Model!, isDevMode: false);
        var formPage = PageHtml(html, "/systems/oms/ui/portal/screens/form");
        Assert.Contains("画面項目なし（入力検査の自動判定で発火するため、画面項目を持たない。）", formPage);
        Assert.Contains("画面遷移なし：入力欄の初期化のみ行い画面遷移しない。", formPage);
        Assert.Contains("data-anchor=\"op-reject\"", formPage);
        Assert.Contains("data-anchor=\"item-cancel\"", formPage);

        // 操作の画面項目と遷移を紐付けたのに理由が残っている場合は不要宣言の警告を出す
        Write("systems/oms/ui/portal/form.yaml", FormSpec
            .Replace("  - id: submit", "  - id: cancel\n    name: 取消ボタン\n    kind: action\n    transitions: [confirm]\n    no_transition: 不要な理由\n  - id: submit"));

        var stale = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(stale.IsValid, string.Join(Environment.NewLine, stale.Errors));
        Assert.Contains(stale.Warnings, d => d.Element == "transition:reject" && d.Message.Contains("no_operation_item を削除できます"));
        Assert.Contains(stale.Warnings, d => d.Element == "item:cancel" && d.Message.Contains("no_transition を削除できます"));
    }

    [Fact]
    public void ScenarioInputs_ReportUnresolvableReferences()
    {
        Write("systems/oms/use-cases/enter-order.yaml", """
            id: enter-order
            kind: user
            refines: enter-order
            name: 受注入力操作
            ui: portal
            scope: [open-form, reject, confirm]
            entry: open-form
            scenarios:
              - id: retry
                name: 入力エラーから確定
                outcome: ok
                path: [open-form, reject, reject, confirm]
                inputs:
                  - transition: reject
                    values: [{ item: amount, value: "0" }]
                  - transition: confirm
                    values:
                      - { item: order-no, value: "1" }
                      - { item: amount, value: "-1", violates: missing }
                  - transition: refresh
                    values: [{ item: amount, value: "1" }]
                  - transition: open-form
                    values: [{ item: amount, value: "1" }]
            """);
        Write("systems/oms/ui/portal/form.yaml", FormSpec.Replace(
            "message: amount-range\n",
            "message: amount-range\n      - id: range\n        rule: 重複\n"));

        var errors = YamlModelValidator.LoadAndValidate(_root).Errors;
        const string uc = "systems/oms/use-cases/enter-order.yaml";
        Assert.Contains(errors, e => e.FilePath == uc && e.Element == "scenario:retry" && e.Message.Contains("2 回あるため、occurrence"));
        Assert.Contains(errors, e => e.FilePath == uc && e.Message.Contains("入力の画面項目 'order-no'"));
        Assert.Contains(errors, e => e.FilePath == uc && e.Message.Contains("入力チェック 'missing'"));
        Assert.Contains(errors, e => e.FilePath == uc && e.Message.Contains("'refresh' が path にありません"));
        Assert.Contains(errors, e => e.FilePath == uc && e.Message.Contains("画面 'list' に画面仕様がありません"));
        Assert.Contains(errors, e => e.FilePath == "systems/oms/ui/portal/form.yaml" && e.Message.Contains("入力チェック ID 'range' が重複"));
    }

    [Theory]
    [InlineData("items: [{ id: a, name: A, kind: display, required: true }]", "false")]
    [InlineData("items: [{ id: a, name: A, kind: display, validations: [{ rule: R }] }]", "false")]
    [InlineData("items: [{ id: a, name: A, kind: input, transitions: [t] }]", "false")]
    [InlineData("items: [{ id: a, name: A, kind: display, no_transition: 理由 }]", "false")]
    [InlineData("items: [{ id: a, name: A, kind: action, no_transition: \" \" }]", "pattern")]
    [InlineData("items: [{ id: a, name: A, kind: input, attribute: 金額 }]", "dependentRequired")]
    [InlineData("items: [{ id: a, name: A, kind: button }]", "enum")]
    [InlineData("items: []", "minItems")]
    [InlineData("image: ../form.png\nitems: [{ id: a, name: A, kind: display }]", "pattern")]
    [InlineData("image: form.bmp\nitems: [{ id: a, name: A, kind: display }]", "pattern")]
    [InlineData("items: [{ id: a, name: A, kind: input, length: 0 }]", "anyOf")]
    [InlineData("items: [{ id: a, name: A, kind: display }]\nmessages: [{ id: m }]", "required")]
    [InlineData("items: [{ id: a, name: A, kind: input, validations: [{ rule: R }] }]", "required")]
    [InlineData("items: [{ id: a, name: A, kind: input, validations: [{ id: v, rule: R, excluded: \" \" }] }]", "pattern")]
    public void Schema_RejectsFieldsNotAllowedForItemKind(string body, string keyword)
    {
        var result = YamlSchemaValidator.Validate("systems/oms/ui/portal/form.yaml", "id: form\n" + body);
        Assert.Contains(result, d => d.Message.Contains(keyword));
    }

    [Theory]
    [InlineData("kind: service\nrefines: t\nnodes: []\ntransitions: []\nscenarios: [{ id: s, name: S, outcome: o, path: [a], inputs: [] }]", "false")]
    [InlineData("kind: user\nrefines: t\nui: u\nscope: [a]\nentry: a\nscenarios: [{ id: s, name: S, outcome: o, path: [a], inputs: [{ transition: a, values: [] }] }]", "minItems")]
    [InlineData("kind: user\nrefines: t\nui: u\nscope: [a]\nentry: a\nscenarios: [{ id: s, name: S, outcome: o, path: [a], inputs: [{ transition: a, occurrence: 0, values: [{ item: i, value: v }] }] }]", "minimum")]
    public void Schema_RestrictsScenarioInputs(string body, string keyword)
    {
        var result = YamlSchemaValidator.Validate("systems/oms/use-cases/x.yaml", "id: x\nname: X\n" + body);
        Assert.Contains(result, d => d.Message.Contains(keyword));
    }

    [Fact]
    public void Schema_RejectsWhitespaceOnlyNoOperationItemAndUiCoverageRendersUnscopedScreens()
    {
        var schemaErrs = YamlSchemaValidator.Validate("systems/oms/ui/portal.yaml", """
            id: portal
            name: ポータル
            initial_screen: list
            screens: [{ id: list, name: 一覧 }]
            transitions: [{ id: t1, from: list, to: list, event: 更新, no_operation_item: "  " }]
            """);
        Assert.Contains(schemaErrs, d => d.Message.Contains("pattern"));

        Write("systems/oms/ui/portal.yaml", """
            id: portal
            name: 受注ポータル
            initial_screen: list
            screens:
              - { id: list, name: 一覧 }
              - { id: form, name: 受注入力画面, description: 受注を入力する。 }
              - { id: orphan, name: 孤立画面, description: まだユースケースに割り当てていない画面。 }
            transitions:
              - { id: open-form, from: list, to: form, event: 新規作成 }
              - { id: refresh, from: "*", to: "*", event: 再読込 }
              - { id: confirm, from: form, to: list, event: 確定する, effect: 受注を保存 }
              - { id: reject, from: form, to: form, event: "確定する [入力エラー]", effect: メッセージを表示 }
            """);
        var res = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(res.IsValid, string.Join(Environment.NewLine, res.Errors));
        Assert.Contains(res.Infos, d => d.Element == "screen:orphan"
            && d.DisplayMessage.Contains("孤立画面")
            && !d.DisplayMessage.Contains("orphan")
            && d.TargetRoute == "/systems/oms/ui/portal/screens/orphan");

        var html = new SingleFileHtmlBuilder().BuildDocument(res.Model!, isDevMode: false);
        var uiPage = PageHtml(html, "/systems/oms/ui/portal");
        Assert.Contains("どのユーザーユースケースの範囲からも参照されていない画面", uiPage);
        Assert.Contains("<a href=\"#/systems/oms/ui/portal/screens/orphan\">孤立画面</a>", uiPage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ScenarioInputAnalyzer_NonPositiveOccurrence_ReturnsErrorWithoutThrowing(int occurrence)
    {
        var ui = new UserInterface
        {
            Id = "portal",
            Name = "ポータル",
            InitialScreen = "form",
            Screens = [new Screen { Id = "form", Name = "入力画面" }],
            Transitions = [new ScreenTransition { Id = "submit", From = "form", Event = "送信", To = "form" }],
        };
        var sc = new SystemScenario
        {
            Id = "s1",
            Name = "不正な occurrence",
            Outcome = "ok",
            Path = ["submit"],
            Inputs =
            [
                new ScenarioInput
                {
                    Transition = "submit",
                    Occurrence = occurrence,
                    Values = [new ScenarioInputValue { Item = "amount", Value = "1" }],
                },
            ],
        };

        var analysis = ScenarioInputAnalyzer.Analyze(sc, ui);
        Assert.NotEmpty(analysis.Errors);
        Assert.Contains(analysis.Errors, e => e.Contains($"occurrence: {occurrence}"));
    }

}
