using System.Xml.Linq;

namespace BizSpec.Bpmn;

public static partial class BpmnXml
{
    public static XDocument Write(BpmnDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var model = document.Model;
        var elements = model.Elements().ToDictionary(e => e.Id);
        var ids = new IdPool(elements.Keys.Concat(document.Diagrams.Select(d => d.Id)));
        var root = new XElement(Definitions,
            new XAttribute(XNamespace.Xmlns + "bpmn", Bpmn),
            new XAttribute(XNamespace.Xmlns + "bpmndi", BpmnDi),
            new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XAttribute(XNamespace.Xmlns + "di", Di),
            new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
            new XAttribute("id", model.Id),
            new XAttribute("targetNamespace", model.TargetNamespace));
        if (model.Name.Length > 0)
            root.SetAttributeValue("name", model.Name);
        root.SetAttributeValue(BizSpec + "documentation", model.Documentation);

        root.Add(model.Imports.Select(i => new XElement(Bpmn + "import",
            new XAttribute("namespace", i.Namespace), new XAttribute("location", i.Location), new XAttribute("importType", i.ImportType))));
        foreach (var item in model.ItemDefinitions)
        {
            var element = Element("itemDefinition", item);
            if (item.StructureNamespace is { } ns) element.SetAttributeValue(XNamespace.Xmlns + "type", ns);
            element.SetAttributeValue("structureRef", item.StructureNamespace is null ? item.StructureRef : "type:" + item.StructureRef);
            if (item.Physical) element.SetAttributeValue("itemKind", "Physical");
            if (item.IsCollection) element.SetAttributeValue("isCollection", true);
            root.Add(element);
        }
        root.Add(model.Messages.Select(e => Element("message", e)));
        root.Add(model.Signals.Select(e => Element("signal", e)));
        root.Add(model.Errors.Select(e => Element("error", e)));
        root.Add(model.Escalations.Select(e => Element("escalation", e)));
        foreach (var store in model.DataStores)
        {
            var element = Element("dataStore", store);
            element.SetAttributeValue("itemSubjectRef", store.ItemSubjectRef);
            root.Add(element);
        }
        foreach (var task in model.GlobalTasks)
        {
            var element = Element(task.Kind switch
            {
                BpmnKind.Task => "globalTask",
                BpmnKind.UserTask => "globalUserTask",
                BpmnKind.ManualTask => "globalManualTask",
                _ => throw new InvalidDataException($"Unsupported global task kind '{task.Kind}'.")
            }, task);
            element.SetAttributeValue("implementation", task.Implementation);
            root.Add(element);
        }
        foreach (var category in model.Categories)
        {
            var element = Element("category", category);
            element.Add(category.Values.Select(e => Element("categoryValue", e)));
            root.Add(element);
        }
        foreach (var process in model.Processes)
        {
            var element = Element("process", process);
            WriteProcess(element, process, ids, []);
            root.Add(element);
        }
        root.Add(model.Collaborations.Select(WriteCollaboration));
        root.Add(document.Diagrams.Select(diagram => WriteDiagram(diagram, ids, elements)));
        if (root.DescendantsAndSelf().Attributes().Any(a => a.Name.Namespace == BizSpec))
            root.SetAttributeValue(XNamespace.Xmlns + "bizspec", BizSpec);
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
    }

    private static XElement Element(string name, BpmnElement source)
    {
        var element = new XElement(Bpmn + name, new XAttribute("id", source.Id));
        if (NameAttribute(element.Name) is { } attribute && source.Name.Length > 0)
            element.SetAttributeValue(attribute, source.Name);
        if (source.Documentation is not null)
            element.Add(new XElement(Bpmn + "documentation", source.Documentation));
        return element;
    }

