using BizSpec.Bpmn;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace BizSpec.Core.Models;

public sealed class BizSpecModel
{
    public IReadOnlyDictionary<string, string> FileVersions { get; init; } = new Dictionary<string, string>();
    public required Manifest Manifest { get; init; }
    public required IReadOnlyList<Actor> Actors { get; init; }
    public required IReadOnlyList<BusinessObject> Objects { get; init; }
    public required IReadOnlyList<BusinessTask> Tasks { get; init; }
    public required IReadOnlyList<BusinessUseCase> BusinessUseCases { get; init; }
    public required IReadOnlyList<SystemDefinition> Systems { get; init; }
    public IReadOnlyList<BpmnModel> BpmnModels { get; init; } = [];
    public ClassDiagramLayout? ClassDiagramLayout { get; init; }
    public BpmnLayout? BpmnLayout { get; init; }
    public ScreenLayout? ScreenLayout { get; init; }

    public IReadOnlyList<UserInterface> UserInterfaces =>
        Systems.SelectMany(s => s.UserInterfaces).ToArray();

    public IReadOnlyList<SystemUseCase> SystemUseCases =>
        Systems.SelectMany(s => s.SystemUseCases).ToArray();

    internal BizSpecModel WithClassDiagramLayout(
        ClassDiagramLayout? layout,
        IReadOnlyDictionary<string, string> fileVersions) => new()
        {
            FileVersions = fileVersions,
            Manifest = Manifest,
            Actors = Actors,
            Objects = Objects,
            Tasks = Tasks,
            BusinessUseCases = BusinessUseCases,
            Systems = Systems,
            BpmnModels = BpmnModels,
            ClassDiagramLayout = layout,
            BpmnLayout = BpmnLayout,
            ScreenLayout = ScreenLayout,
        };
}

public sealed class ClassDiagramLayout
{
    public Dictionary<string, ClassDiagramViewLayout> Views { get; set; } = new(StringComparer.Ordinal);
}

public sealed class BpmnLayout
{
    public Dictionary<string, BpmnViewLayout> Views { get; set; } = new(StringComparer.Ordinal);
}

