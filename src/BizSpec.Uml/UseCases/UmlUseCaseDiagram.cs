namespace BizSpec.Uml;

public sealed record UmlActor(string Id, string Name, bool IsAbstract = false)
{
    public string Description { get; init; } = "";
}

public sealed record UmlSubject(string Id, string Name);

public sealed record UmlExtensionPoint(string Id, string Name);

public sealed record UmlUseCase(string Id, string Name, bool IsAbstract = false)
{
    public string Description { get; init; } = "";
    public IReadOnlyList<UmlExtensionPoint> ExtensionPoints { get; init; } = [];
}

public enum UmlUseCaseLinkKind { Association, Include, Extend, Generalization }

/// <summary>Include points to the addition, Extend to the extended case, Generalization to the general classifier.</summary>
public sealed record UmlUseCaseLink(string Id, string Source, string Target, UmlUseCaseLinkKind Kind)
{
    public string? Name { get; init; }
    public string? Condition { get; init; }
    public IReadOnlyList<string> ExtensionLocations { get; init; } = [];
}

public sealed record UmlUseCaseDiagram(string Id, string Name, IReadOnlyList<UmlActor> Actors,
    IReadOnlyList<UmlUseCase> UseCases, IReadOnlyList<UmlUseCaseLink> Relationships) : IUmlDiagram
{
    public UmlSubject? Subject { get; init; }
}
