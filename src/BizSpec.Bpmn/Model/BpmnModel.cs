namespace BizSpec.Bpmn;

/// <summary>IDs and references are scoped to one BPMN definitions document.</summary>
public class BpmnElement
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Documentation { get; set; }
}

public sealed class BpmnModel : BpmnElement
{
    public string TargetNamespace { get; set; } = "urn:bizspec:bpmn";
    public List<BpmnImport> Imports { get; set; } = [];
    public List<BpmnItemDefinition> ItemDefinitions { get; set; } = [];
    public List<BpmnProcess> Processes { get; set; } = [];
    public List<BpmnGlobalTask> GlobalTasks { get; set; } = [];
    public List<BpmnCollaboration> Collaborations { get; set; } = [];
    public List<BpmnElement> Messages { get; set; } = [];
    public List<BpmnElement> Signals { get; set; } = [];
    public List<BpmnElement> Errors { get; set; } = [];
    public List<BpmnElement> Escalations { get; set; } = [];
    public List<BpmnDataStore> DataStores { get; set; } = [];
    public List<BpmnCategory> Categories { get; set; } = [];

    public IEnumerable<BpmnElement> Elements()
    {
        yield return this;
        foreach (var item in ItemDefinitions) yield return item;
        foreach (var task in GlobalTasks) yield return task;
        foreach (var resource in Messages.Concat(Signals).Concat(Errors).Concat(Escalations).Concat(DataStores))
            yield return resource;
        foreach (var category in Categories)
        {
            yield return category;
            foreach (var value in category.Values) yield return value;
        }
        foreach (var collaboration in Collaborations)
        {
            yield return collaboration;
            foreach (var pool in collaboration.Participants) yield return pool;
            foreach (var flow in collaboration.Flows) yield return flow;
            foreach (var artifact in collaboration.Artifacts) yield return artifact;
        }
        foreach (var process in Processes)
        {
            yield return process;
            foreach (var element in Contents(process)) yield return element;
        }

        static IEnumerable<BpmnElement> Contents(BpmnProcess process)
        {
            foreach (var element in Lanes(process.LaneSetId, process.Lanes)) yield return element;
            foreach (var node in process.Nodes)
            {
                yield return node;
                if (node.Body is not null)
                    foreach (var child in Contents(node.Body)) yield return child;
            }
            foreach (var flow in process.Flows) yield return flow;
        }

        static IEnumerable<BpmnElement> Lanes(string? setId, List<BpmnLane> lanes)
        {
            if (setId is not null) yield return new BpmnElement { Id = setId };
            foreach (var lane in lanes)
            {
                yield return lane;
                foreach (var child in Lanes(lane.ChildLaneSetId, lane.Children)) yield return child;
            }
        }
    }
}

/// <summary>External model declaration. Its location is never dereferenced.</summary>
public sealed class BpmnImport
{
    public string Namespace { get; set; } = "";
    public string Location { get; set; } = "";
    public string ImportType { get; set; } = "";
}

public sealed class BpmnItemDefinition : BpmnElement
{
    public string? StructureRef { get; set; }
    public string? StructureNamespace { get; set; }
    public bool IsCollection { get; set; }
    public bool Physical { get; set; }
}

public sealed class BpmnDataStore : BpmnElement
{
    public string? ItemSubjectRef { get; set; }
}

/// <summary>A callable task definition, separate from the flow nodes of each process.</summary>
public sealed class BpmnGlobalTask : BpmnElement
{
    public BpmnKind Kind { get; set; } = BpmnKind.Task;
    public string? Implementation { get; set; }
}

public sealed class BpmnCategory : BpmnElement
{
    public List<BpmnElement> Values { get; set; } = [];
}

public sealed class BpmnCollaboration : BpmnElement
{
    public List<BpmnParticipant> Participants { get; set; } = [];
    public List<BpmnFlow> Flows { get; set; } = [];
    public List<BpmnNode> Artifacts { get; set; } = [];
}

