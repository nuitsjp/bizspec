using System.Xml.Linq;

namespace BizSpec.Bpmn;

public static partial class BpmnXml
{
    public static BpmnDocument Read(XDocument xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (xml.Root is not { } root || root.Name != Definitions)
            throw new InvalidDataException("Expected a BPMN 2.0 definitions document.");
        var ids = new IdPool(root.DescendantsAndSelf().Attributes("id").Select(a => a.Value));
        var model = new BpmnModel
        {
            Id = (string?)root.Attribute("id") ?? ids.Create("Definitions"),
            Name = (string?)root.Attribute("name") ?? "",
            Documentation = (string?)root.Attribute(BizSpec + "documentation"),
            TargetNamespace = Required(root, "targetNamespace")
        };
        var diagrams = new List<BpmnDiagram>();
        foreach (var element in root.Elements())
        {
            if (element.Name == BpmnDi + "BPMNDiagram")
            {
                diagrams.Add(ReadDiagram(element, ids));
                continue;
            }
            if (element.Name.Namespace != Bpmn)
                throw Unsupported(element);
            var name = SemanticName(element);
            switch (name.LocalName)
            {
                case "import":
                    model.Imports.Add(new()
                    {
                        Namespace = Required(element, "namespace"),
                        Location = Required(element, "location"),
                        ImportType = Required(element, "importType")
                    });
                    break;
                case "itemDefinition":
                    var item = ReadElement<BpmnItemDefinition>(element, ids);
                    item.IsCollection = Boolean(element, "isCollection") ?? false;
                    item.Physical = (string?)element.Attribute("itemKind") == "Physical";
                    if (element.Attribute("structureRef") is { } structure)
                    {
                        // A type can be declared in another namespace, unlike a local BPMN element reference.
                        var parts = structure.Value.Trim().Split(':', 2);
                        item.StructureRef = parts[^1];
                        if (parts.Length == 2)
                            item.StructureNamespace = element.GetNamespaceOfPrefix(parts[0])?.NamespaceName
                                ?? throw new InvalidDataException($"Unknown type namespace '{parts[0]}'.");
                    }
                    model.ItemDefinitions.Add(item);
                    break;
                case "message": model.Messages.Add(ReadElement<BpmnElement>(element, ids)); break;
                case "signal": model.Signals.Add(ReadElement<BpmnElement>(element, ids)); break;
                case "error": model.Errors.Add(ReadElement<BpmnElement>(element, ids)); break;
                case "escalation": model.Escalations.Add(ReadElement<BpmnElement>(element, ids)); break;
                case "dataStore":
                    var store = ReadElement<BpmnDataStore>(element, ids);
                    store.ItemSubjectRef = Reference(element, "itemSubjectRef");
                    model.DataStores.Add(store);
                    break;
                case "globalTask":
                case "globalUserTask":
                case "globalManualTask":
                    var global = ReadElement<BpmnGlobalTask>(element, ids);
                    global.Kind = name.LocalName switch
                    {
                        "globalUserTask" => BpmnKind.UserTask,
                        "globalManualTask" => BpmnKind.ManualTask,
                        _ => BpmnKind.Task
                    };
                    global.Implementation = (string?)element.Attribute("implementation");
                    model.GlobalTasks.Add(global);
                    break;
                case "category":
                    var category = ReadElement<BpmnCategory>(element, ids);
                    category.Values.AddRange(element.Elements(Bpmn + "categoryValue").Select(e => ReadElement<BpmnElement>(e, ids)));
                    model.Categories.Add(category);
                    break;
                case "process":
                    var process = ReadElement<BpmnProcess>(element, ids);
                    ReadProcess(element, process, ids);
                    model.Processes.Add(process);
                    break;
                case "collaboration":
                    model.Collaborations.Add(ReadCollaboration(element, ids));
                    break;
                default:
                    if (!EventKinds.ContainsKey(name))
                        throw Unsupported(element);
                    break;
            }
        }
        return new BpmnDocument(model, diagrams);
    }

