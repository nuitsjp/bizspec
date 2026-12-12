namespace BizSpec.Bpmn;

public readonly record struct BpmnPoint(double X, double Y);
public enum BpmnMessageVisibleKind { Initiating, NonInitiating }

public readonly record struct BpmnBounds(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double Cx => X + Width / 2;
    public double Cy => Y + Height / 2;
}

public sealed record BpmnShape(string Element, BpmnBounds Bounds)
{
    public bool LabelVisible { get; init; } = true;
    public BpmnBounds? Label { get; init; }
    public bool? Expanded { get; init; }
    public bool? Horizontal { get; init; }
    public bool? MarkerVisible { get; init; }
}

public sealed record BpmnEdge(string Element, IReadOnlyList<BpmnPoint> Points)
{
    /// <summary>Visible endpoints when they differ from the flow's semantic endpoints, e.g. a collapsed subprocess.</summary>
    public string? SourceElement { get; init; }
    public string? TargetElement { get; init; }
    public BpmnMessageVisibleKind? MessageVisibleKind { get; init; }
    public bool LabelVisible { get; init; } = true;
    public BpmnBounds? Label { get; init; }
    public bool IsLoop { get; init; }
}

/// <summary>BPMN DI plane. Coordinates are absolute, including nested shapes.</summary>
public sealed class BpmnDiagram
{
    public required string Id { get; init; }
    public required string Root { get; init; }
    public string Name { get; init; } = "";
    public List<BpmnShape> Shapes { get; } = [];
    public List<BpmnEdge> Edges { get; } = [];
}

public sealed record BpmnDocument(BpmnModel Model, IReadOnlyList<BpmnDiagram> Diagrams);
