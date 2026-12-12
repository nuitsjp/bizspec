namespace BizSpec.Uml;

/// <summary>
/// UML 2.5.1 class diagram model.  The model contains semantic UML elements only;
/// view filters, links and coordinates belong to <see cref="UmlClassRenderOptions"/>.
/// </summary>
public sealed record UmlClassDiagram(string Id, string Name) : IUmlDiagram
{
    public IReadOnlyList<UmlClass> Classes { get; init; } = [];
    public IReadOnlyList<UmlPackage> Packages { get; init; } = [];
    public IReadOnlyList<UmlClassRelationship> Relationships { get; init; } = [];

    public UmlClassDiagram(
        string id,
        string name,
        IReadOnlyList<UmlClass>? classes,
        IReadOnlyList<UmlPackage>? packages,
        IReadOnlyList<UmlClassRelationship>? relationships)
        : this(id, name)
    {
        Classes = classes ?? [];
        Packages = packages ?? [];
        Relationships = relationships ?? [];
    }
}

/// <summary>A UML Classifier represented by a class-shaped node.</summary>
public sealed record UmlClass(string Id, string Name)
{
    public string Description { get; init; } = "";
    public string? PackageId { get; init; }
    public string? Stereotype { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsInterface { get; init; }
    public IReadOnlyList<UmlAttribute> Attributes { get; init; } = [];
    public IReadOnlyList<UmlOperation> Operations { get; init; } = [];
}

/// <summary>A UML Package used as a visual namespace and containment element.</summary>
public sealed record UmlPackage(string Id, string Name)
{
    public string? ParentId { get; init; }
}

/// <summary>A UML Property owned by a class.</summary>
public sealed record UmlAttribute(string Id, string Name)
{
    public string Description { get; init; } = "";
    public UmlVisibility Visibility { get; init; } = UmlVisibility.Unspecified;
    public string? Type { get; init; }
    public string? Multiplicity { get; init; }
    public string? DefaultValue { get; init; }
    public bool IsStatic { get; init; }
    public bool IsReadOnly { get; init; }
}

/// <summary>A UML Operation owned by a class.</summary>
public sealed record UmlOperation(string Id, string Name)
{
    public UmlVisibility Visibility { get; init; } = UmlVisibility.Unspecified;
    public string? ReturnType { get; init; }
    public string? ReturnMultiplicity { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsStatic { get; init; }
    public IReadOnlyList<UmlParameter> Parameters { get; init; } = [];
}

/// <summary>A UML Parameter owned by an operation.</summary>
public sealed record UmlParameter(string Id, string Name)
{
    public UmlParameterDirection Direction { get; init; } = UmlParameterDirection.In;
    public UmlVisibility Visibility { get; init; } = UmlVisibility.Unspecified;
    public string? Type { get; init; }
    public string? Multiplicity { get; init; }
    public string? DefaultValue { get; init; }
}

public enum UmlVisibility
{
    Unspecified,
    Public,
    Protected,
    Private,
    Package,
}

public enum UmlParameterDirection
{
    In,
    Out,
    InOut,
    Return,
}

public enum UmlRelationshipKind
{
    Association,
    Generalization,
    Dependency,
    Realization,
}

public enum UmlAggregationKind
{
    None,
    Shared,
    Composite,
}

/// <summary>
/// One end of an association.  The end ID is independent from the relation ID so
/// that an XMI exporter can reference each Property separately.
/// </summary>
public sealed record UmlAssociationEnd(string Id, string TypeId)
{
    public string? Name { get; init; }
    public string? Multiplicity { get; init; }
    public UmlVisibility Visibility { get; init; } = UmlVisibility.Unspecified;
    public UmlAggregationKind Aggregation { get; init; } = UmlAggregationKind.None;
    public bool IsNavigable { get; init; } = true;
}

/// <summary>A directed UML relationship between two classifiers.</summary>
public sealed record UmlClassRelationship(
    string Id,
    UmlRelationshipKind Kind,
    string SourceId,
    string TargetId)
{
    public string? Name { get; init; }
    public IReadOnlyList<UmlAssociationEnd> Ends { get; init; } = [];

    // A single navigable end disambiguates a self-association. If both ends
    // have the same type and navigability, UML memberEnd order is significant.
    internal bool Reversed => Ends.Count == 2 && (SourceId == TargetId
        ? Ends[0].IsNavigable && !Ends[1].IsNavigable
        : Ends[0].TypeId != SourceId);

    internal UmlAssociationEnd? SourceEnd => Ends.Count == 2 ? Ends[Reversed ? 1 : 0] : null;
    internal UmlAssociationEnd? TargetEnd => Ends.Count == 2 ? Ends[Reversed ? 0 : 1] : null;
}

/// <summary>Coordinates and optional manual hints accepted by the class renderer.</summary>
public sealed class UmlClassViewLayout
{
    public Dictionary<string, UmlClassNodeLayout> Nodes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, UmlClassInheritanceLayout> Inheritances { get; } = new(StringComparer.Ordinal);
    public List<UmlClassEdgeLayout> Edges { get; } = [];
    public Dictionary<string, UmlClassBandLayout> Packages { get; } = new(StringComparer.Ordinal);
}

public sealed record UmlClassNodeLayout(double X, double Y)
{
    public double? Width { get; init; }
    public double? Height { get; init; }
}

public sealed class UmlClassInheritanceLayout
{
    public string? Side { get; init; }
    public double? Anchor { get; init; }
    public double? Bus { get; init; }
    public double? BusX { get; init; }
    public string? ChildSide { get; init; }
    public Dictionary<string, string>? ChildSides { get; init; }
    public Dictionary<string, double>? ChildAnchors { get; init; }
    public string? Label { get; init; }
    public IReadOnlyList<double>? LabelPosition { get; init; }
}

public sealed class UmlClassEdgeLayout
{
    public string From { get; init; } = "";
    public string To { get; init; } = "";
    public string? Label { get; init; }
    public string? FromSide { get; init; }
    public string? ToSide { get; init; }
    public double? FromPosition { get; init; }
    public double? ToPosition { get; init; }
    public List<UmlPoint> Points { get; } = [];
    public UmlPoint? LabelPosition { get; init; }
    public bool Hide { get; init; }
}

public sealed record UmlClassBandLayout(double X, double Y, double Width, double Height);

/// <summary>
/// Rendering concerns deliberately kept out of <see cref="UmlClassDiagram"/>.
/// A link resolver is a presentation callback and is never serialized as UML.
/// </summary>
public sealed class UmlClassRenderOptions
{
    public string? PackageFilter { get; init; }
    public string? FocusClassId { get; init; }
    public string? MarkerSuffix { get; init; }
    public bool IncludeLayoutHandles { get; init; }
    public bool UseSharedMarkers { get; init; }
    public string? DefaultPackageName { get; init; }
    public string? ExternalPackageName { get; init; }
    public UmlClassViewLayout? Layout { get; init; }
    /// <summary>Previously calculated UMLDI coordinates to reuse as a manual view.</summary>
    public UmlLayout? Coordinates { get; init; }
    /// <summary>Maps semantic class IDs to a host view's interaction IDs.</summary>
    public Func<string, string?>? ElementIdResolver { get; init; }
    public Func<string, string?>? ClassLinkResolver { get; init; }
}
