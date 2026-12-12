using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

// Small, self-contained examples of the interchange cases exercised by the OMG MIWG A and B models.
public sealed partial class BpmnXmlTests
{
    [Theory]
    [InlineData("globalTask", BpmnKind.Task)]
    [InlineData("globalUserTask", BpmnKind.UserTask)]
    [InlineData("globalManualTask", BpmnKind.ManualTask)]
    public void CallActivityUsesGlobalTaskMarkerInsteadOfSubprocessPlus(string element, BpmnKind kind)
    {
        var implementation = kind == BpmnKind.UserTask ? " implementation=\"##WebService\"" : "";
        var document = ReadWithBpmnFile($"""
            <definitions xmlns="{Model}" targetNamespace="urn:tasks">
              <{element} id="shared" name="Check"{implementation}/>
              <process id="orders">
                <callActivity id="call" name="Check order" calledElement="shared"/>
              </process>
            </definitions>
            """);
        var roundtrip = RoundTrip(BpmnAutoLayout.CreateAll(document.Model), out var xml);
        var task = Assert.Single(roundtrip.Model.GlobalTasks);
        Assert.Equal(kind, task.Kind);
        Assert.Equal("shared", task.Id);
        Assert.Equal(kind == BpmnKind.UserTask ? "##WebService" : null, task.Implementation);
        Assert.NotNull(xml.Root!.Element(Model + element));
        var svg = XDocument.Parse(new BpmnRenderer(roundtrip.Model, roundtrip.Diagrams[0]).Render());
        var call = svg.Descendants().Single(n => (string?)n.Attribute("data-bpmn-id") == "call");
        var box = Assert.Single(call.Descendants(), n => n.Name.LocalName == "rect");
        Assert.Contains("call-activity", (string?)box.Attribute("class"));
        Assert.Equal(kind != BpmnKind.Task, call.Descendants().Any(n => n.Name.LocalName == "path"));
    }

    [Fact]
    public void ConditionalAndDefaultOutputsOfATaskHaveDifferentSourceMarkers()
    {
        var document = ReadWithBpmnFile($"""
            <definitions xmlns="{Model}" targetNamespace="urn:outcomes">
              <process id="orders">
                <ioSpecification><inputSet/><outputSet/></ioSpecification>
                <task id="check" default="fallback"/><task id="manual"/><task id="auto"/>
                <sequenceFlow id="conditional" sourceRef="check" targetRef="auto">
                  <conditionExpression>valid</conditionExpression>
                </sequenceFlow>
                <sequenceFlow id="fallback" sourceRef="check" targetRef="manual"/>
              </process>
            </definitions>
            """);
        var result = RoundTrip(BpmnAutoLayout.CreateAll(document.Model), out _);
        var svg = new BpmnRenderer(result.Model, result.Diagrams[0]).Render();
        Assert.Contains("M0 0 L-7 -5 L-14 0 L-7 5 Z", svg);
        Assert.Contains("M-14 -6 L-9 6", svg);
        Assert.Equal("valid", result.Model.Processes[0].Flows[0].Condition);
        Assert.Equal("fallback", result.Model.Processes[0].Nodes[0].DefaultFlow);
    }

    [Fact]
    public void UnspecifiedConditionalExpressionStillNeedsAConditionElement()
    {
        var document = ReadWithBpmnFile($"""
            <definitions xmlns="{Model}" targetNamespace="urn:conditions">
              <process id="process">
                <startEvent id="s"><conditionalEventDefinition><condition/></conditionalEventDefinition></startEvent>
                <endEvent id="e"/><sequenceFlow id="f" sourceRef="s" targetRef="e"/>
              </process>
            </definitions>
            """);
        var result = RoundTrip(document, out var xml);
        var start = result.Model.Processes[0].Nodes[0];
        Assert.Equal("", start.Expression);
        Assert.Single(xml.Descendants(Model + "condition"));
        start.Expression = null;
        Assert.Contains(BpmnValidator.Validate(result), issue => issue.Element == "s");
    }

