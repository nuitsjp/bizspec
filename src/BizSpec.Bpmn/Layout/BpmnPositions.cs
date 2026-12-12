namespace BizSpec.Bpmn;

public class BpmnPositions
{
    public Dictionary<string, BpmnPosition> Nodes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, BpmnEdgeLayout> Edges { get; set; } = new(StringComparer.Ordinal);
}

public sealed class BpmnPosition
{
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? W { get; set; }
    public double? H { get; set; }
    public bool? Expanded { get; set; }
    public bool? MarkerVisible { get; set; }
    public List<double>? LabelPos { get; set; }
}

public sealed class BpmnEdgeLayout
{
    public BpmnMessageVisibleKind? MessageVisibleKind { get; set; }
    public List<List<double>> Points { get; set; } = [];
    public List<double>? LabelPos { get; set; }
}
