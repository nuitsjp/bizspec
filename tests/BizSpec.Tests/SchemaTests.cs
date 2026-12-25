using BizSpec.Yaml.Loading;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class SchemaTests
{
    public static TheoryData<string, string> ValidDocuments => new()
    {
        { "bizspec.yaml", "schema_version: \"0.1\"\nname: sample" },
        { "business/actors.yaml", "actors: [{id: clerk, name: Clerk}]" },
        { "business/objects.yaml", "objects: [{id: order, name: Order}]" },
        { "business/tasks/approve.yaml", "id: approve\nname: Approve\nkind: user\nactor: clerk\noutcomes: [{id: approved, name: Approved}]" },
        { "business/use-cases/order.yaml", "id: order\nname: Order\nnodes: [{id: begin, kind: start}, {id: done, kind: end, name: Done}]\ntransitions: [{id: finish, from: begin, to: done}]" },
        { "systems/orders/system.yaml", "id: orders\nname: Orders" },
        { "systems/orders/ui/main.yaml", "id: main\nname: Main\ninitial_screen: form\nscreens: [{id: form, name: Form}]\ntransitions: []" },
        { "systems/orders/ui/main/form.yaml", "id: form\nitems: [{id: amount, name: Amount, kind: input}]" },
        { "systems/orders/use-cases/approve.yaml", "id: approve\nname: Approve\nkind: user\nrefines: approve\nui: main\nscope: [submit]\nentry: submit" },
        { "systems/orders/use-cases/process.yaml", "id: process\nname: Process\nkind: service\nrefines: process\nnodes: []\ntransitions: []" },
        { "layouts/class-diagram.yaml", "views: {all: {nodes: {order: {x: 0, y: 1}}}}" },
        { "layouts/bpmn.yaml", "views: {tasks/review: {nodes: {a: {x: 0, y: 1.5}}, edges: {ok: {label_pos: [3, 4]}}}}" }
    };

    [Theory]
    [InlineData("views: {review: {}}")]
    [InlineData("views: {tasks/review: {nodes: {a: {x: 20}}}}")]
    [InlineData("views: {use-cases/order: {gateways: {a: {x: -1, y: 2}}}}")]
    [InlineData("views: {tasks/review: {edges: {ok: {points: [[1, 2]]}}}}")]
    [InlineData("views: {tasks/review: {edges: {ok: {points: [[1, 2], [3]]}}}}")]
    [InlineData("views: {tasks/review: {edges: {ok: {label_pos: [3, 4, 5]}}}}")]
    public void BpmnLayoutRejectsInvalidCoordinatesAndViewKeys(string yaml) =>
        Assert.NotEmpty(YamlSchemaValidator.Validate("layouts/bpmn.yaml", yaml));

    [Theory]
    [InlineData("input", "true", false)]
    [InlineData("display", "false", false)]
    [InlineData("action", "'true'", false)]
    [InlineData("action", "true", true)]
    [InlineData("action", "false", true)]
    public void OnlyActionsDeclareWhetherTheySubmitInputs(string kind, string value, bool valid)
    {
        var yaml = $"id: form\nitems: [{{id: button, name: Button, kind: {kind}, submits: {value}}}]";
        Assert.Equal(valid, YamlSchemaValidator.Validate("systems/orders/ui/main/form.yaml", yaml).Count == 0);
    }

    [Theory]
    [MemberData(nameof(ValidDocuments))]
    public void EveryFileKindAcceptsMinimalDocument(string path, string yaml) =>
        Assert.Empty(YamlSchemaValidator.Validate(path, yaml));

    [Theory]
    [MemberData(nameof(ValidDocuments))]
    public void EveryFileKindRejectsUnknownKeys(string path, string yaml)
    {
        var result = YamlSchemaValidator.Validate(path, yaml + "\nunknown: value");
        Assert.Contains(result, d => d.FilePath == path && d.Message.Contains("additionalProperties"));
    }

    [Theory]
    [InlineData("name: sample", "required")]
    [InlineData("schema_version: \"9.9\"\nname: sample", "const")]
    [InlineData("schema_version: 0.1\nname: sample", "const")]
    [InlineData("schema_version: \"0.1\"\nname: null", "type")]
    [InlineData("schema_version: \"0.1\"\nname: ''", "pattern")]
    [InlineData("schema_version: \"0.1\"\nname: 123", "type")]
    public void ManifestChecksRawValuesBeforeDefaults(string yaml, string keyword)
    {
        var result = YamlSchemaValidator.Validate("bizspec.yaml", yaml);
        Assert.Contains(result, d => d.Message.Contains(keyword));
    }

    [Theory]
    [InlineData("outcomes: []")]
    [InlineData("outcomes: null")]
    public void TaskRejectsMissingResultsAndUnknownKind(string suffix)
    {
        var yaml = "id: approve\nname: Approve\nkind: user\nactor: clerk\n" + suffix;
        Assert.NotEmpty(YamlSchemaValidator.Validate("business/tasks/approve.yaml", yaml));
    }

    [Fact]
    public void TaskRejectsUnknownKind()
    {
        var yaml = "id: approve\nname: Approve\nkind: human\nactor: clerk\noutcomes: [{id: ok, name: OK}]";
        Assert.Contains(YamlSchemaValidator.Validate("business/tasks/approve.yaml", yaml),
            d => d.Element == "/kind" && d.Message.Contains("enum"));
    }

    [Theory]
    [InlineData("0xff")]
    [InlineData("0o77")]
    [InlineData("1e100")]
    [InlineData("1e999")]
    [InlineData("99999999999999999999999999999999999999999")]
    [InlineData(".inf")]
    [InlineData(".NaN")]
    [InlineData("!!int '123'")]
    public void YamlNumbersCannotMasqueradeAsStringNames(string value) =>
        Assert.NotEmpty(YamlSchemaValidator.Validate("bizspec.yaml", $"schema_version: \"0.1\"\nname: {value}"));

    [Fact]
    public void ExplicitStringTagPreservesNumericText() =>
        Assert.Empty(YamlSchemaValidator.Validate("bizspec.yaml", "schema_version: \"0.1\"\nname: !!str 123"));

    [Theory]
    [InlineData("!!float true")]
    [InlineData("!!float null")]
    [InlineData("!!int 1.5")]
    [InlineData("!!int true")]
    public void ExplicitNumericTagsRejectNonNumericValues(string taggedValue) =>
        Assert.NotEmpty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            $"views: {{ all: {{ nodes: {{ a: {{ x: {taggedValue}, y: 0 }} }} }} }}"));

    [Fact]
    public void DuplicateMappingKeysReportDiagnosticInsteadOfThrowing()
    {
        var result = YamlSchemaValidator.Validate("bizspec.yaml", "schema_version: \"0.1\"\nname: first\nname: second\n");
        Assert.NotEmpty(result);
        Assert.Contains(result, d => d.Message.Contains("重複") || d.Message.Contains("YAML"));
    }

    [Fact]
    public void RecursiveAliasesAreRejected() =>
        Assert.NotEmpty(YamlSchemaValidator.Validate("business/objects.yaml", "objects: &recursive [*recursive]"));

    [Theory]
    [InlineData("user", "nodes: []\ntransitions: []", "/nodes")]
    [InlineData("service", "ui: main\nscope: [submit]\nentry: submit", "/ui")]
    public void SystemUseCaseRejectsOppositeKindFields(string kind, string fields, string forbiddenPointer)
    {
        var yaml = $"id: approve\nname: Approve\nrefines: approve\nkind: {kind}\n{fields}";
        var result = YamlSchemaValidator.Validate("systems/orders/use-cases/approve.yaml", yaml);
        Assert.NotEmpty(result);
        Assert.Contains(result, d => d.Element == forbiddenPointer && d.Message.Contains("スキーマ違反"));
    }

    [Fact]
    public void MissingKindDoesNotTriggerSpuriousBranchErrors()
    {
        var yaml = "id: approve\nname: Approve\nrefines: approve\nnodes: []\ntransitions: []";
        var result = YamlSchemaValidator.Validate("systems/orders/use-cases/approve.yaml", yaml);
        Assert.Contains(result, d => d.Message.Contains("required") && d.Message.Contains("kind"));
        Assert.DoesNotContain(result, d => d.Element == "/nodes" || d.Element == "/transitions");
    }

    [Fact]
    public void SchemaEnforcesNonEmptyPathsScreensWildcardToStepTextAndViewKeyPattern()
    {
        Assert.NotEmpty(YamlSchemaValidator.Validate("business/use-cases/order.yaml",
            "id: order\nname: Order\nnodes: [{id: s, kind: start}, {id: e, kind: end, name: Done}]\ntransitions: [{id: go, from: s, to: e}]\nscenarios: [{id: sc, name: S, path: []}]"));
        Assert.NotEmpty(YamlSchemaValidator.Validate("systems/orders/ui/main.yaml",
            "id: main\nname: Main\ninitial_screen: form\nscreens: []\ntransitions: []"));
        Assert.NotEmpty(YamlSchemaValidator.Validate("systems/orders/ui/main.yaml",
            "id: main\nname: Main\ninitial_screen: form\nscreens: [{id: form, name: Form}]\ntransitions: [{id: bad, from: form, to: '*', event: Close}]"));
        Assert.NotEmpty(YamlSchemaValidator.Validate("systems/orders/use-cases/process.yaml",
            "id: process\nname: Process\nkind: service\nrefines: process\nnodes: []\ntransitions: []\nscenarios: [{id: sc, name: S, outcome: ok, path: [go], steps: [{actor: ''}]}]"));
        Assert.NotEmpty(YamlSchemaValidator.Validate("business/use-cases/order.yaml",
            "id: order\nname: Order\nnodes: [{id: s, kind: start, terminate: true}, {id: e, kind: end, name: Done}]\ntransitions: [{id: go, from: s, to: e}]"));
        Assert.NotEmpty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            "views: { other: { nodes: { a: { x: 0, y: 0 } } } }"));
        Assert.Empty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            "views: { \"group:other\": { nodes: { a: { x: 0, y: 0 } } } }"));
    }

    [Fact]
    public void LayoutDiagnosticsCanBeWarnings()
    {
        var result = YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            "views: {all: {nodes: {order: {x: false, y: 0}}}}", DiagnosticSeverity.Warning);
        Assert.NotEmpty(result);
        Assert.All(result, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(result, d => d.Element.Contains("/views/all/nodes/order/x"));
    }

    [Fact]
    public void LoaderRejectsInvalidVersionBeforeReturningModel()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-schema-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "business"));
        try
        {
            File.WriteAllText(Path.Combine(root, "bizspec.yaml"), "schema_version: \"9.9\"\nname: Sample");
            File.WriteAllText(Path.Combine(root, "business", "actors.yaml"), "actors: []");
            File.WriteAllText(Path.Combine(root, "business", "objects.yaml"), "objects: []");
            var (model, diagnostics) = new ModelLoader().Load(root);
            Assert.Null(model);
            Assert.Contains(diagnostics, d => d.FilePath == "bizspec.yaml" && d.Element == "/schema_version");
        }
        finally { TemporaryFolder.Delete(root); }
    }

    [Fact]
    public void ParentRequiredErrorIsNotSuppressedByChildErrors()
    {
        // schema_version 欠落と未知キーが同時発生しても required エラーが消えないこと
        var result = YamlSchemaValidator.Validate("bizspec.yaml", "schema_ver: \"0.1\"\nname: sample\n");
        Assert.Contains(result, d => d.Message.Contains("required") && d.Message.Contains("schema_version"));
        Assert.Contains(result, d => d.Element == "/schema_ver" && d.Message.Contains("additionalProperties"));
    }

    [Fact]
    public void ConditionalBranchFailureStillReportsSiblingUnknownPropertyErrors()
    {
        var yaml = "id: order\nname: Order\nnodes: [{id: s, kind: start, terminate: true, extra: x}]\ntransitions: []\n";
        var result = YamlSchemaValidator.Validate("business/use-cases/order.yaml", yaml);
        Assert.Contains(result, d => d.Element == "/nodes/0/terminate");
        Assert.Contains(result, d => d.Element == "/nodes/0/extra" && d.Message.Contains("additionalProperties"));
    }

    [Theory]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("0o8")]
    [InlineData("0o9")]
    public void ValidYaml12PlainStringsAndIdsAreNotRejectedAsNumbers(string validId)
    {
        var yaml = $"actors: [{{id: {validId}, name: {validId}}}]\n";
        Assert.Empty(YamlSchemaValidator.Validate("business/actors.yaml", yaml));
    }

    [Fact]
    public void StrictYamlScalarAndCollectionRulesRejectMalformedTagsAndUnderflowSafe()
    {
        // 末尾改行付き !!int は拒否
        Assert.NotEmpty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            "views: { all: { nodes: { a: { x: !!int \"0x10\\n\", y: 0 } } } }\n"));
        // 未知コレクションタグは拒否
        Assert.NotEmpty(YamlSchemaValidator.Validate("business/actors.yaml", "actors: !custom []\n"));
        // 極小正数 1e-50 が decimal アンダーフローで 0 扱いされず exclusiveMinimum: 0 を通ること
        Assert.Empty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            "views: { all: { nodes: { a: { x: 0, y: 0, w: 1e-50 } } } }\n"));
    }

    [Fact]
    public void SchemaChecksNodeKindConditionalsUniqueItemsAndWhitespaceViewKeys()
    {
        // business-node で kind 欠落時に誤った task: false エラーが出ないこと
        var missingKindBuc = YamlSchemaValidator.Validate("business/use-cases/order.yaml",
            "id: order\nname: Order\nnodes: [{id: t1, task: approve}]\ntransitions: []\n");
        Assert.Contains(missingKindBuc, d => d.Element == "/nodes/0" && d.Message.Contains("required"));
        Assert.DoesNotContain(missingKindBuc, d => d.Element == "/nodes/0/task");

        // service-node action で空白だけの description は拒否
        var blankDescSvc = YamlSchemaValidator.Validate("systems/orders/use-cases/proc.yaml",
            "id: proc\nname: Proc\nkind: service\nrefines: proc\nnodes: [{id: a1, kind: action, name: Run, description: '   '}]\ntransitions: []\n");
        Assert.Contains(blankDescSvc, d => d.Element == "/nodes/0/description");

        // access / scope の重複は uniqueItems で拒否
        var dupAccess = YamlSchemaValidator.Validate("business/tasks/approve.yaml",
            "id: approve\nname: Approve\nkind: user\nactor: clerk\nobjects: [{object: order, access: [read, read]}]\noutcomes: [{id: ok, name: OK}]\n");
        Assert.Contains(dupAccess, d => d.Message.Contains("uniqueItems"));

        var dupScope = YamlSchemaValidator.Validate("systems/orders/use-cases/approve.yaml",
            "id: approve\nname: Approve\nkind: user\nrefines: approve\nui: main\nscope: [t1, t1]\nentry: t1\n");
        Assert.Contains(dupScope, d => d.Message.Contains("uniqueItems"));

        // 空白だけの group ビュー名は拒否
        Assert.NotEmpty(YamlSchemaValidator.Validate("layouts/class-diagram.yaml",
            "views: { \"group:   \": { nodes: { a: { x: 0, y: 0 } } } }\n"));
    }

    [Fact]
    public void VsCodeSchemaSettingsPointToExistingLocalOfflineSchemas()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        while (cur is not null && !File.Exists(Path.Combine(cur.FullName, ".vscode", "settings.json")))
        {
            cur = cur.Parent;
        }
        Assert.NotNull(cur);

        var settingsText = File.ReadAllText(Path.Combine(cur!.FullName, ".vscode", "settings.json"));
        using var doc = System.Text.Json.JsonDocument.Parse(settingsText);
        var schemasObj = doc.RootElement.GetProperty("yaml.schemas");
        foreach (var prop in schemasObj.EnumerateObject())
        {
            var relPath = prop.Name.TrimStart('.', '/').Replace('/', Path.DirectorySeparatorChar);
            var fullPath = Path.Combine(cur.FullName, relPath);
            Assert.True(File.Exists(fullPath), $"Schema referenced in .vscode/settings.json not found: {prop.Name}");
            var schemaText = File.ReadAllText(fullPath);
            Assert.DoesNotContain("\"$id\": \"https://", schemaText);
        }
    }

    [Fact]
    public void TightenedNodeAndStepRulesRejectUnusedFieldsAndBlankSiblingValues()
    {
        // business-node: start に name は指定不可
        var bucRes = YamlSchemaValidator.Validate("business/use-cases/flow.yaml",
            "id: flow\nname: Flow\nnodes: [{id: s, kind: start, name: NG}, {id: e, kind: end, name: Done}]\ntransitions: [{id: go, from: s, to: e}]\n");
        Assert.NotEmpty(bucRes);

        // service-node: merge に name は指定不可、decision に description は指定不可
        var svcRes = YamlSchemaValidator.Validate("systems/oms/use-cases/proc.yaml",
            "id: proc\nname: Proc\nkind: service\nrefines: t1\nnodes: [{id: s, kind: start}, {id: d, kind: decision, description: NG}, {id: m, kind: merge, name: NG}, {id: e, kind: end, outcome: ok}]\ntransitions: []\n");
        Assert.Contains(svcRes, d => d.Element == "/nodes/1/description");
        Assert.Contains(svcRes, d => d.Element == "/nodes/2/name");

        // 削除された steps / state_axes は未知キーとして拒否されること
        var stepRes = YamlSchemaValidator.Validate("systems/oms/use-cases/proc.yaml",
            "id: proc\nname: Proc\nkind: service\nrefines: t1\nnodes: []\ntransitions: []\nscenarios: [{id: sc, name: S, outcome: ok, path: [t1], steps: [{actor: 操作する}]}]\n");
        Assert.Contains(stepRes, d => d.Element == "/scenarios/0/steps" && d.Message.Contains("additionalProperties"));

        var stateRes = YamlSchemaValidator.Validate("business/objects.yaml",
            "objects: [{id: req, name: 申請, state_axes: [{id: st, name: 状態, states: [{id: draft, name: 下書き}]}]}]\n");
        Assert.Contains(stateRes, d => d.Element == "/objects/0/state_axes" && d.Message.Contains("additionalProperties"));

        // decision_table と terminate: true がスキーマで受理されること
        var dtRes = YamlSchemaValidator.Validate("business/tasks/credit.yaml",
            "id: credit\nname: 与信\nkind: service\nactor: sys\ndecision_table: {conditions: [顧客区分], rules: [{id: r1, when: [既存], outcome: ok, excluded: 対象外理由}]}\noutcomes: [{id: ok, name: OK}]\n");
        Assert.Empty(dtRes);

        var termRes = YamlSchemaValidator.Validate("business/use-cases/flow.yaml",
            "id: flow\nname: Flow\nnodes: [{id: s, kind: start}, {id: e, kind: end, name: 強制終了, terminate: true}]\ntransitions: [{id: go, from: s, to: e}]\n");
        Assert.Empty(termRes);
    }
}