    [Fact]
    public void OnlyOneInternalProcessMayAppearWithoutAPoolOnTheCollaborationPlane()
    {
        var document = ReadWithBpmnFile($"""
            <definitions xmlns="{Model}" xmlns:bpmndi="{Diagram}" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" targetNamespace="urn:pools">
              <process id="local"><task id="send"/></process>
              <process id="other"><task id="another"/></process>
              <collaboration id="exchange">
                <participant id="supplier"/>
                <messageFlow id="request" sourceRef="send" targetRef="supplier"/>
              </collaboration>
              <bpmndi:BPMNDiagram id="diagram"><bpmndi:BPMNPlane bpmnElement="exchange">
                <bpmndi:BPMNShape bpmnElement="send"><dc:Bounds x="10" y="10" width="120" height="70"/></bpmndi:BPMNShape>
                <bpmndi:BPMNShape bpmnElement="supplier"><dc:Bounds x="10" y="100" width="300" height="70"/></bpmndi:BPMNShape>
              </bpmndi:BPMNPlane></bpmndi:BPMNDiagram>
            </definitions>
            """);
        var parsed = RoundTrip(document, out _);
        Assert.Empty(BpmnValidator.Validate(parsed));
        Assert.Contains(BpmnValidator.Validate(parsed.Model), issue => issue.Element == "request");
        parsed.Diagrams[0].Shapes.Add(new("another", new(160, 10, 120, 70)));
        parsed.Model.Collaborations[0].Flows.Add(new() { Id = "extra", Kind = BpmnFlowKind.Message, From = "another", To = "supplier" });
        Assert.Contains(BpmnValidator.Validate(parsed), issue => issue.Element == "extra");
    }

    [Fact]
    public void AnnotationsCanPlaceTheirTextIndependentlyOfTheBracket()
    {
        var model = Document(new()
        {
            Id = "process",
            Nodes = [new() { Id = "note", Kind = BpmnKind.Annotation, Name = "Details" }]
        }).Model;
        var view = new BpmnPositions { Nodes = { ["note"] = new() { X = 40, Y = 16, LabelPos = [200, 100] } } };
        var document = RoundTrip(BpmnAutoLayout.CreateAll(model, _ => view), out _);
        var diagram = Assert.Single(document.Diagrams);
        var shape = Assert.Single(diagram.Shapes);
        Assert.Equal(40, shape.Bounds.X);
        Assert.Equal(200, shape.Label!.Value.Cx);
        Assert.Equal(100, shape.Label.Value.Cy);
        var svg = XDocument.Parse(new BpmnRenderer(model, diagram).Render());
        var label = svg.Descendants().Single(e => e.Name.LocalName == "text");
        Assert.Equal("Details", label.Value);
        Assert.Equal("200", (string?)label.Attribute("x"));
        Assert.Equal("104", (string?)label.Attribute("y"));
    }

    [Fact]
    public void ImportedLabelsHonorExplicitBreaksNarrowLaneBoundsAndSingleLineTitles()
    {
        var source = Document(new()
        {
            Id = "p",
            Lanes = [new() { Id = "lane", Name = "Participant" }],
            Nodes =
            [
                new() { Id = "task", Kind = BpmnKind.Task, Name = "Task 1", Lane = "lane" },
                new() { Id = "data", Kind = BpmnKind.DataObject, Name = "Request\r\nDetails" }
            ]
        });
        var diagram = new BpmnDiagram { Id = "d", Root = "p" };
        diagram.Shapes.Add(new("lane", new(10, 10, 460, 180)) { Horizontal = true, Label = new(15, 55, 12, 90) });
        diagram.Shapes.Add(new("task", new(60, 40, 100, 50)) { Label = new(88, 58, 44, 14) });
        diagram.Shapes.Add(new("data", new(210, 40, 40, 48)) { Label = new(185, 90, 90, 28) });
        var svg = XDocument.Parse(new BpmnRenderer(source.Model, diagram).Render());
        var text = svg.Descendants().Where(e => e.Name.LocalName == "text").ToList();
        var lane = text.Single(t => t.Value == "Participant");
        Assert.Equal("translate(21 100) rotate(-90)", (string?)lane.Parent!.Attribute("transform"));
        Assert.Contains(text, t => t.Value == "Task 1");
        var dataLines = text.Where(t => (string?)t.Attribute("class") == "fs").ToList();
        Assert.Equal(["Request", "Details"], dataLines.Select(t => t.Value));
        Assert.All(dataLines, line => Assert.InRange((double)line.Attribute("y")!, 90d, 118d));
    }
}
