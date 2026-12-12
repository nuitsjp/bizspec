using System.Xml.Linq;

namespace BizSpec.Bpmn;

/// <summary>Maps the supported BPMN model and diagrams to and from BPMN 2.0 XML.</summary>
public static partial class BpmnXml
{
    private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    internal static readonly XName Definitions = Bpmn + "definitions";
    private static readonly XNamespace BpmnDi = "http://www.omg.org/spec/BPMN/20100524/DI";
    private static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20100524/DC";
    private static readonly XNamespace Di = "http://www.omg.org/spec/DD/20100524/DI";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace BizSpec = "urn:bizspec:bpmn:extensions";

    private static readonly Dictionary<BpmnKind, XName> NodeNames = new()
    {
        [BpmnKind.Start] = Bpmn + "startEvent",
        [BpmnKind.End] = Bpmn + "endEvent",
        [BpmnKind.Catch] = Bpmn + "intermediateCatchEvent",
        [BpmnKind.Throw] = Bpmn + "intermediateThrowEvent",
        [BpmnKind.Boundary] = Bpmn + "boundaryEvent",
        [BpmnKind.Task] = Bpmn + "task",
        [BpmnKind.UserTask] = Bpmn + "userTask",
        [BpmnKind.ServiceTask] = Bpmn + "serviceTask",
        [BpmnKind.BusinessRuleTask] = Bpmn + "businessRuleTask",
        [BpmnKind.ManualTask] = Bpmn + "manualTask",
        [BpmnKind.SendTask] = Bpmn + "sendTask",
        [BpmnKind.ReceiveTask] = Bpmn + "receiveTask",
        [BpmnKind.CallActivity] = Bpmn + "callActivity",
        [BpmnKind.SubProcess] = Bpmn + "subProcess",
        [BpmnKind.Exclusive] = Bpmn + "exclusiveGateway",
        [BpmnKind.Parallel] = Bpmn + "parallelGateway",
        [BpmnKind.Inclusive] = Bpmn + "inclusiveGateway",
        [BpmnKind.EventBased] = Bpmn + "eventBasedGateway",
        [BpmnKind.DataObject] = Bpmn + "dataObject",
        [BpmnKind.DataInput] = Bpmn + "dataInput",
        [BpmnKind.DataOutput] = Bpmn + "dataOutput",
        [BpmnKind.DataObjectReference] = Bpmn + "dataObjectReference",
        [BpmnKind.DataStore] = Bpmn + "dataStoreReference",
        [BpmnKind.Annotation] = Bpmn + "textAnnotation",
        [BpmnKind.Group] = Bpmn + "group"
    };

    private static readonly Dictionary<BpmnEvent, XName> EventNames = new()
    {
        [BpmnEvent.Message] = Bpmn + "messageEventDefinition",
        [BpmnEvent.Signal] = Bpmn + "signalEventDefinition",
        [BpmnEvent.Error] = Bpmn + "errorEventDefinition",
        [BpmnEvent.Escalation] = Bpmn + "escalationEventDefinition",
        [BpmnEvent.Timer] = Bpmn + "timerEventDefinition",
        [BpmnEvent.Conditional] = Bpmn + "conditionalEventDefinition",
        [BpmnEvent.Terminate] = Bpmn + "terminateEventDefinition",
        [BpmnEvent.Link] = Bpmn + "linkEventDefinition"
    };

    private static readonly Dictionary<XName, BpmnKind> NodeKinds = NodeNames.ToDictionary(x => x.Value, x => x.Key);
    private static readonly Dictionary<XName, BpmnEvent> EventKinds = EventNames.ToDictionary(x => x.Value, x => x.Key);

    private static string? ReferenceName(BpmnKind kind) => kind switch
    {
        BpmnKind.DataObjectReference => "dataObjectRef",
        BpmnKind.DataStore => "dataStoreRef",
        BpmnKind.Group => "categoryValueRef",
        BpmnKind.SendTask or BpmnKind.ReceiveTask => "messageRef",
        _ => null
    };

    private static string? EventReferenceName(BpmnEvent kind) => kind switch
    {
        BpmnEvent.Message => "messageRef",
        BpmnEvent.Signal => "signalRef",
        BpmnEvent.Error => "errorRef",
        BpmnEvent.Escalation => "escalationRef",
        _ => null
    };

    // tAssociation and tDataAssociation lack the name attribute listed in Table 2.1.
    private static XName? NameAttribute(XName element) => element.LocalName switch
    {
        "textAnnotation" => null,
        "categoryValue" => "value",
        "group" or "association" or "dataInputAssociation" or "dataOutputAssociation" => BizSpec + "name",
        _ => "name"
    };

    private sealed class IdPool(IEnumerable<string> ids)
    {
        private readonly HashSet<string> used = new(ids, StringComparer.Ordinal);

        public string Create(string stem)
        {
            var id = stem;
            for (var number = 2; !used.Add(id); number++)
                id = $"{stem}_{number}";
            return id;
        }
    }
}