public sealed class BpmnViewLayout : BpmnPositions
{
    public Dictionary<string, BpmnPosition> Gateways { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ClassDiagramViewLayout
{
    public Dictionary<string, NodeLayout> Nodes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, InheritanceLayout> Inheritances { get; set; } = new(StringComparer.Ordinal);
    public List<EdgeLayout> Edges { get; set; } = [];
    public Dictionary<string, BandRectLayout> Bands { get; set; } = new(StringComparer.Ordinal);
}

public sealed class NodeLayout
{
    public double X { get; set; }
    public double Y { get; set; }
    public double? W { get; set; }
    public double? H { get; set; }
}

public sealed class BandRectLayout
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

public sealed class InheritanceLayout
{
    public string? Side { get; set; } // bottom | top | left | right
    public double? Anchor { get; set; }
    public double? Bus { get; set; }
    public double? BusX { get; set; }
    public string? ChildSide { get; set; } // top | bottom | left | right
    public Dictionary<string, string>? ChildSides { get; set; }
    public Dictionary<string, double>? ChildAnchors { get; set; }
    public string? Label { get; set; }
    public List<double>? LabelPos { get; set; }
}

public sealed class EdgeLayout
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? Label { get; set; }
    public string? FromSide { get; set; } // top | bottom | left | right
    public string? ToSide { get; set; }   // top | bottom | left | right
    public double? FromPos { get; set; }  // 0..1 ratio or >1 absolute px
    public double? ToPos { get; set; }    // 0..1 ratio or >1 absolute px
    public List<List<double>> Points { get; set; } = [];
    public List<double>? LabelPos { get; set; }
    public bool Hide { get; set; }
}

public sealed class SystemDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    [JsonIgnore] public List<UserInterface> UserInterfaces { get; set; } = [];
    [JsonIgnore] public List<SystemUseCase> SystemUseCases { get; set; } = [];
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class Manifest
{
    public string SchemaVersion { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class ActorsFile
{
    public List<Actor> Actors { get; set; } = [];
}

public sealed class Actor
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class ObjectsFile
{
    public List<BusinessObject> Objects { get; set; } = [];
}

public sealed class BusinessObject
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Group { get; set; }
    public string? Stereotype { get; set; }
    public string Description { get; set; } = "";
    public List<ObjectAttribute> Attributes { get; set; } = [];
    public string? Extends { get; set; }
    public List<ObjectRelation> Relations { get; set; } = [];
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class ObjectAttribute
{
    public string Name { get; set; } = "";
    public string? Type { get; set; }
    public string? Description { get; set; }
}

public sealed class ObjectRelation
{
    public string To { get; set; } = "";
    public string Kind { get; set; } = "association"; // association | composition | aggregation | dependency
    public string? Label { get; set; }
    public string? Multiplicity { get; set; }
}

public sealed class BusinessTask
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = ""; // user | service | manual
    public string Actor { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> Preconditions { get; set; } = [];
    public List<TaskObjectRef> Objects { get; set; } = [];
    public List<TaskOutcome> Outcomes { get; set; } = [];
    public DecisionTable? DecisionTable { get; set; }
    /// <summary>マニュアル作業の内部手順（独立 BPMN プロセス）（ADR-18、ADR-26、ADR-69）。</summary>
    public ManualProcess? Process { get; set; }
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class ManualProcess
{
    public List<ServiceNode> Nodes { get; set; } = [];
    public List<ServiceTransition> Transitions { get; set; } = [];
    public List<ExcludedTransitionPair> ExcludedPairs { get; set; } = [];
    public List<SystemScenario> Scenarios { get; set; } = [];
}

public sealed class TaskObjectRef
{
    public string Object { get; set; } = "";
    public List<string> Access { get; set; } = [];
}

public sealed class Postcondition
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class TaskOutcome
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<Postcondition> Postconditions { get; set; } = [];
}

/// <summary>作業の分岐根拠を表す判断規則（決定表）（ADR-64）。</summary>
public sealed class DecisionTable
{
    public string? Name { get; set; }
    public List<string> Conditions { get; set; } = [];
    public List<DecisionRule> Rules { get; set; } = [];

    internal string Describe(DecisionRule rule, string outcomeName) =>
        $"{string.Join("、", Conditions.Zip(rule.When, (condition, value) => $"{condition}={value}"))} → {outcomeName}";
}

public sealed class DecisionRule
{
    public string Id { get; set; } = "";
    public List<string> When { get; set; } = [];
    public string Outcome { get; set; } = "";
    /// <summary>シナリオで確かめない理由（ADR-64）。指定すると判断規則確認の対象外として数える。</summary>
    public string? Excluded { get; set; }
}

public sealed class ExcludedTransitionPair
{
    public string First { get; set; } = "";
    public string Second { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class BusinessUseCase
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Trigger { get; set; } = "";
    public List<string> Preconditions { get; set; } = [];
    public List<BusinessNode> Nodes { get; set; } = [];
    public List<BusinessTransition> Transitions { get; set; } = [];
    public List<ExcludedTransitionPair> ExcludedPairs { get; set; } = [];
    public List<BusinessScenario> Scenarios { get; set; } = [];
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class BusinessNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = ""; // start | end | fork | join | task
    public string? Task { get; set; }
    public string? Name { get; set; }
    public List<Postcondition> Postconditions { get; set; } = [];
    /// <summary>並行分岐の他枝も含めて業務全体を終了する停止終点（BPMN停止終了イベント）（ADR-65）。</summary>
    public bool Terminate { get; set; }
}

internal interface ITransition
{
    string Id { get; }
    string From { get; }
    string To { get; }
}

public sealed class BusinessTransition : ITransition
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string? Outcome { get; set; }
    public string To { get; set; } = "";
}

public sealed class BusinessScenarioRuleRef
{
    public string Task { get; set; } = "";
    public string Rule { get; set; } = "";
}

public abstract class Scenario
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public List<string> Preconditions { get; set; } = [];
    public List<string> Path { get; set; } = [];
    public string Expected { get; set; } = "";
}

public sealed class ConditionEvidence
{
    public string End { get; set; } = "";
    public string Condition { get; set; } = "";
    public string Transition { get; set; } = "";
    public int Occurrence { get; set; }
    public string Check { get; set; } = "";
    [JsonIgnore] public string Key => Check.StartsWith("end/", StringComparison.Ordinal) ? Check : "post/" + Check;
}

public sealed class BusinessScenario : Scenario
{
    public List<ConditionEvidence> Evidence { get; set; } = [];
    public List<BusinessScenarioRuleRef> Rules { get; set; } = [];
}

public sealed class UserInterface
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string InitialScreen { get; set; } = "";
    public List<Screen> Screens { get; set; } = [];
    public List<ScreenTransition> Transitions { get; set; } = [];
    public List<ExcludedTransitionPair> ExcludedPairs { get; set; } = [];
    [JsonIgnore] public List<ScreenSpec> ScreenSpecs { get; set; } = [];
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

/// <summary>画面仕様（systems/&lt;system-id&gt;/ui/&lt;ui-id&gt;/&lt;screen-id&gt;.yaml）。</summary>
public sealed class ScreenSpec
{
    public string Id { get; set; } = "";
    public string? Image { get; set; }
    public List<ScreenItem> Items { get; set; } = [];
    public List<ScreenMessage> Messages { get; set; } = [];
    [JsonIgnore] public ScreenImage? ImageData { get; set; }
    [JsonIgnore] public string SourceFile { get; set; } = "";

    public IReadOnlyList<ScreenItem> AllItems()
    {
        var list = new List<ScreenItem>();
        CollectItems(Items, list);
        return list;
    }

    private static void CollectItems(IEnumerable<ScreenItem> items, List<ScreenItem> output)
    {
        foreach (var item in items)
        {
            output.Add(item);
            if (item.Items.Count > 0)
            {
                CollectItems(item.Items, output);
            }
        }
    }
}

/// <summary>画面イメージの内容。配布モードではデータ URI として埋め込み、開発モードではローカルサーバーから配信する（ADR-44、ADR-55）。</summary>
public sealed record ScreenImage(string MediaType, byte[] Content)
{
    private string? _contentHash;
    private string? _dataUri;

    [JsonIgnore]
    public string ContentHash => _contentHash ??= Convert.ToHexString(SHA256.HashData(Content))[..16].ToLowerInvariant();

    public string ToDataUri() => _dataUri ??= $"data:{MediaType};base64,{Convert.ToBase64String(Content)}";
}

public sealed class ScreenItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = ""; // input | display | action
    public string? Control { get; set; }
    public string? Object { get; set; }
    public string? Attribute { get; set; }
    public string? Type { get; set; }
    public string? Length { get; set; }
    public bool? Required { get; set; }
    public bool? Submits { get; set; }
    public string? Initial { get; set; }
    public List<ItemValidation> Validations { get; set; } = [];
    public List<string> Transitions { get; set; } = [];
    /// <summary>操作の画面項目が画面遷移を起こさない理由（ADR-60）。</summary>
    public string? NoTransition { get; set; }
    public string Description { get; set; } = "";
    public List<ScreenItem> Items { get; set; } = [];
}

public sealed class ItemValidation
{
    public string Id { get; set; } = "";
    public string Rule { get; set; } = "";
    public string? Message { get; set; }
    /// <summary>シナリオで確かめない理由（ADR-49）。指定すると入力チェック確認の対象外として数える。</summary>
    public string? Excluded { get; set; }
}

public sealed class ScreenMessage
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Condition { get; set; }
}

