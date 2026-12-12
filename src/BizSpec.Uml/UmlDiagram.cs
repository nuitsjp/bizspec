namespace BizSpec.Uml;

/// <summary>One view of a UML subject. Element identifiers are local to this view.</summary>
public interface IUmlDiagram
{
    string Id { get; }
    string Name { get; }
}

public static class UmlVersion
{
    public const string Number = "2.5.1";
    public const string Specification = "https://www.omg.org/spec/UML/2.5.1/";
}

public sealed record UmlDiagnostic(string Code, string ElementId, string Message);

public readonly record struct UmlPoint(double X, double Y);

public readonly record struct UmlBounds(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double Cx => X + Width / 2;
    public double Cy => Y + Height / 2;
}

/// <summary>Absolute coordinates in the diagram plane, keyed by semantic element ID.</summary>
public sealed class UmlLayout
{
    public Dictionary<string, UmlBounds> Shapes { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, IReadOnlyList<UmlPoint>> Edges { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, UmlBounds> Labels { get; } = new(StringComparer.Ordinal);
}