public sealed class BpmnParticipant : BpmnElement
{
    public string? ProcessRef { get; set; }
}

public sealed class BpmnLane : BpmnElement
{
    public string? ChildLaneSetId { get; set; }
    public List<BpmnLane> Children { get; set; } = [];
}

public sealed class BpmnProcess : BpmnElement
{
    public string? LaneSetId { get; set; }
    public List<BpmnLane> Lanes { get; set; } = [];
    public List<BpmnNode> Nodes { get; set; } = [];
    public List<BpmnFlow> Flows { get; set; } = [];
}

public enum BpmnKind
{
    Start, End, Catch, Throw, Boundary,
    Task, UserTask, ServiceTask, ManualTask, SendTask, ReceiveTask, BusinessRuleTask, CallActivity, SubProcess,
    Exclusive, Parallel, Inclusive, EventBased,
    DataObject, DataObjectReference, DataStore, DataInput, DataOutput, Annotation, Group
}

public enum BpmnEvent { None, Message, Timer, Signal, Error, Escalation, Conditional, Terminate, Link }
public enum BpmnTimer { Duration, Date, Cycle }
public enum BpmnLoop { None, Standard, Sequential, Parallel }
public enum BpmnFlowKind { Sequence, Message, Association, DataAssociation }
public enum BpmnDirection { None, One, Both }

public sealed class BpmnNode : BpmnElement
{
    public BpmnKind Kind { get; set; }
    public string? Lane { get; set; }
    public BpmnEvent Event { get; set; }
    public BpmnTimer Timer { get; set; }
    /// <summary>Timer value, condition expression or link name.</summary>
    public string? Expression { get; set; }
    /// <summary>Event payload, data store or category value reference.</summary>
    public string? Reference { get; set; }
    public string? ItemSubjectRef { get; set; }
    public string? DataState { get; set; }
    public bool IsCollection { get; set; }
    public string? AttachedTo { get; set; }
    public bool CancelActivity { get; set; } = true;
    public string? CalledElement { get; set; }
    public BpmnLoop Loop { get; set; }
    public string? DefaultFlow { get; set; }
    public bool Instantiate { get; set; }
    public bool ParallelEvents { get; set; }
    /// <summary>Embedded subprocess content shares the enclosing node's identity.</summary>
    public BpmnProcess? Body { get; set; }

    public bool IsActivity => Kind is BpmnKind.Task or BpmnKind.UserTask or BpmnKind.ServiceTask or BpmnKind.BusinessRuleTask
        or BpmnKind.ManualTask or BpmnKind.SendTask or BpmnKind.ReceiveTask or BpmnKind.CallActivity or BpmnKind.SubProcess;
    public bool IsEvent => Kind is BpmnKind.Start or BpmnKind.End or BpmnKind.Catch or BpmnKind.Throw or BpmnKind.Boundary;
    public bool IsGateway => Kind is BpmnKind.Exclusive or BpmnKind.Parallel or BpmnKind.Inclusive or BpmnKind.EventBased;
    public bool IsProcessPort => Kind is BpmnKind.DataInput or BpmnKind.DataOutput;
    public bool IsData => IsProcessPort || Kind is BpmnKind.DataObject or BpmnKind.DataObjectReference or BpmnKind.DataStore;
    public bool IsArtifact => Kind is BpmnKind.Annotation or BpmnKind.Group;

    internal string DisplayName(IReadOnlyDictionary<string, BpmnElement> elements)
    {
        var name = Name.Length == 0 && (IsData || IsArtifact) && Reference is { } id ? elements[id].Name : Name;
        if (DataState is not { Length: > 0 }) return name;
        var state = $"[{DataState}]";
        if (name.EndsWith(state, StringComparison.Ordinal)) return name;
        return name.Length == 0 ? state : $"{name} {state}";
    }
}

public sealed class BpmnFlow : BpmnElement
{
    public BpmnFlowKind Kind { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string? Condition { get; set; }
    public string? MessageRef { get; set; }
    public BpmnDirection Direction { get; set; }
}
