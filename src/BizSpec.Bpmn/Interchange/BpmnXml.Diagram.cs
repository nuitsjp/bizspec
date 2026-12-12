using System.Globalization;
using System.Xml.Linq;

namespace BizSpec.Bpmn;

public static partial class BpmnXml
{
    private static XElement WriteDiagram(BpmnDiagram diagram, IdPool ids,
        IReadOnlyDictionary<string, BpmnElement> elements)
    {
        var plane = new XElement(BpmnDi + "BPMNPlane",
            new XAttribute("id", ids.Create($"{diagram.Id}_plane")),
            new XAttribute("bpmnElement", diagram.Root));
        // A connector may refer to a shape or another connector later in this plane.
        var depictionIds = diagram.Shapes.ToDictionary(s => s.Element, s => ids.Create($"{s.Element}_shape"));
        foreach (var edge in diagram.Edges)
            depictionIds.Add(edge.Element, ids.Create($"{edge.Element}_edge"));
        foreach (var shape in diagram.Shapes)
        {
            var element = new XElement(BpmnDi + "BPMNShape",
                new XAttribute("id", depictionIds[shape.Element]),
                new XAttribute("bpmnElement", shape.Element),
                WriteBounds(shape.Bounds), WriteLabel(shape.LabelVisible, shape.Label));
            element.SetAttributeValue("isHorizontal", shape.Horizontal);
            element.SetAttributeValue("isExpanded", shape.Expanded);
            element.SetAttributeValue("isMarkerVisible", shape.MarkerVisible);
            plane.Add(element);
        }
        foreach (var edge in diagram.Edges)
        {
            var source = edge.SourceElement;
            var target = edge.TargetElement;
            // BPMN 2.0.2 §12.3.3. A hidden dataInput/dataOutput is drawn at its owner's border.
            if (elements.GetValueOrDefault(edge.Element) is BpmnFlow { Kind: BpmnFlowKind.DataAssociation } flow)
            {
                if (elements[flow.From] is BpmnNode { IsData: true } && depictionIds.ContainsKey(flow.To))
                    target ??= flow.To;
                if (elements[flow.To] is BpmnNode { IsData: true } && depictionIds.ContainsKey(flow.From))
                    source ??= flow.From;
            }
            var element = new XElement(BpmnDi + "BPMNEdge",
                new XAttribute("id", depictionIds[edge.Element]),
                new XAttribute("bpmnElement", edge.Element),
                edge.Points.Select(p => new XElement(Di + "waypoint",
                    new XAttribute("x", p.X), new XAttribute("y", p.Y))),
                WriteLabel(edge.LabelVisible, edge.Label));
            element.SetAttributeValue("sourceElement", Endpoint(depictionIds, source, diagram.Id));
            element.SetAttributeValue("targetElement", Endpoint(depictionIds, target, diagram.Id));
            element.SetAttributeValue("messageVisibleKind", edge.MessageVisibleKind switch
            {
                BpmnMessageVisibleKind.Initiating => "initiating",
                BpmnMessageVisibleKind.NonInitiating => "non_initiating",
                _ => null,
            });
            plane.Add(element);
        }
        var result = new XElement(BpmnDi + "BPMNDiagram", new XAttribute("id", diagram.Id), plane);
        if (diagram.Name.Length > 0)
            result.SetAttributeValue("name", diagram.Name);
        return result;
    }

    private static XElement WriteBounds(BpmnBounds bounds) => new(Dc + "Bounds",
        new XAttribute("x", bounds.X), new XAttribute("y", bounds.Y),
        new XAttribute("width", bounds.Width), new XAttribute("height", bounds.Height));

    private static XElement? WriteLabel(bool visible, BpmnBounds? label) =>
        visible ? new XElement(BpmnDi + "BPMNLabel", label is { } bounds ? WriteBounds(bounds) : null) : null;

    private static BpmnDiagram ReadDiagram(XElement element, IdPool ids)
    {
        var plane = RequiredChild(element, BpmnDi + "BPMNPlane");
        var result = new BpmnDiagram
        {
            Id = (string?)element.Attribute("id") ?? ids.Create("Diagram"),
            Name = (string?)element.Attribute("name") ?? "",
            Root = RequiredReference(plane, "bpmnElement")
        };
        var depictedElements = new Dictionary<string, string>();
        foreach (var item in plane.Elements())
        {
            if ((item.Name == BpmnDi + "BPMNShape" || item.Name == BpmnDi + "BPMNEdge") &&
                item.Attribute("id") is { } id && !depictedElements.TryAdd(id.Value, RequiredReference(item, "bpmnElement")))
                throw new InvalidDataException($"Duplicate DI id '{id.Value}' in diagram '{result.Id}'.");
        }
        foreach (var item in plane.Elements())
        {
            if (item.Name == Di + "extension")
                continue;
            var reference = RequiredReference(item, "bpmnElement");
            var label = item.Element(BpmnDi + "BPMNLabel");
            BpmnBounds? bounds = label?.Element(Dc + "Bounds") is { } box ? ReadBounds(box) : null;
            if (item.Name == BpmnDi + "BPMNShape")
            {
                result.Shapes.Add(new BpmnShape(reference, ReadBounds(RequiredChild(item, Dc + "Bounds")))
                {
                    LabelVisible = label is not null,
                    Label = bounds,
                    Horizontal = Boolean(item, "isHorizontal"),
                    Expanded = Boolean(item, "isExpanded"),
                    MarkerVisible = Boolean(item, "isMarkerVisible")
                });
            }
            else if (item.Name == BpmnDi + "BPMNEdge")
            {
                var points = item.Elements(Di + "waypoint")
                    .Select(p => new BpmnPoint(Number(p, "x"), Number(p, "y"))).ToList();
                if (points.Count < 2)
                    throw new InvalidDataException($"BPMN edge '{reference}' requires at least two waypoints.");
                result.Edges.Add(new BpmnEdge(reference, points)
                {
                    SourceElement = Endpoint(depictedElements, Reference(item, "sourceElement"), result.Id),
                    TargetElement = Endpoint(depictedElements, Reference(item, "targetElement"), result.Id),
                    MessageVisibleKind = ((string?)item.Attribute("messageVisibleKind")) switch
                    {
                        "initiating" => BpmnMessageVisibleKind.Initiating,
                        "non_initiating" => BpmnMessageVisibleKind.NonInitiating,
                        null => null,
                        _ => throw Unsupported(item),
                    },
                    LabelVisible = label is not null,
                    Label = bounds
                });
            }
            else
                throw Unsupported(item);
        }
        return result;
    }

    private static string? Endpoint(IReadOnlyDictionary<string, string> mapping, string? id, string diagram)
    {
        if (id is null)
            return null;
        return mapping.TryGetValue(id, out var endpoint) ? endpoint :
            throw new InvalidDataException($"Unknown endpoint '{id}' in BPMN diagram '{diagram}'.");
    }

    private static BpmnBounds ReadBounds(XElement element) => new(
        Number(element, "x"), Number(element, "y"), Number(element, "width"), Number(element, "height"));

    private static double Number(XElement element, string attribute)
    {
        var text = Required(element, attribute);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            return value;
        throw new InvalidDataException($"Invalid {element.Name.LocalName} coordinate {attribute}='{text}'.");
    }
}
