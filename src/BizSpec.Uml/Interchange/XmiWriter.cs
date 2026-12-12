using System.Xml;
using System.Xml.Linq;
using static BizSpec.Uml.UmlXmi;

namespace BizSpec.Uml;

internal sealed partial class XmiWriter(UmlView view, int ordinal)
{
    private readonly string _prefix = $"e{ordinal}_";
    private readonly XElement _package = new("packagedElement", new XAttribute(Xmi + "type", "uml:Package"),
        new XAttribute(Xmi + "id", "p_" + XmlConvert.EncodeLocalName(view.Diagram.Id)),
        new XAttribute("name", view.Diagram.Name));
    private int _serial;

    private string Id(string localId) => _prefix + XmlConvert.EncodeLocalName(localId);
    private string AuxiliaryId() => $"a{ordinal}_{++_serial}";

    private XElement Element(string property, string type, string? id = null, string? name = null)
    {
        var item = new XElement(property, new XAttribute(Xmi + "type", "uml:" + type),
            new XAttribute(Xmi + "id", id is null ? AuxiliaryId() : Id(id)));
        item.SetAttributeValue("name", name);
        return item;
    }

    private XElement PackageElement(string type, string? id, string? name, XElement? owner = null)
    {
        var child = Element("packagedElement", type, id, name);
        (owner ?? _package).Add(child);
        return child;
    }

    private XElement Expression(string property, string text)
    {
        var expression = Element(property, "OpaqueExpression");
        expression.Add(new XElement("body", text));
        return expression;
    }

    private void Comment(XElement owner, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var comment = Element("ownedComment", "Comment");
        comment.SetAttributeValue("annotatedElement", Required(owner, Xmi + "id"));
        comment.Add(new XElement("body", text));
        owner.Add(comment);
    }

    private XElement Constraint(string property, string expression, string? id = null)
    {
        var rule = Element(property, "Constraint", id);
        rule.Add(Expression("specification", expression));
        return rule;
    }

    private void Generalization(XElement owner, string id, string target)
    {
        var link = Element("generalization", "Generalization", id);
        link.SetAttributeValue("general", Id(target));
        owner.Add(link);
    }

    public void Append(XElement model, XElement root)
    {
        string type;
        XElement? behavior = null;
        switch (view.Diagram)
        {
            case UmlUseCaseDiagram d: UseCases(d); type = "UMLUseCaseDiagram"; break;
            case UmlClassDiagram d: Classes(d); type = "UMLClassDiagram"; break;
            case UmlActivity d: behavior = Activity(d); type = "UMLActivityDiagram"; break;
            case UmlStateMachine d: behavior = StateMachine(d); type = "UMLStateMachineDiagram"; break;
            default: throw new NotSupportedException(view.Diagram.GetType().Name);
        }
        model.Add(_package);
        var diagram = new XElement(UmlDi + type,
            new XAttribute("isFrame", false),
            new XAttribute(Xmi + "id", "d_" + XmlConvert.EncodeLocalName(view.Diagram.Id)),
            new XAttribute("name", view.Diagram.Name));
        if (behavior is not null) diagram.SetAttributeValue("modelElement", Required(behavior, Xmi + "id"));
        AppendLayout(diagram);
        root.Add(diagram);
    }

    private void AppendLayout(XElement diagram)
    {
        var endpoints = UmlGeometry.Check(view);
        var shapeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, rect) in view.Layout.Shapes)
        {
            var shape = Graphic("UMLShape", id);
            shapeIds.Add(id, Required(shape, Xmi + "id"));
            shape.Add(Bounds(rect));
            AddLabel(shape, id);
            diagram.Add(shape);
        }
        foreach (var (id, points) in view.Layout.Edges)
        {
            var ends = endpoints[id];
            var edge = Graphic("UMLEdge", id);
            edge.SetAttributeValue("source", shapeIds[ends.Source]);
            edge.SetAttributeValue("target", shapeIds[ends.Target]);
            foreach (var p in points)
                edge.Add(new XElement("waypoint", new XAttribute(Xmi + "type", "dc:Point"),
                    new XAttribute("x", p.X), new XAttribute("y", p.Y)));
            AddLabel(edge, id);
            diagram.Add(edge);
        }

        void AddLabel(XElement owner, string id)
        {
            if (!view.Layout.Labels.TryGetValue(id, out var rect)) return;
            var label = Graphic("UMLLabel", id);
            label.Add(Bounds(rect));
            owner.Add(label);
        }

        XElement Graphic(string type, string id) => new("ownedElement", new XAttribute(Xmi + "type", "umldi:" + type),
            new XAttribute(Xmi + "id", AuxiliaryId()), new XAttribute("modelElement", Id(id)));
    }

    private static XElement Bounds(UmlBounds b)
    {
        return new XElement("bounds", new XAttribute(Xmi + "type", "dc:Bounds"),
            new XAttribute("x", b.X), new XAttribute("y", b.Y),
            new XAttribute("width", b.Width), new XAttribute("height", b.Height));
    }
}
