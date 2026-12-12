namespace BizSpec.Uml;

/// <summary>UML 2.5.1, PseudostateKind (§14.5).</summary>
public enum UmlPseudostateKind
{
    Initial, DeepHistory, ShallowHistory, Join, Fork, Junction, Choice, EntryPoint, ExitPoint, Terminate
}

public enum UmlTransitionKind { External, Internal, Local }

// A completion transition has no explicit trigger.
public enum UmlEventKind { Any, Call, Change, Signal, Time }

public sealed record UmlEvent(string Id, string Name, UmlEventKind Kind = UmlEventKind.Signal)
{
    public bool IsRelative { get; init; }
}

public sealed record UmlGuard(string Id, string Expression);

public sealed record UmlEffect(string Id, string Body);

public abstract record UmlVertex(string Id, string Name);

public sealed record UmlState(string Id, string Name) : UmlVertex(Id, Name)
{
    public string Description { get; init; } = "";
    public UmlEffect? Entry { get; init; }
    public UmlEffect? DoActivity { get; init; }
    public UmlEffect? Exit { get; init; }
    public IReadOnlyList<UmlPseudostate> ConnectionPoints { get; init; } = [];
    public IReadOnlyList<UmlRegion> Regions { get; init; } = [];
    public IReadOnlyList<UmlTransition> InternalTransitions { get; init; } = [];
    public bool IsComposite => Regions.Count > 0;
    public bool IsOrthogonal => Regions.Count > 1;
}

public sealed record UmlPseudostate(string Id, UmlPseudostateKind Kind, string Name = "") : UmlVertex(Id, Name);

public sealed record UmlFinalState(string Id, string Name = "") : UmlVertex(Id, Name);

public sealed record UmlRegion(string Id, string Name = "")
{
    public IReadOnlyList<UmlState> States { get; init; } = [];
    public IReadOnlyList<UmlPseudostate> Pseudostates { get; init; } = [];
    public IReadOnlyList<UmlFinalState> FinalStates { get; init; } = [];
    public IReadOnlyList<UmlTransition> Transitions { get; init; } = [];
    public IReadOnlyList<UmlVertex> Vertices => [.. States, .. Pseudostates, .. FinalStates];
}

public sealed record UmlTransition(string Id, string SourceId, string TargetId)
{
    public UmlTransition(string id, string sourceId, string targetId, string eventName) : this(id, sourceId, targetId)
    {
        Triggers = [new UmlEvent($"{id}:event", eventName)];
    }

    public UmlTransitionKind Kind { get; init; } = UmlTransitionKind.External;
    public IReadOnlyList<UmlEvent> Triggers { get; init; } = [];
    public UmlGuard? Guard { get; init; }
    public UmlEffect? Effect { get; init; }

    public bool IsSelf => SourceId == TargetId;
    public string EventText => string.Join(", ", Triggers.Select(t => t.Kind switch
    {
        UmlEventKind.Time => t.IsRelative ? $"after ({t.Name})" : $"at ({t.Name})",
        UmlEventKind.Change => $"when ({t.Name})",
        UmlEventKind.Any => "all",
        _ => t.Name
    }));
    public string? GuardText => Guard?.Expression;
    public string? EffectText => Effect?.Body;

    public string FormatLabel()
    {
        var guard = string.IsNullOrWhiteSpace(GuardText) ? "" : $" [{GuardText}]";
        var effect = string.IsNullOrWhiteSpace(EffectText) ? "" : $" / {EffectText}";
        return (EventText + guard + effect).TrimStart();
    }
}

public sealed record UmlStateMachine(string Id, string Name) : IUmlDiagram
{
    public string Description { get; init; } = "";
    public IReadOnlyList<UmlRegion> Regions { get; init; } = [];
    public IReadOnlyList<UmlPseudostate> ConnectionPoints { get; init; } = [];
}
