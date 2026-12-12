using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnXmlTests
{
    private static readonly XNamespace Model = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace Diagram = "http://www.omg.org/spec/BPMN/20100524/DI";

    private static BpmnDocument RoundTrip(BpmnDocument source, out XDocument xml)
    {
        xml = BpmnXml.Write(source);
        Assert.Empty(BpmnSchema.Validate(xml));
        var parsed = BpmnXml.Read(XDocument.Parse(xml.ToString()));
        Assert.True(XNode.DeepEquals(xml, BpmnXml.Write(parsed)), "Re-export changed the BPMN document.");
        return parsed;
    }

    private static BpmnDocument Document(BpmnProcess process) =>
        new(new BpmnModel { Id = "Definitions", Processes = [process] }, []);

    [Fact]
    public void ActivitiesGatewaysAndFlowsPreserveNamesReferencesLoopsAndNestedLanes()
    {
        var body = new BpmnProcess
        {
            Lanes = [new() { Id = "scanLane", Name = "Scanning" }],
            Nodes = [new() { Id = "scan", Kind = BpmnKind.ManualTask, Lane = "scanLane" }]
        };
        var process = new BpmnProcess
        {
            Id = "orders",
            Name = "Review & approval",
            Documentation = "First line\nSecond <line>",
            LaneSetId = "actors",
            Lanes =
            [
                new()
                {
                    Id = "employee", Name = "Employee", ChildLaneSetId = "teams",
                    Children = [new() { Id = "sales", Name = "Sales" }]
                }
            ],
            Nodes =
            [
                new() { Kind = BpmnKind.Task, Id = "check", Lane = "sales", Loop = BpmnLoop.Standard },
                new() { Kind = BpmnKind.UserTask, Id = "review", Name = "Review", Loop = BpmnLoop.Sequential },
                new() { Kind = BpmnKind.ServiceTask, Id = "notify", Loop = BpmnLoop.Parallel },
                new() { Kind = BpmnKind.SendTask, Id = "send", Reference = "request" },
                new() { Kind = BpmnKind.ReceiveTask, Id = "read", Reference = "request", Instantiate = true },
                new() { Kind = BpmnKind.SubProcess, Id = "upload", Body = body, Loop = BpmnLoop.Standard },
                new() { Kind = BpmnKind.CallActivity, Id = "archive", CalledElement = "storage" },
                new() { Kind = BpmnKind.Exclusive, Id = "valid", DefaultFlow = "reject" },
                new() { Kind = BpmnKind.Inclusive, Id = "recipients", DefaultFlow = "skip" },
                new() { Kind = BpmnKind.Parallel, Id = "join" },
                new() { Kind = BpmnKind.EventBased, Id = "parallelEvents", Instantiate = true, ParallelEvents = true },
                new() { Kind = BpmnKind.EventBased, Id = "exclusiveEvents" }
            ],
            Flows =
            [
                new() { Id = "afterCheck", From = "check", To = "valid" },
                new() { Id = "approve", From = "valid", To = "notify", Condition = "count < 2 && accepted", Name = "Yes" },
                new() { Id = "reject", From = "valid", To = "review", Name = "No" },
                new() { Id = "sendCopy", From = "recipients", To = "send", Condition = "" },
                new() { Id = "skip", From = "recipients", To = "archive" }
            ]
        };
        var source = Document(process);
        source.Model.Processes.Add(new() { Id = "storage" });
        source.Model.Messages.Add(new() { Id = "request", Name = "Request" });

        var copy = RoundTrip(source, out var xml).Model.Processes[0];
        Assert.Equal("upload_lanes", copy.Nodes.Single(n => n.Id == "upload").Body!.LaneSetId);
        Assert.Equal("actors", copy.LaneSetId);
        Assert.Equal("teams", Assert.Single(copy.Lanes).ChildLaneSetId);
        Assert.Equal("sales", Assert.Single(copy.Lanes[0].Children).Id);
        Assert.Equal("sales", copy.Nodes[0].Lane);
        Assert.Equal("scanLane", Assert.Single(copy.Nodes.Single(n => n.Id == "upload").Body!.Nodes).Lane);
        Assert.Equal(process.Name, copy.Name);
        Assert.Equal(process.Documentation, copy.Documentation);
        Assert.Equivalent(process.Flows, copy.Flows, strict: true);
        Assert.Equivalent(process.Nodes.Where(n => n.Body is null), copy.Nodes.Where(n => n.Body is null), strict: true);
        Assert.Equal("reject", (string?)xml.Descendants(Model + "exclusiveGateway").Single().Attribute("default"));
        Assert.Equal("skip", (string?)xml.Descendants(Model + "inclusiveGateway").Single().Attribute("default"));
        Assert.Equal(["Parallel", "Exclusive"], xml.Descendants(Model + "eventBasedGateway")
            .Select(e => e.Attribute("eventGatewayType")!.Value));
        Assert.Equal(2, xml.Descendants(Model + "standardLoopCharacteristics").Count());
        Assert.Equal(["true", "false"], xml.Descendants(Model + "multiInstanceLoopCharacteristics")
            .Select(e => e.Attribute("isSequential")!.Value));
    }

    [Fact]
    public void CollaborationsIncludeBlackBoxPoolsMessagesGroupsAnnotationsAndAssociations()
    {
        var source = new BpmnModel
        {
            Id = "orders", Name = "Orders", Documentation = "Orders\n& payments", TargetNamespace = "urn:test:order",
            Processes = [new() { Id = "sell" }],
            Messages = [new() { Id = "request", Name = "Request", Documentation = "Order request" }],
            Categories = [new() { Id = "areas", Name = "Areas", Values = [new() { Id = "pending", Name = "Pending" }] }],
            Collaborations =
            [
                new()
                {
                    Id = "purchase", Name = "Purchase",
                    Participants = [new() { Id = "buyer", Name = "Buyer" }, new() { Id = "seller", ProcessRef = "sell" }],
                    Artifacts =
                    [
                        new() { Kind = BpmnKind.Group, Id = "group", Name = "Pending order", Reference = "pending" },
                        new() { Kind = BpmnKind.Annotation, Id = "note", Name = "Quote & <price>\nOne per customer" }
                    ],
                    Flows =
                    [
                        new() { Kind = BpmnFlowKind.Message, Id = "order", Name = "Order", From = "buyer", To = "seller", MessageRef = "request" },
                        new() { Kind = BpmnFlowKind.Association, Id = "a", Name = "About", From = "note", To = "order" },
                        new() { Kind = BpmnFlowKind.Association, Id = "b", From = "note", To = "buyer", Direction = BpmnDirection.One },
                        new() { Kind = BpmnFlowKind.Association, Id = "c", From = "group", To = "seller", Direction = BpmnDirection.Both }
                    ]
                }
            ]
        };
        var copy = RoundTrip(new(source, []), out var xml).Model;
        Assert.Equivalent(source, copy, strict: true);
        Assert.Equal("Pending", (string?)xml.Descendants(Model + "categoryValue").Single().Attribute("value"));
        Assert.Equal("pending", (string?)xml.Descendants(Model + "group").Single().Attribute("categoryValueRef"));
        Assert.Equal("Quote & <price>\nOne per customer", xml.Descendants(Model + "text").Single().Value);
        Assert.Equal(["None", "One", "Both"], xml.Descendants(Model + "association")
            .Select(e => e.Attribute("associationDirection")!.Value));
    }

    [Fact]
    public void DataAssociationsUseItemAwarePortsForActivitiesThrowAndCatchEvents()
    {
        var body = new BpmnProcess
        {
            Nodes = [new() { Kind = BpmnKind.Task, Id = "post" }],
            Flows = [new() { Kind = BpmnFlowKind.DataAssociation, Id = "inner", From = "order", To = "post" }]
        };
        var process = new BpmnProcess
        {
            Id = "orders",
            Nodes =
            [
                new() { Kind = BpmnKind.DataObject, Id = "order", Name = "Order" },
                new() { Kind = BpmnKind.DataObjectReference, Id = "copy", Reference = "order" },
                new() { Kind = BpmnKind.DataStore, Id = "db", Reference = "store" },
                new() { Kind = BpmnKind.Task, Id = "write", Loop = BpmnLoop.Sequential },
                new() { Kind = BpmnKind.SubProcess, Id = "sub", Body = body },
                new() { Kind = BpmnKind.Start, Event = BpmnEvent.Message, Id = "arrival" },
                new() { Kind = BpmnKind.End, Event = BpmnEvent.Message, Id = "confirmation" }
            ],
            Flows =
            [
                new() { Kind = BpmnFlowKind.DataAssociation, Id = "load", From = "copy", To = "write", Name = "Read", Documentation = "Read order" },
                new() { Kind = BpmnFlowKind.DataAssociation, Id = "read", From = "db", To = "write" },
                new() { Kind = BpmnFlowKind.DataAssociation, Id = "save", From = "write", To = "db", Name = "Save" },
                new() { Kind = BpmnFlowKind.DataAssociation, Id = "received", From = "arrival", To = "order" },
                new() { Kind = BpmnFlowKind.DataAssociation, Id = "sent", From = "order", To = "confirmation" },
                new() { Id = "begin", From = "arrival", To = "write" },
                new() { Id = "finish", From = "write", To = "confirmation" }
            ]
        };
        var source = Document(process);
        source.Model.DataStores.Add(new() { Id = "store", Name = "Orders" });
        source.Model.Messages.Add(new() { Id = "load_input" });
        var copy = RoundTrip(source, out var xml);
        Assert.Empty(BpmnValidator.Validate(copy));
        Assert.Equivalent(source.Model, copy.Model, strict: true);
        var task = xml.Descendants(Model + "task").Single(t => (string?)t.Attribute("id") == "write");
        var io = task.Element(Model + "ioSpecification")!;
        var inputIds = io.Elements(Model + "dataInput").Select(e => e.Attribute("id")!.Value).ToList();
        Assert.Equal(2, inputIds.Count);
        Assert.DoesNotContain("load_input", inputIds);
        Assert.Equal(inputIds, io.Descendants(Model + "dataInputRefs").Select(e => e.Value));
        Assert.Equal(inputIds, task.Elements(Model + "dataInputAssociation").Select(e => e.Element(Model + "targetRef")!.Value));
        Assert.Equal(io.Descendants(Model + "dataOutputRefs").Single().Value,
            task.Element(Model + "dataOutputAssociation")!.Element(Model + "sourceRef")!.Value);
        Assert.NotNull(xml.Descendants(Model + "startEvent").Single().Element(Model + "outputSet"));
        Assert.NotNull(xml.Descendants(Model + "endEvent").Single().Element(Model + "inputSet"));
        Assert.Equal(2, xml.Descendants(Model + "ioSpecification").Count());
    }
}
