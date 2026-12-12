namespace BizSpec.Uml;

public sealed record UmlDocument(string Name, IReadOnlyList<UmlView> Diagrams);

public sealed record UmlView(IUmlDiagram Diagram, UmlLayout Layout)
{
    public static UmlView Create(IUmlDiagram diagram)
    {
        UmlValidator.RequireValid(diagram);
        UmlLayout layout = diagram switch
        {
            UmlUseCaseDiagram useCases => new UmlUseCaseRenderer().Layout(useCases),
            UmlClassDiagram classes => new UmlClassRenderer().Layout(classes),
            UmlActivity activity => new UmlActivityRenderer().Layout(activity),
            UmlStateMachine stateMachine => new UmlStateMachineRenderer().Layout(stateMachine),
            _ => throw new NotSupportedException(diagram.GetType().Name)
        };
        return new(diagram, layout);
    }
}

public static partial class UmlValidator
{
    public static IReadOnlyList<UmlDiagnostic> Validate(IUmlDiagram diagram) => diagram switch
    {
        UmlUseCaseDiagram d => Validate(d),
        UmlClassDiagram d => Validate(d),
        UmlActivity d => Validate(d),
        UmlStateMachine d => Validate(d),
        _ => throw new NotSupportedException(diagram.GetType().Name)
    };

    internal static void RequireValid(IUmlDiagram diagram)
    {
        var issues = Validate(diagram);
        if (issues.Count != 0)
            throw new InvalidDataException(string.Join("\n", issues.Select(d => $"{diagram.Id}/{d.ElementId} [{d.Code}] {d.Message}")));
    }
}