    private static XElement WriteCollaboration(BpmnCollaboration collaboration)
    {
        var result = Element("collaboration", collaboration);
        foreach (var participant in collaboration.Participants)
        {
            var element = Element("participant", participant);
            element.SetAttributeValue("processRef", participant.ProcessRef);
            result.Add(element);
        }
        result.Add(collaboration.Flows.Where(f => f.Kind == BpmnFlowKind.Message).Select(WriteFlow));
        result.Add(collaboration.Artifacts.Select(WriteNode));
        result.Add(collaboration.Flows.Where(f => f.Kind != BpmnFlowKind.Message).Select(WriteFlow));
        return result;
    }

    private static void WriteProcess(XElement parent, BpmnProcess process, IdPool ids, HashSet<string> parentData)
    {
        if (process.Nodes.Any(n => n.IsProcessPort))
        {
            var inputs = process.Nodes.Where(n => n.Kind == BpmnKind.DataInput).ToList();
            var outputs = process.Nodes.Where(n => n.Kind == BpmnKind.DataOutput).ToList();
            parent.Add(new XElement(Bpmn + "ioSpecification", inputs.Select(WriteNode), outputs.Select(WriteNode),
                new XElement(Bpmn + "inputSet", inputs.Select(n => new XElement(Bpmn + "dataInputRefs", n.Id))),
                new XElement(Bpmn + "outputSet", outputs.Select(n => new XElement(Bpmn + "dataOutputRefs", n.Id)))));
        }
        if (process.Lanes.Count > 0 || process.LaneSetId is not null)
        {
            var members = process.Nodes.Where(n => n.Lane is not null).ToLookup(n => n.Lane!);
            var laneSet = new XElement(Bpmn + "laneSet",
                new XAttribute("id", process.LaneSetId ?? ids.Create($"{parent.Attribute("id")!.Value}_lanes")),
                process.Lanes.Select(lane => WriteLane(lane, members, ids)));
            parent.Add(laneSet);
        }

        var sequences = process.Flows.Where(f => f.Kind == BpmnFlowKind.Sequence).ToList();
        var incoming = sequences.ToLookup(f => f.To);
        var outgoing = sequences.ToLookup(f => f.From);
        var data = new HashSet<string>(parentData);
        data.UnionWith(process.Nodes.Where(n => n.IsData).Select(n => n.Id));
        var dataFlows = DataFlowsByOwner(process, data);
        foreach (var node in process.Nodes.Where(n => !n.IsArtifact && !n.IsProcessPort))
        {
            var element = WriteNode(node);
            element.Add(incoming[node.Id].Select(f => new XElement(Bpmn + "incoming", f.Id)));
            element.Add(outgoing[node.Id].Select(f => new XElement(Bpmn + "outgoing", f.Id)));
            if (dataFlows.Contains(node.Id))
                WriteDataFlows(element, node, dataFlows[node.Id], ids);
            if (node.Event != BpmnEvent.None)
                element.Add(WriteEvent(node));
            if (node.Loop != BpmnLoop.None)
                element.Add(node.Loop switch
                {
                    BpmnLoop.Standard => new XElement(Bpmn + "standardLoopCharacteristics"),
                    BpmnLoop.Sequential or BpmnLoop.Parallel => new XElement(Bpmn + "multiInstanceLoopCharacteristics",
                        new XAttribute("isSequential", node.Loop == BpmnLoop.Sequential)),
                    _ => throw new InvalidDataException($"Unsupported loop '{node.Loop}' on '{node.Id}'.")
                });
            if (node.Body is not null)
                WriteProcess(element, node.Body, ids, data);
            parent.Add(element);
        }
        // Artifacts must follow all flow elements, including sequence flows.
        parent.Add(sequences.Select(WriteFlow));
        parent.Add(process.Nodes.Where(n => n.IsArtifact).Select(WriteNode));
        parent.Add(process.Flows.Where(f => f.Kind is not (BpmnFlowKind.Sequence or BpmnFlowKind.DataAssociation))
            .Select(WriteFlow));
    }

