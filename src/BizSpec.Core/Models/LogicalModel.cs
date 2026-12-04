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
    public ClassDiagramLayout? ClassDiagramLayout { get; init; }

    public IReadOnlyList<UserInterface> UserInterfaces => Systems.SelectMany(s => s.UserInterfaces).ToList();
    public IReadOnlyList<SystemUseCase> SystemUseCases => Systems.SelectMany(s => s.SystemUseCases).ToList();

    public bool HasSystemLayer => Systems.Count > 0;
}

public sealed class ClassDiagramLayout
{
    public Dictionary<string, ClassDiagramViewLayout> Views { get; set; } = new(StringComparer.Ordinal);
    public string SourceFile { get; set; } = "";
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
    public List<UserInterface> UserInterfaces { get; set; } = [];
    public List<SystemUseCase> SystemUseCases { get; set; } = [];
    public string SourceFile { get; set; } = "";
}

public sealed class Manifest
{
    public string SchemaVersion { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string SourceFile { get; set; } = "";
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
    public string SourceFile { get; set; } = "";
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
    public List<StateAxis> StateAxes { get; set; } = [];
    public string SourceFile { get; set; } = "";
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

public sealed class StateAxis
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<ObjectState> States { get; set; } = [];
}

public sealed class ObjectState
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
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
    public string SourceFile { get; set; } = "";
}

public sealed class TaskObjectRef
{
    public string Object { get; set; } = "";
    public List<string> Access { get; set; } = [];
    public List<StateRef> PreconditionStates { get; set; } = [];
}

public sealed class StateRef
{
    public string Axis { get; set; } = "";
    public string State { get; set; } = "";
}

public sealed class TaskOutcome
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Postconditions { get; set; } = [];
    public List<StateChange> StateChanges { get; set; } = [];
}

public sealed class StateChange
{
    public string Object { get; set; } = "";
    public string Axis { get; set; } = "";
    public string State { get; set; } = "";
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
    public string SourceFile { get; set; } = "";
}

public sealed class BusinessNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = ""; // start | end | fork | join | task
    public string? Task { get; set; }
    public string? Name { get; set; }
    public List<string> Postconditions { get; set; } = [];
    public List<StateChange> StateChanges { get; set; } = [];
}

public sealed class BusinessTransition
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string? Outcome { get; set; }
    public string To { get; set; } = "";
}

public sealed class BusinessScenario
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public List<string> Preconditions { get; set; } = [];
    public List<string> Path { get; set; } = [];
    public List<string> Steps { get; set; } = [];
    public string Expected { get; set; } = "";
}

public sealed class UserInterface
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string InitialScreen { get; set; } = "";
    public List<Screen> Screens { get; set; } = [];
    public List<ScreenTransition> Transitions { get; set; } = [];
    public string SystemId { get; set; } = "";
    public string SourceFile { get; set; } = "";
}

public sealed class Screen
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class ScreenTransition
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string Event { get; set; } = "";
    public string? Effect { get; set; }
    public string To { get; set; } = "";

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
    public string SystemId { get; set; } = "";
    public string SourceFile { get; set; } = "";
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
}

public sealed class ServiceTransition
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string? Guard { get; set; }
    public string To { get; set; } = "";
}

public sealed class SystemScenario
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public List<string> Preconditions { get; set; } = [];
    public string Outcome { get; set; } = "";
    public List<string> Path { get; set; } = [];
    public List<SystemScenarioStep> Steps { get; set; } = [];
    public string Expected { get; set; } = "";
}

public sealed class SystemScenarioStep
{
    public string? Actor { get; set; }
    public string? System { get; set; }
}