    private static T ReadElement<T>(XElement element, IdPool ids) where T : BpmnElement, new()
    {
        var documentation = element.Elements(Bpmn + "documentation").Select(e => e.Value).ToList();
        return new T
        {
            Id = (string?)element.Attribute("id") ?? ids.Create("generated_" + element.Name.LocalName),
            Name = NameAttribute(SemanticName(element)) is { } name
                ? (string?)element.Attribute(name) ?? ""
                : element.Element(Bpmn + "text")?.Value ?? "",
            Documentation = documentation.Count == 0 ? null : string.Join("\n", documentation)
        };
    }

    private static BpmnCollaboration ReadCollaboration(XElement element, IdPool ids)
    {
        var collaboration = ReadElement<BpmnCollaboration>(element, ids);
        foreach (var child in Content(element))
        {
            switch (SemanticName(child).LocalName)
            {
                case "participant":
                    var participant = ReadElement<BpmnParticipant>(child, ids);
                    participant.ProcessRef = Reference(child, "processRef");
                    collaboration.Participants.Add(participant);
                    break;
                case "messageFlow":
                case "association":
                    collaboration.Flows.Add(ReadFlow(child, ids));
                    break;
                case "group":
                case "textAnnotation":
                    collaboration.Artifacts.Add(ReadNode(child, ids));
                    break;
                default: throw Unsupported(child);
            }
        }
        return collaboration;
    }

    private static void ReadProcess(XElement element, BpmnProcess process, IdPool ids)
    {
        var lanes = new Dictionary<string, (XElement Source, string Lane)>(StringComparer.Ordinal);
        var embedded = SemanticName(element) == Bpmn + "subProcess";
        foreach (var child in Content(element))
        {
            if (embedded && IsActivityChild(child))
                continue;
            switch (SemanticName(child).LocalName)
            {
                case "ioSpecification":
                    foreach (var port in Content(child).Where(e => e.Name.LocalName is "dataInput" or "dataOutput"))
                        process.Nodes.Add(ReadNode(port, ids));
                    break;
                case "laneSet":
                    if (process.LaneSetId is not null || process.Lanes.Count != 0)
                        throw new InvalidDataException($"Multiple lane sets are unsupported on '{element.Attribute("id")?.Value}'.");
                    process.LaneSetId = (string?)child.Attribute("id");
                    process.Lanes.AddRange(ReadLanes(child, lanes, ids));
                    break;
                case "sequenceFlow":
                case "association":
                    process.Flows.Add(ReadFlow(child, ids));
                    break;
                default:
                    var node = ReadNode(child, ids);
                    process.Nodes.Add(node);
                    if (node.IsActivity || node.IsEvent)
                        ReadDataFlows(child, node, process.Flows, ids);
                    break;
            }
        }
        foreach (var node in process.Nodes)
            if (lanes.Remove(node.Id, out var lane))
                node.Lane = lane.Lane;
        if (lanes.Count > 0)
            throw new InvalidDataException($"Lane references unknown flow node '{lanes.Keys.First()}'.");
    }

    private static IEnumerable<BpmnLane> ReadLanes(XElement laneSet, Dictionary<string, (XElement Source, string Lane)> lanes, IdPool ids)
    {
        foreach (var element in laneSet.Elements(Bpmn + "lane"))
        {
            var lane = ReadElement<BpmnLane>(element, ids);
            foreach (var reference in element.Elements(Bpmn + "flowNodeRef"))
            {
                var id = reference.Value.Trim();
                // Editors may list a node in both its leaf lane and the containing lanes.
                if (lanes.TryGetValue(id, out var previous) && !element.Ancestors().Contains(previous.Source))
                    throw new InvalidDataException($"Flow node '{id}' belongs to multiple lanes.");
                lanes[id] = (element, lane.Id);
            }
            if (element.Element(Bpmn + "childLaneSet") is { } children)
            {
                lane.ChildLaneSetId = (string?)children.Attribute("id");
                lane.Children.AddRange(ReadLanes(children, lanes, ids));
            }
            yield return lane;
        }
    }