public sealed class Screen
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class ScreenTransition : ITransition
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string Event { get; set; } = "";
    public string? Effect { get; set; }
    public string To { get; set; } = "";
    /// <summary>この画面遷移を起こす操作の画面項目を持たない理由（ADR-60）。</summary>
    public string? NoOperationItem { get; set; }

    [JsonIgnore]
    public bool IsConcreteInterScreen =>
        !string.Equals(From, "*", StringComparison.Ordinal)
        && !string.Equals(To, "*", StringComparison.Ordinal)
        && !string.Equals(From, To, StringComparison.Ordinal);

    public string FormatLabel() =>
        string.IsNullOrWhiteSpace(Effect) ? Event : $"{Event} / {Effect}";
}

public sealed class SystemUseCase
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = ""; // service | user
    public string Refines { get; set; } = "";
    public string? Ui { get; set; }
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Trigger { get; set; } = "";
    public List<string> Preconditions { get; set; } = [];
    public List<SystemObjectUsage> Objects { get; set; } = [];

    // Service use case fields
    public List<ServiceNode> Nodes { get; set; } = [];
    public List<ServiceTransition> Transitions { get; set; } = [];

    // User use case fields
    public List<string> Scope { get; set; } = [];
    public string? Entry { get; set; }

    public List<ExcludedTransitionPair> ExcludedPairs { get; set; } = [];
    public List<SystemScenario> Scenarios { get; set; } = [];
    [JsonIgnore] public string SourceFile { get; set; } = "";
}

public sealed class SystemObjectUsage
{
    public string Object { get; set; } = "";
    public string Usage { get; set; } = "";
}

public sealed class ServiceNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = ""; // start | end | action | decision | merge
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Outcome { get; set; }

    public string FormatDisplayName(IReadOnlyDictionary<string, string>? outcomeNames = null, bool includeEndOutcome = false) =>
        Kind switch
        {
            "start" => "開始",
            "end" => includeEndOutcome && !string.IsNullOrEmpty(Outcome)
                ? $"終了（{(outcomeNames is not null && outcomeNames.TryGetValue(Outcome, out var oname) ? oname : Outcome)}）"
                : "終了",
            "decision" => string.IsNullOrWhiteSpace(Name) ? "分岐" : Name,
            "merge" => string.IsNullOrWhiteSpace(Name) ? "合流" : Name,
            _ => string.IsNullOrWhiteSpace(Name) ? Id : Name,
        };
}

public sealed class ServiceTransition : ITransition
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string? Guard { get; set; }
    public string To { get; set; } = "";
}

public sealed class SystemScenario : Scenario
{
    public string Outcome { get; set; } = "";
    public List<string> Rules { get; set; } = [];
    public List<ScenarioInput> Inputs { get; set; } = [];
}

/// <summary>シナリオで画面遷移を起こす前に、その時点の画面へ入力する値（ADR-45）。</summary>
public sealed class ScenarioInput
{
    public string Transition { get; set; } = "";
    public int? Occurrence { get; set; }
    public List<ScenarioInputValue> Values { get; set; } = [];
}

public sealed class ScenarioInputValue
{
    public string Item { get; set; } = "";
    public string Value { get; set; } = "";
    public string? Violates { get; set; }
}
