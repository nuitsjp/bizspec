using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

public sealed class BpmnInterchangeLayoutTests
{
    [Fact]
    public void ImportedElementsWithOptionalIdsRetainLaneReferencesAndNeverCollide()
    {
        var xml = XDocument.Parse("""
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:test">
              <process>
                <laneSet><lane name="lead"><flowNodeRef>assigned</flowNodeRef></lane></laneSet>
                <task id="generated_task"/>
                <task name="anonymous"/>
                <callActivity id="assigned"/>
                <association sourceRef="generated_task" targetRef="assigned"/>
              </process>
            </definitions>
            """);
        var original = new XDocument(xml);
        Assert.Empty(BpmnSchema.Validate(xml));
        var document = BpmnXml.Read(xml);
        Assert.Empty(BpmnValidator.Validate(document));
        var process = Assert.Single(document.Model.Processes);
        var call = process.Nodes.Single(n => n.Kind == BpmnKind.CallActivity);
        Assert.Equal(Assert.Single(process.Lanes).Id, call.Lane);
        Assert.Null(call.CalledElement);
        Assert.NotEqual("generated_task", process.Nodes[1].Id);
        Assert.Empty(BpmnSchema.Validate(BpmnXml.Write(document)));
        Assert.True(XNode.DeepEquals(original, xml));
        var diagram = Assert.Single(BpmnAutoLayout.CreateAll(document.Model).Diagrams);
        var svg = XElement.Parse(new BpmnRenderer(document.Model, diagram).Render());
        var box = svg.Descendants().Single(e => e.Attribute("data-bpmn-id")?.Value == "assigned");
        Assert.Single(box.Descendants(), r => r.Name.LocalName == "rect");
    }

    [Fact]
    public void LabelAbsenceAndAutoPositionedLabelsAreDifferentOnShapesAndEdges()
    {
        var xml = XDocument.Parse("""
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"
              xmlns:d="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC"
              xmlns:i="http://www.omg.org/spec/DD/20100524/DI" targetNamespace="urn:test">
              <process id="p">
                <task id="a" name="hidden task"/><task id="b" name="shown task"/>
                <sequenceFlow id="f" name="hidden route" sourceRef="a" targetRef="b"/>
                <sequenceFlow id="g" name="shown route" sourceRef="b" targetRef="a"/>
              </process>
              <d:BPMNDiagram><d:BPMNPlane bpmnElement="p">
                <d:BPMNShape bpmnElement="a"><dc:Bounds x="5" y="10" width="95" height="60"/></d:BPMNShape>
                <d:BPMNShape bpmnElement="b"><dc:Bounds x="300" y="10" width="95" height="60"/><d:BPMNLabel/></d:BPMNShape>
                <d:BPMNEdge bpmnElement="f"><i:waypoint x="100" y="30"/><i:waypoint x="300" y="30"/></d:BPMNEdge>
                <d:BPMNEdge bpmnElement="g"><i:waypoint x="300" y="50"/><i:waypoint x="100" y="50"/><d:BPMNLabel/></d:BPMNEdge>
              </d:BPMNPlane></d:BPMNDiagram>
            </definitions>
            """);
        Assert.Empty(BpmnSchema.Validate(xml));
        var output = BpmnXml.Write(BpmnXml.Read(xml));
        Assert.Empty(BpmnSchema.Validate(output));
        Assert.Equal(2, output.Descendants().Count(e => e.Name.LocalName == "BPMNLabel" && !e.HasElements));
        var doc = BpmnXml.Read(output);
        var svg = new BpmnRenderer(doc.Model, Assert.Single(doc.Diagrams)).Render();
        Assert.DoesNotContain("hidden task", svg);
        Assert.DoesNotContain("hidden route", svg);
        Assert.Contains("shown task", svg);
        Assert.Contains("shown route", svg);
    }

    [Fact]
    public void RequestAndReplyHaveDistinctPathsAndExplicitPointsWin()
    {
        var model = new BpmnModel
        {
            Id = "root",
            Collaborations =
            [
                new()
                {
                    Id = "pools", Participants = [new() { Id = "a" }, new() { Id = "b" }],
                    Flows =
                    [
                        new() { Id = "f", Name = "Request", From = "a", To = "b", Kind = BpmnFlowKind.Message },
                        new() { Id = "g", Name = "Reply", From = "b", To = "a", Kind = BpmnFlowKind.Message },
                    ],
                },
            ],
        };
        var auto = BpmnAutoLayout.Create(model, "pools");
        Assert.NotEqual(auto.Edges[0].Points[0].X, auto.Edges[1].Points[0].X);
        Assert.True(auto.Edges[0].Label!.Value.Right < auto.Edges[1].Label!.Value.X);
        var diagram = BpmnAutoLayout.Create(model, "pools", new()
        {
            Edges =
            {
                ["f"] = new()
                {
                    Points = [[60, 78], [60, 100], [160, 100], [160, 144]],
                    LabelPos = [50, 100], MessageVisibleKind = BpmnMessageVisibleKind.Initiating,
                },
                ["g"] = new() { MessageVisibleKind = BpmnMessageVisibleKind.NonInitiating },
            },
        });
        var xml = BpmnXml.Write(new(model, [diagram]));
        Assert.Empty(BpmnSchema.Validate(xml));
        var imported = BpmnXml.Read(xml);
        Assert.Empty(BpmnValidator.Validate(imported));
        var edges = Assert.Single(imported.Diagrams).Edges;
        Assert.Equal(BpmnMessageVisibleKind.Initiating, edges[0].MessageVisibleKind);
        Assert.Equal(BpmnMessageVisibleKind.NonInitiating, edges[1].MessageVisibleKind);
        Assert.Equal(50, edges[0].Label!.Value.Cx);
        Assert.Equal(new BpmnPoint(160, 100), edges[0].Points[2]);
        // Half the path is 83 units, i.e. 61 units into its second segment.
        var svg = new BpmnRenderer(imported.Model, imported.Diagrams[0]).Render();
        Assert.Contains("translate(121 100)", svg);
    }

    [Fact]
    public void AutomaticLabelsStayInThePlaneAtItsLeftAndTopEdges()
    {
        var model = new BpmnModel
        {
            Id = "root",
            Processes =
            [
                new()
                {
                    Id = "p",
                    Nodes =
                    [
                        new() { Id = "start", Kind = BpmnKind.Start, Name = "Long name here" },
                        new() { Id = "work", Kind = BpmnKind.Task },
                        new() { Id = "end", Kind = BpmnKind.End },
                    ],
                    Flows =
                    [
                        new() { Id = "go", From = "start", To = "work", Name = "Go" },
                        new() { Id = "repeat", From = "work", To = "work", Name = new string('A', 110) },
                        new() { Id = "stop", From = "work", To = "end" },
                    ],
                },
            ],
        };
        var diagram = BpmnAutoLayout.Create(model, "p", new()
        {
            Nodes = { ["start"] = new() { X = 0, Y = 0 } },
            Edges = { ["go"] = new() { Points = [[24, 2], [130, 2]] } },
        });
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [diagram])));
        Assert.Equal(0, diagram.Shapes.Single(s => s.Element == "start").Label!.Value.X);
        Assert.Equal(0, diagram.Edges.Single(e => e.Element == "go").Label!.Value.Y);
        Assert.Equal(0, diagram.Edges.Single(e => e.Element == "repeat").Label!.Value.X);
    }
}
