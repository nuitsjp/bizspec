using System.Xml.Linq;
using static BizSpec.Uml.UmlXmi;

namespace BizSpec.Uml;

internal sealed partial class XmiWriter
{
    private XElement Activity(UmlActivity activity)
    {
        var result = PackageElement("Activity", null, activity.Name);
        Comment(result, activity.Description);
        void Rules(IEnumerable<UmlConstraint> constraints, string? ownerId)
        {
            foreach (var constraint in constraints)
            {
                var rule = Constraint("ownedRule", constraint.Expression, constraint.Id);
                rule.SetAttributeValue("name", constraint.Kind);
                if (ownerId is not null) rule.SetAttributeValue("constrainedElement", Id(ownerId));
                result.Add(rule);
            }
        }

        Rules(activity.Constraints, null);
        foreach (var p in activity.Partitions)
        {
            var group = Element("group", "ActivityPartition", p.Id, p.Name);
            if (p.IsExternal) group.SetAttributeValue("isExternal", true);
            if (p.Represents is not null) group.SetAttributeValue("represents", Id(p.Represents));
            var members = p.NodeIds.Concat(activity.Nodes.Where(n => n.PartitionId == p.Id).Select(n => n.Id)).Distinct().ToList();
            if (members.Count > 0) group.SetAttributeValue("node", string.Join(" ", members.Select(Id)));
            result.Add(group);
        }
        foreach (var r in activity.InterruptibleRegions)
        {
            var region = Element("group", "InterruptibleActivityRegion", r.Id, r.Name);
            if (r.NodeIds.Count > 0) region.SetAttributeValue("node", string.Join(" ", r.NodeIds.Select(Id)));
            if (r.InterruptingEdgeIds.Count > 0) region.SetAttributeValue("interruptingEdge", string.Join(" ", r.InterruptingEdgeIds.Select(Id)));
            result.Add(region);
        }
        foreach (var n in activity.Nodes)
        {
            var type = n.Kind == UmlActivityNodeKind.Action ? "OpaqueAction" : n.Kind + "Node";
            var node = Element("node", type, n.Id, n.Name);
            Comment(node, n.Description);
            if (n.PartitionId is not null) node.SetAttributeValue("inPartition", Id(n.PartitionId));
            switch (n)
            {
                case UmlActionNode action:
                    foreach (var pin in action.Inputs)
                    {
                        var item = Element("inputValue", "InputPin", pin.Id, pin.Name);
                        Typed(item, pin.Type, pin.Multiplicity);
                        node.Add(item);
                    }
                    foreach (var pin in action.Outputs)
                    {
                        var item = Element("outputValue", "OutputPin", pin.Id, pin.Name);
                        Typed(item, pin.Type, pin.Multiplicity);
                        node.Add(item);
                    }
                    break;
                case UmlCentralBufferNode buffer:
                    Typed(node, buffer.Type, null);
                    node.SetAttributeValue("ordering", buffer.Ordering switch
                    {
                        UmlObjectFlowOrdering.Fifo => "FIFO", UmlObjectFlowOrdering.Lifo => "LIFO", _ => Literal(buffer.Ordering)
                    });
                    break;
                case UmlDataStoreNode store:
                    Typed(node, store.Type, null);
                    break;
            }
            Rules(n.Constraints, n.Id);
            result.Add(node);
        }
        foreach (var e in activity.Edges)
        {
            var edge = Element("edge", e.Kind.ToString(), e.Id, e.Name);
            edge.SetAttributeValue("source", Id(e.SourcePinId ?? e.Source));
            edge.SetAttributeValue("target", Id(e.TargetPinId ?? e.Target));
            if (e.Guard is not null) edge.Add(Expression("guard", e.Guard));
            Rules(e.Constraints, e.Id);
            result.Add(edge);
        }
        return result;
    }
}