    private static XElement WriteLane(BpmnLane lane, ILookup<string, BpmnNode> members, IdPool ids)
    {
        var element = Element("lane", lane);
        element.Add(members[lane.Id].Select(n => new XElement(Bpmn + "flowNodeRef", n.Id)));
        if (lane.Children.Count > 0 || lane.ChildLaneSetId is not null)
        {
            element.Add(new XElement(Bpmn + "childLaneSet",
                new XAttribute("id", lane.ChildLaneSetId ?? ids.Create($"{lane.Id}_lanes")),
                lane.Children.Select(child => WriteLane(child, members, ids))));
        }
        return element;
    }

    private static XElement WriteNode(BpmnNode node)
    {
        if (!NodeNames.TryGetValue(node.Kind, out var name))
            throw new InvalidDataException($"Unsupported node kind '{node.Kind}' on '{node.Id}'.");
        var element = Element(name.LocalName, node);
        if (node.IsData)
        {
            element.SetAttributeValue("itemSubjectRef", node.ItemSubjectRef);
            if (node.IsCollection) element.SetAttributeValue("isCollection", true);
            if (node.DataState is { } state) element.Add(new XElement(Bpmn + "dataState", new XAttribute("name", state)));
        }
        if (ReferenceName(node.Kind) is { } attribute)
            element.SetAttributeValue(attribute, node.Reference);
        element.SetAttributeValue("default", node.DefaultFlow);
        element.SetAttributeValue("calledElement", node.CalledElement);
        if (node.Instantiate)
            element.SetAttributeValue("instantiate", true);
        switch (node.Kind)
        {
            case BpmnKind.Boundary:
                element.SetAttributeValue("attachedToRef", node.AttachedTo);
                element.SetAttributeValue("cancelActivity", node.CancelActivity);
                break;
            case BpmnKind.EventBased:
                element.SetAttributeValue("eventGatewayType", node.ParallelEvents ? "Parallel" : "Exclusive");
                break;
            case BpmnKind.Annotation:
                element.Add(new XElement(Bpmn + "text", node.Name));
                break;
        }
        return element;
    }

    private static XElement WriteEvent(BpmnNode node)
    {
        if (!EventNames.TryGetValue(node.Event, out var name))
            throw new InvalidDataException($"Unsupported event '{node.Event}' on '{node.Id}'.");
        var definition = new XElement(name);
        if (EventReferenceName(node.Event) is { } attribute)
            definition.SetAttributeValue(attribute, node.Reference);
        switch (node.Event)
        {
            case BpmnEvent.Timer when node.Expression is not null || node.Timer != BpmnTimer.Duration:
                definition.Add(Expression(node.Timer switch
                {
                    BpmnTimer.Duration => "timeDuration",
                    BpmnTimer.Date => "timeDate",
                    BpmnTimer.Cycle => "timeCycle",
                    _ => throw new InvalidDataException($"Unsupported timer '{node.Timer}' on '{node.Id}'.")
                }, node.Expression));
                break;
            case BpmnEvent.Conditional:
                definition.Add(Expression("condition", node.Expression));
                break;
            case BpmnEvent.Link:
                definition.SetAttributeValue("name", node.Expression
                    ?? throw new InvalidDataException($"Link event '{node.Id}' requires a name."));
                break;
        }
        return definition;
    }

    private static XElement Expression(string name, string? value) =>
        new(Bpmn + name, new XAttribute(Xsi + "type", "bpmn:tFormalExpression"), value);

    private static XElement WriteFlow(BpmnFlow flow)
    {
        var element = Element(flow.Kind switch
        {
            BpmnFlowKind.Sequence => "sequenceFlow",
            BpmnFlowKind.Message => "messageFlow",
            BpmnFlowKind.Association => "association",
            _ => throw new InvalidDataException($"Unsupported flow kind '{flow.Kind}' on '{flow.Id}'.")
        }, flow);
        element.SetAttributeValue("sourceRef", flow.From);
        element.SetAttributeValue("targetRef", flow.To);
        element.SetAttributeValue("messageRef", flow.MessageRef);
        if (flow.Condition is not null)
            element.Add(Expression("conditionExpression", flow.Condition));
        if (flow.Kind == BpmnFlowKind.Association)
            element.SetAttributeValue("associationDirection", flow.Direction.ToString());
        return element;
    }
}