    private static BpmnNode ReadNode(XElement element, IdPool ids)
    {
        if (!NodeKinds.TryGetValue(SemanticName(element), out var kind))
            throw Unsupported(element);
        var node = ReadElement<BpmnNode>(element, ids);
        node.Kind = kind;
        if (node.IsData)
        {
            node.ItemSubjectRef = Reference(element, "itemSubjectRef");
            node.IsCollection = Boolean(element, "isCollection") ?? false;
            node.DataState = (string?)element.Element(Bpmn + "dataState")?.Attribute("name");
        }
        if (ReferenceName(kind) is { } reference)
            node.Reference = Reference(element, reference);
        node.AttachedTo = Reference(element, "attachedToRef");
        node.CancelActivity = Boolean(element, "cancelActivity") ?? true;
        node.CalledElement = Reference(element, "calledElement");
        node.DefaultFlow = Reference(element, "default");
        node.Instantiate = Boolean(element, "instantiate") ?? false;
        node.ParallelEvents = (string?)element.Attribute("eventGatewayType") switch
        {
            null or "Exclusive" => false,
            "Parallel" => true,
            var value => throw new InvalidDataException($"Unsupported eventGatewayType '{value}' on '{node.Id}'.")
        };
        if (Boolean(element, "triggeredByEvent") == true || Boolean(element, "isForCompensation") == true)
            throw new InvalidDataException($"Unsupported event subprocess or compensation activity '{node.Id}'.");
        if (node.Kind == BpmnKind.SubProcess)
        {
            node.Body = new BpmnProcess();
            ReadProcess(element, node.Body, ids);
        }
        if (node.IsActivity)
        {
            foreach (var loop in element.Elements().Where(IsLoop))
            {
                if (node.Loop != BpmnLoop.None)
                    throw new InvalidDataException($"Multiple loop characteristics on '{node.Id}'.");
                node.Loop = SemanticName(loop).LocalName switch
                {
                    "standardLoopCharacteristics" => BpmnLoop.Standard,
                    "multiInstanceLoopCharacteristics" => Boolean(loop, "isSequential") == true
                        ? BpmnLoop.Sequential : BpmnLoop.Parallel,
                    _ => throw Unsupported(loop)
                };
            }
        }
        if (node.IsEvent)
            ReadEvent(element, node);
        return node;
    }

    private static bool IsLoop(XElement element) => element.Name.Namespace == Bpmn && element.Name.LocalName is
        "loopCharacteristics" or "standardLoopCharacteristics" or "multiInstanceLoopCharacteristics";

    private static bool IsActivityChild(XElement element) => IsLoop(element) || element.Name.LocalName is
        "incoming" or "outgoing" or "ioSpecification" or "property" or "dataInputAssociation" or
        "dataOutputAssociation";

    private static void ReadEvent(XElement element, BpmnNode node)
    {
        if (Boolean(element, "parallelMultiple") == true || Boolean(element, "isInterrupting") == false)
            throw new InvalidDataException($"Unsupported multiple or non-interrupting start event '{node.Id}'.");
        foreach (var child in Content(element))
        {
            if (child.Name.LocalName is "incoming" or "outgoing" or "property" or "dataInput" or "dataOutput"
                or "inputSet" or "outputSet" or "dataInputAssociation" or "dataOutputAssociation")
                continue;
            var definition = child;
            if (child.Name == Bpmn + "eventDefinitionRef")
            {
                var id = Resolve(child, child.Value);
                definition = element.Document!.Root!.Elements().FirstOrDefault(e => (string?)e.Attribute("id") == id)
                    ?? throw new InvalidDataException($"Unknown event definition '{id}' on '{node.Id}'.");
            }
            if (!EventKinds.TryGetValue(SemanticName(definition), out var kind))
                throw Unsupported(definition);
            if (node.Event != BpmnEvent.None)
                throw new InvalidDataException($"Multiple event definitions on '{node.Id}' are unsupported.");
            node.Event = kind;
            if (EventReferenceName(kind) is { } reference)
                node.Reference = Reference(definition, reference);
            switch (kind)
            {
                case BpmnEvent.Timer:
                    var timers = Content(definition).ToList();
                    if (timers.Count > 1)
                        throw new InvalidDataException($"Multiple timer expressions on '{node.Id}'.");
                    if (timers.FirstOrDefault() is { } timer)
                    {
                        node.Timer = timer.Name.LocalName switch
                        {
                            "timeDuration" => BpmnTimer.Duration,
                            "timeDate" => BpmnTimer.Date,
                            "timeCycle" => BpmnTimer.Cycle,
                            _ => throw Unsupported(timer)
                        };
                        node.Expression = timer.IsEmpty ? null : timer.Value;
                    }
                    break;
                case BpmnEvent.Conditional:
                    node.Expression = RequiredChild(definition, Bpmn + "condition").Value;
                    break;
                case BpmnEvent.Link:
                    node.Expression = Required(definition, "name");
                    break;
            }
        }
    }