internal sealed partial class XmiReader
{
    private UmlActivity Activity(XElement activity, string id, string name, XElement? graphic)
    {
        var constraints = activity.Elements("ownedRule").ToLookup(e => (string?)e.Attribute("constrainedElement"));
        foreach (var rule in activity.Elements("ownedRule"))
        {
            if (rule.Attribute("constrainedElement") is not { } constrained) continue;
            var owner = Reference(rule, constrained.Value);
            if (owner.Parent != activity || (owner.Name != "node" && owner.Name != "edge"))
                throw Error(rule, "制約の対象には同じアクティビティのノードかフローを指定してください。");
        }
        UmlConstraint[] Rules(string? owner) => constraints[owner].Select(rule => new UmlConstraint(Local(rule),
            Body(rule.Element("specification")) ?? throw Error(rule, "制約の式を指定してください。"), (string?)rule.Attribute("name"))).ToArray();
        string[] Members(XElement e, string property) =>
            References((string?)e.Attribute(property)).Select(key => Local(Reference(e, key))).ToArray();
        var partitions = new List<UmlActivityPartition>();
        var regions = new List<UmlInterruptibleActivityRegion>();
        foreach (var g in activity.Elements("group"))
        {
            switch (TypeOf(g))
            {
                case "ActivityPartition":
                    partitions.Add(new(Local(g), Name(g), Members(g, "node"))
                    {
                        IsExternal = Flag(g, "isExternal"),
                        Represents = g.Attribute("represents") is null ? null : Ref(g, "represents")
                    });
                    break;
                case "InterruptibleActivityRegion":
                    regions.Add(new(Local(g), Name(g), Members(g, "node")) { InterruptingEdgeIds = Members(g, "interruptingEdge") });
                    break;
                default: throw Error(g, $"このグループは読み込めません。'{TypeOf(g)}'");
            }
        }
        var nodes = new List<UmlActivityNode>();
        var pins = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in activity.Elements("node"))
        {
            var key = Local(n);
            var title = Name(n);
            UmlActivityNode node = TypeOf(n) switch
            {
                "InitialNode" => new UmlInitialNode(key, title),
                "ActivityFinalNode" => new UmlActivityFinalNode(key, title),
                "FlowFinalNode" => new UmlFlowFinalNode(key, title),
                "DecisionNode" => new UmlDecisionNode(key, title),
                "MergeNode" => new UmlMergeNode(key, title),
                "ForkNode" => new UmlForkNode(key, title) { Orientation = Orientation(n, graphic) },
                "JoinNode" => new UmlJoinNode(key, title) { Orientation = Orientation(n, graphic) },
                "OpaqueAction" => new UmlActionNode(key, title)
                {
                    Inputs = n.Elements("inputValue").Select(pin => new UmlInputPin(Local(pin), Name(pin), TypeName(pin))
                        { Multiplicity = Multiplicity(pin) }).ToList(),
                    Outputs = n.Elements("outputValue").Select(pin => new UmlOutputPin(Local(pin), Name(pin), TypeName(pin))
                        { Multiplicity = Multiplicity(pin) }).ToList()
                },
                "CentralBufferNode" => new UmlCentralBufferNode(key, title, TypeName(n))
                {
                    Ordering = (string?)n.Attribute("ordering") switch
                    {
                        "FIFO" or null => UmlObjectFlowOrdering.Fifo,
                        "LIFO" => UmlObjectFlowOrdering.Lifo,
                        _ => EnumValue(n, "ordering", UmlObjectFlowOrdering.Unordered)
                    }
                },
                "DataStoreNode" => new UmlDataStoreNode(key, title, TypeName(n)),
                _ => throw Error(n, $"このアクティビティの節点は読み込めません。'{TypeOf(n)}'")
            };
            foreach (var p in n.Elements("inputValue").Concat(n.Elements("outputValue"))) pins.Add(Local(p), key);
            nodes.Add(node with
            {
                Description = Description(n),
                PartitionId = n.Attribute("inPartition") is null ? null : Ref(n, "inPartition"),
                Constraints = Rules(Required(n, Xmi + "id"))
            });
        }
        var edges = new List<UmlActivityEdge>();
        foreach (var e in activity.Elements("edge"))
        {
            var start = Ref(e, "source");
            var end = Ref(e, "target");
            var source = pins.GetValueOrDefault(start, start);
            var target = pins.GetValueOrDefault(end, end);
            var guard = Body(e.Element("guard"));
            var label = (string?)e.Attribute("name");
            UmlActivityEdge edge = TypeOf(e) switch
            {
                "ControlFlow" => new UmlControlFlow(Local(e), source, target, guard, label),
                "ObjectFlow" => new UmlObjectFlow(Local(e), source, target, guard, label),
                _ => throw Error(e, $"このフローは読み込めません。'{TypeOf(e)}'")
            };
            edges.Add(edge with
            {
                SourcePinId = source != start ? start : null,
                TargetPinId = target != end ? end : null,
                Constraints = Rules(Required(e, Xmi + "id"))
            });
        }
        return new(id, name, nodes, edges, partitions, Rules(null), regions) { Description = Description(activity) };
    }

    private static UmlForkJoinOrientation Orientation(XElement n, XElement? diagram)
    {
        var id = Required(n, Xmi + "id");
        var shape = diagram?.Descendants("ownedElement").FirstOrDefault(e => (string?)e.Attribute("modelElement") == id);
        return shape is not null && Bounds(shape) is var b && b.Height > b.Width
            ? UmlForkJoinOrientation.Vertical : UmlForkJoinOrientation.Horizontal;
    }
}
