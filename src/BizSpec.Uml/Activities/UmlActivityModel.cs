namespace BizSpec.Uml;

/// <summary>UML 2.5.1 activity-node kinds used by the independent activity module.</summary>
public enum UmlActivityNodeKind
{
    Initial,
    ActivityFinal,
    FlowFinal,
    Action,
    Decision,
    Merge,
    Fork,
    Join,
    CentralBuffer,
    DataStore,
}

/// <summary>UML 2.5.1 activity-edge kinds.</summary>
public enum UmlActivityEdgeKind
{
    ControlFlow,
    ObjectFlow,
}

/// <summary>Ordering semantics of an object flow, when the source or target specifies one.</summary>
public enum UmlObjectFlowOrdering
{
    Unordered,
    Ordered,
    Lifo,
    Fifo,
}

/// <summary>Orientation of a fork or join bar.</summary>
public enum UmlForkJoinOrientation
{
    Horizontal,
    Vertical,
}

/// <summary>A UML constraint attached to an activity element.</summary>
public sealed record UmlConstraint(string Id, string Expression, string? Kind = null);

/// <summary>A UML input pin. Pin IDs are scoped to the containing activity.</summary>
public sealed record UmlInputPin(string Id, string Name, string? Type = null)
{
    public string? Multiplicity { get; init; }
}

/// <summary>A UML output pin. Pin IDs are scoped to the containing activity.</summary>
public sealed record UmlOutputPin(string Id, string Name, string? Type = null)
{
    public string? Multiplicity { get; init; }
}

/// <summary>Base type for UML activity nodes.</summary>
public abstract record UmlActivityNode(string Id, string Name = "")
{
    public string Description { get; init; } = "";
    public string? PartitionId { get; init; }
    public IReadOnlyList<UmlConstraint> Constraints { get; init; } = [];
    public abstract UmlActivityNodeKind Kind { get; }
}

/// <summary>UML InitialNode.</summary>
public sealed record UmlInitialNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.Initial;
}

/// <summary>UML ActivityFinalNode. Reaching it terminates the activity.</summary>
public sealed record UmlActivityFinalNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.ActivityFinal;
}

/// <summary>UML FlowFinalNode. Reaching it terminates only the incoming flow.</summary>
public sealed record UmlFlowFinalNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.FlowFinal;
}

/// <summary>UML Action. Pins preserve input/output semantics instead of flattening them into text.</summary>
public sealed record UmlActionNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.Action;
    public IReadOnlyList<UmlInputPin> Inputs { get; init; } = [];
    public IReadOnlyList<UmlOutputPin> Outputs { get; init; } = [];
}

/// <summary>UML DecisionNode.</summary>
public sealed record UmlDecisionNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.Decision;
}

/// <summary>UML MergeNode.</summary>
public sealed record UmlMergeNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.Merge;
}

/// <summary>UML ForkNode.</summary>
public sealed record UmlForkNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.Fork;
    public UmlForkJoinOrientation Orientation { get; init; } = UmlForkJoinOrientation.Horizontal;
}

/// <summary>UML JoinNode.</summary>
public sealed record UmlJoinNode(string Id, string Name = "") : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.Join;
    public UmlForkJoinOrientation Orientation { get; init; } = UmlForkJoinOrientation.Horizontal;
}

/// <summary>UML CentralBufferNode.</summary>
public sealed record UmlCentralBufferNode(string Id, string Name = "", string? Type = null) : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.CentralBuffer;
    public UmlObjectFlowOrdering Ordering { get; init; } = UmlObjectFlowOrdering.Unordered;
}

/// <summary>UML DataStoreNode.</summary>
public sealed record UmlDataStoreNode(string Id, string Name = "", string? Type = null) : UmlActivityNode(Id, Name)
{
    public override UmlActivityNodeKind Kind => UmlActivityNodeKind.DataStore;
}

/// <summary>Base type for UML activity edges.</summary>
public abstract record UmlActivityEdge(
    string Id,
    string Source,
    string Target,
    string? Guard = null,
    string? Name = null)
{
    public string? SourcePinId { get; init; }
    public string? TargetPinId { get; init; }
    public IReadOnlyList<UmlConstraint> Constraints { get; init; } = [];
    public abstract UmlActivityEdgeKind Kind { get; }
}

/// <summary>UML ControlFlow.</summary>
public sealed record UmlControlFlow(
    string Id,
    string Source,
    string Target,
    string? Guard = null,
    string? Name = null) : UmlActivityEdge(Id, Source, Target, Guard, Name)
{
    public override UmlActivityEdgeKind Kind => UmlActivityEdgeKind.ControlFlow;
}

/// <summary>UML ObjectFlow.</summary>
public sealed record UmlObjectFlow(
    string Id,
    string Source,
    string Target,
    string? Guard = null,
    string? Name = null) : UmlActivityEdge(Id, Source, Target, Guard, Name)
{
    public override UmlActivityEdgeKind Kind => UmlActivityEdgeKind.ObjectFlow;
}

/// <summary>UML ActivityPartition.</summary>
public sealed record UmlActivityPartition
{
    public UmlActivityPartition(string id, string name, IEnumerable<string>? nodeIds = null)
    {
        Id = id;
        Name = name;
        NodeIds = nodeIds?.ToArray() ?? [];
    }

    public string Id { get; init; }
    public string Name { get; init; }
    public IReadOnlyList<string> NodeIds { get; init; }
    public string? Represents { get; init; }
    public bool IsExternal { get; init; }
}

/// <summary>A UML InterruptibleActivityRegion.</summary>
public sealed record UmlInterruptibleActivityRegion
{
    public UmlInterruptibleActivityRegion(string id, string name, IEnumerable<string>? nodeIds = null)
    {
        Id = id;
        Name = name;
        NodeIds = nodeIds?.ToArray() ?? [];
    }

    public string Id { get; init; }
    public string Name { get; init; }
    public IReadOnlyList<string> NodeIds { get; init; }
    public IReadOnlyList<string> InterruptingEdgeIds { get; init; } = [];
}

/// <summary>
/// A UML 2.5.1 Activity view. The collections contain UML elements, not copies of the
/// BizSpec logical model, and all IDs are stable within this activity.
/// </summary>
public sealed record UmlActivity : IUmlDiagram
{
    public UmlActivity() : this("", "") { }

    public UmlActivity(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public UmlActivity(
        string id,
        string name,
        IEnumerable<UmlActivityNode> nodes,
        IEnumerable<UmlActivityEdge> edges,
        IEnumerable<UmlActivityPartition>? partitions = null,
        IEnumerable<UmlConstraint>? constraints = null,
        IEnumerable<UmlInterruptibleActivityRegion>? interruptibleRegions = null)
        : this(id, name)
    {
        Nodes = nodes?.ToArray() ?? throw new ArgumentNullException(nameof(nodes));
        Edges = edges?.ToArray() ?? throw new ArgumentNullException(nameof(edges));
        Partitions = partitions?.ToArray() ?? [];
        Constraints = constraints?.ToArray() ?? [];
        InterruptibleRegions = interruptibleRegions?.ToArray() ?? [];
    }

    public string Id { get; init; }
    public string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<UmlActivityNode> Nodes { get; init; } = [];
    public IReadOnlyList<UmlActivityEdge> Edges { get; init; } = [];
    public IReadOnlyList<UmlActivityPartition> Partitions { get; init; } = [];
    public IReadOnlyList<UmlConstraint> Constraints { get; init; } = [];
    public IReadOnlyList<UmlInterruptibleActivityRegion> InterruptibleRegions { get; init; } = [];
}