    private static BpmnFlow ReadFlow(XElement element, IdPool ids)
    {
        var flow = ReadElement<BpmnFlow>(element, ids);
        flow.Kind = SemanticName(element).LocalName switch
        {
            "sequenceFlow" => BpmnFlowKind.Sequence,
            "messageFlow" => BpmnFlowKind.Message,
            "association" => BpmnFlowKind.Association,
            _ => throw Unsupported(element)
        };
        flow.From = RequiredReference(element, "sourceRef");
        flow.To = RequiredReference(element, "targetRef");
        flow.Condition = element.Element(Bpmn + "conditionExpression")?.Value;
        flow.MessageRef = Reference(element, "messageRef");
        flow.Direction = (string?)element.Attribute("associationDirection") switch
        {
            null or "None" => BpmnDirection.None,
            "One" => BpmnDirection.One,
            "Both" => BpmnDirection.Both,
            var value => throw new InvalidDataException($"Unsupported associationDirection '{value}' on '{flow.Id}'.")
        };
        return flow;
    }

    private static IEnumerable<XElement> Content(XElement element)
    {
        foreach (var child in element.Elements())
        {
            if (child.Name.Namespace != Bpmn)
                throw Unsupported(child);
            if (child.Name.LocalName is not ("documentation" or "extensionElements"))
                yield return child;
        }
    }

    // The XSD permits the same concrete type via a substitution element or xsi:type.
    // Resolve the latter before classifying a task, subprocess, loop or event.
    private static XName SemanticName(XElement element)
    {
        if (element.Attribute(Xsi + "type") is not { } attribute)
            return element.Name;
        var type = attribute.Value.Trim();
        var separator = type.IndexOf(':');
        var ns = separator > 0 ? element.GetNamespaceOfPrefix(type[..separator]) : element.GetDefaultNamespace();
        var local = type[(separator + 1)..];
        if (ns != Bpmn || local.Length < 2 || local[0] != 't' || !char.IsUpper(local[1]))
            throw Unsupported(element);
        return Bpmn + (char.ToLowerInvariant(local[1]) + local[2..]);
    }

    private static string? Reference(XElement element, string name) =>
        element.Attribute(name) is { } attr ? Resolve(element, attr.Value) : null;

    private static string RequiredReference(XElement element, string name) =>
        Resolve(element, Required(element, name));

    private static string Resolve(XElement element, string value)
    {
        var text = value.Trim();
        var separator = text.IndexOf(':');
        if (separator < 0 && text.Length > 0)
            return text;
        if (separator > 0 && separator < text.Length - 1 && text.LastIndexOf(':') == separator &&
            element.GetNamespaceOfPrefix(text[..separator]) is { } ns &&
            ns.NamespaceName == (string?)element.Document!.Root!.Attribute("targetNamespace"))
            return text[(separator + 1)..];
        throw new InvalidDataException($"Cannot resolve '{value}' in the target namespace of this BPMN document.");
    }

    private static string Required(XElement element, string attribute) =>
        (string?)element.Attribute(attribute)
        ?? throw new InvalidDataException($"Missing {attribute} on {element.Name.LocalName}.");

    private static XElement RequiredChild(XElement element, XName child) =>
        element.Element(child) ?? throw new InvalidDataException($"Missing {child.LocalName} in {element.Name.LocalName}.");

    private static bool? Boolean(XElement element, string attribute) => ((string?)element.Attribute(attribute))?.Trim() switch
    {
        null => null,
        "true" or "1" => true,
        "false" or "0" => false,
        var text => throw new InvalidDataException($"Invalid {attribute}='{text}' on {element.Name.LocalName}.")
    };

    private static InvalidDataException Unsupported(XElement element)
    {
        var type = element.Attribute(Xsi + "type") is { } attr ? $" with xsi:type '{attr.Value}'" : "";
        return new InvalidDataException($"Unsupported BPMN element '{element.Name}'{type} in '{element.Parent?.Name.LocalName}'.");
    }
}
