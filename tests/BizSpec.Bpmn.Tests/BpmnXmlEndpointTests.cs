using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnXmlTests
{
    [Fact]
    public void DataAssociationsIdentifyTheVisibleOwnerOfTheHiddenInputOrOutput()
    {
        var process = new BpmnProcess
        {
            Id = "orders",
            Nodes =
            [
                new() { Kind = BpmnKind.Start, Event = BpmnEvent.Message, Id = "received" },
                new() { Kind = BpmnKind.Task, Id = "review" },
                new() { Kind = BpmnKind.End, Event = BpmnEvent.Message, Id = "reply" },
                new() { Kind = BpmnKind.DataObject, Id = "order" }
            ],
            Flows =
            [
                new() { Id = "begin", From = "received", To = "review" },
                new() { Id = "finish", From = "review", To = "reply" },
                new() { Id = "extract", Kind = BpmnFlowKind.DataAssociation, From = "received", To = "order" },
                new() { Id = "read", Kind = BpmnFlowKind.DataAssociation, From = "order", To = "review" },
                new() { Id = "write", Kind = BpmnFlowKind.DataAssociation, From = "review", To = "order" },
                new() { Id = "respond", Kind = BpmnFlowKind.DataAssociation, From = "order", To = "reply" }
            ]
        };
        var diagram = new BpmnDiagram { Id = "view", Root = "orders" };
        diagram.Shapes.Add(new("received", new(0, 0, 40, 40)));
        diagram.Shapes.Add(new("review", new(100, 0, 100, 60)));
        diagram.Shapes.Add(new("reply", new(260, 0, 40, 40)));
        diagram.Shapes.Add(new("order", new(120, 160, 50, 60)));
        diagram.Edges.Add(new("extract", [new(20, 40), new(120, 180)]));
        diagram.Edges.Add(new("read", [new(135, 160), new(135, 60)]));
        diagram.Edges.Add(new("write", [new(155, 60), new(155, 160)]));
        diagram.Edges.Add(new("respond", [new(170, 180), new(280, 40)]));
        var model = Document(process).Model;
        model.Messages.Add(new() { Id = "review_shape" }); // Force a collision with the generated DI ID.

        var copy = RoundTrip(new(model, [diagram]), out var xml);
        Assert.Empty(BpmnValidator.Validate(copy));
        var plane = Assert.Single(xml.Descendants(Diagram + "BPMNPlane"));
        foreach (var flow in process.Flows.Where(f => f.Kind == BpmnFlowKind.DataAssociation))
        {
            var input = flow.From == "order";
            var owner = input ? flow.To : flow.From;
            var shape = Depiction(plane, owner);
            var edge = Depiction(plane, flow.Id);
            Assert.Equal(shape.Attribute("id")!.Value, (string?)edge.Attribute(input ? "targetElement" : "sourceElement"));
            Assert.Null(edge.Attribute(input ? "sourceElement" : "targetElement"));
            var imported = copy.Diagrams[0].Edges.Single(e => e.Element == flow.Id);
            Assert.Equal(owner, input ? imported.TargetElement : imported.SourceElement);
        }
        Assert.NotEqual("review_shape", (string?)Depiction(plane, "review").Attribute("id"));
        Assert.All(diagram.Edges, edge => Assert.True(edge.SourceElement is null && edge.TargetElement is null));
    }

    [Fact]
    public void CollapsedSubprocessAndForwardReferencesToEdgesUsePlaneLocalIds()
    {
        var process = new BpmnProcess
        {
            Id = "orders",
            Nodes =
            [
                new()
                {
                    Kind = BpmnKind.SubProcess, Id = "sub",
                    Body = new() { Nodes = [new() { Kind = BpmnKind.Task, Id = "inner" }] }
                },
                new() { Kind = BpmnKind.Task, Id = "outside" }
            ],
            Flows =
            [
                new() { Kind = BpmnFlowKind.Association, Id = "about", From = "inner", To = "route" },
                new() { Id = "route", From = "sub", To = "outside" }
            ]
        };
        var views = new BpmnDiagram[] { new() { Id = "a", Root = "orders" }, new() { Id = "b", Root = "orders" } };
        foreach (var view in views)
        {
            view.Shapes.Add(new("sub", new(0, 0, 100, 60)) { Expanded = false });
            view.Shapes.Add(new("outside", new(200, 0, 100, 60)));
            view.Edges.Add(new("about", [new(100, 40), new(150, 30)]) { SourceElement = "sub", TargetElement = "route" });
            view.Edges.Add(new("route", [new(100, 30), new(200, 30)]));
        }

        var copy = RoundTrip(new(Document(process).Model, views), out var xml);
        Assert.Empty(BpmnValidator.Validate(copy));
        Assert.Equal("inner", copy.Model.Processes[0].Flows.Single(f => f.Id == "about").From);
        foreach (var plane in xml.Descendants(Diagram + "BPMNPlane"))
        {
            var edge = Depiction(plane, "about");
            Assert.Equal(Depiction(plane, "sub").Attribute("id")!.Value, (string?)edge.Attribute("sourceElement"));
            Assert.Equal(Depiction(plane, "route").Attribute("id")!.Value, (string?)edge.Attribute("targetElement"));
            Assert.Null(Depiction(plane, "route").Attribute("sourceElement"));
            Assert.Null(Depiction(plane, "route").Attribute("targetElement"));
        }
        Assert.All(copy.Diagrams, view =>
        {
            Assert.Equal("sub", view.Edges[0].SourceElement);
            Assert.Equal("route", view.Edges[0].TargetElement);
        });
    }

    [Fact]
    public void QualifiedEndpointMustPointToADepictionInTheSamePlane()
    {
        var xml = XDocument.Parse($"""
            <definitions xmlns="{Model}" xmlns:draw="{Diagram}" xmlns:m="urn:orders" targetNamespace="urn:orders"
                xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI">
              <process id="orders">
                <task id="a"/><task id="b"/>
                <sequenceFlow id="route" sourceRef="a" targetRef="b"/>
              </process>
              <draw:BPMNDiagram id="first">
                <draw:BPMNPlane bpmnElement="orders">
                  <draw:BPMNEdge bpmnElement="route" targetElement="m:shown">
                    <di:waypoint x="10" y="20"/><di:waypoint x="100" y="20"/>
                  </draw:BPMNEdge>
                  <draw:BPMNShape id="shown" bpmnElement="m:b"><dc:Bounds x="100" y="0" width="90" height="60"/></draw:BPMNShape>
                </draw:BPMNPlane>
              </draw:BPMNDiagram>
              <draw:BPMNDiagram id="second">
                <draw:BPMNPlane bpmnElement="orders">
                  <draw:BPMNShape id="other" bpmnElement="b"><dc:Bounds x="200" y="0" width="90" height="60"/></draw:BPMNShape>
                </draw:BPMNPlane>
              </draw:BPMNDiagram>
            </definitions>
            """);
        Assert.Empty(BpmnSchema.Validate(xml));
        Assert.Equal("b", BpmnXml.Read(xml).Diagrams[0].Edges[0].TargetElement);
        xml.Descendants(Diagram + "BPMNEdge").Single().SetAttributeValue("targetElement", "m:other");
        var error = Assert.Throws<InvalidDataException>(() => BpmnXml.Read(xml));
        Assert.Contains("other", error.Message);
        Assert.Contains("first", error.Message);
    }

    private static XElement Depiction(XElement plane, string id) =>
        plane.Elements().Single(e => (string?)e.Attribute("bpmnElement") == id);
}
