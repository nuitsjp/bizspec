using System.Text;
using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnXmlTests
{
    [Fact]
    public void ImportsBpmnIoModelerNamespacesAndDecimalDiagramCoordinates()
    {
        // bpmn-js-examples/modeler/resources/newDiagram.bpmn, with a local ID and name.
        var xml = XDocument.Parse("""
            <bpmn2:definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                xmlns:bpmn2="http://www.omg.org/spec/BPMN/20100524/MODEL"
                xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI"
                xmlns:dc="http://www.omg.org/spec/DD/20100524/DC"
                xsi:schemaLocation="http://www.omg.org/spec/BPMN/20100524/MODEL BPMN20.xsd"
                id="sample-diagram" targetNamespace="http://bpmn.io/schema/bpmn">
              <bpmn2:process id="Process_1" isExecutable="false">
                <bpmn2:startEvent id="StartEvent_1" name="Receive order"/>
              </bpmn2:process>
              <bpmndi:BPMNDiagram id="BPMNDiagram_1">
                <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNShape id="_BPMNShape_StartEvent_2" bpmnElement="StartEvent_1">
                    <dc:Bounds height="36.0" width="36.0" x="412.0" y="240.0"/>
                  </bpmndi:BPMNShape>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn2:definitions>
            """);
        Assert.Empty(BpmnSchema.Validate(xml));
        var document = BpmnXml.Read(xml);
        Assert.Equal("Receive order", Assert.Single(Assert.Single(document.Model.Processes).Nodes).Name);
        Assert.Equal(new BpmnShape("StartEvent_1", new(412, 240, 36, 36)) { LabelVisible = false },
            Assert.Single(Assert.Single(document.Diagrams).Shapes));
        RoundTrip(document, out _);
    }

    [Fact]
    public void ResolvesTargetNamespaceQNamesAndOnlyAssignsTheLeafLane()
    {
        var xml = XDocument.Parse("""
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"
                xmlns:local="urn:example" targetNamespace="urn:example"
                xmlns:draw="http://www.omg.org/spec/BPMN/20100524/DI"
                xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI">
              <message id="Definitions" name="Request"/>
              <messageEventDefinition id="trigger" messageRef="local:Definitions"/>
              <process id="orders">
                <laneSet>
                  <lane id="operations">
                    <flowNodeRef>start</flowNodeRef>
                    <childLaneSet><lane id="sales"><flowNodeRef>start</flowNodeRef></lane></childLaneSet>
                  </lane>
                </laneSet>
                <startEvent id="start">
                  <outgoing>local:flow</outgoing>
                  <eventDefinitionRef>local:trigger</eventDefinitionRef>
                </startEvent>
                <callActivity id="call" calledElement="local:other"><incoming>local:flow</incoming></callActivity>
                <boundaryEvent id="alert" xmlns:ref="urn:example" attachedToRef="ref:call" cancelActivity="0">
                  <timerEventDefinition><timeDuration>PT2H</timeDuration></timerEventDefinition>
                </boundaryEvent>
                <sequenceFlow id="flow" sourceRef="start" targetRef="call"/>
              </process>
              <process id="other"/>
              <collaboration id="business">
                <participant id="customer"/>
                <participant id="company" processRef="local:orders"/>
                <messageFlow id="notice" sourceRef="local:customer" targetRef="local:start" messageRef="local:Definitions"/>
              </collaboration>
              <draw:BPMNDiagram>
                <draw:BPMNPlane bpmnElement="local:business">
                  <draw:BPMNShape bpmnElement="local:company" isHorizontal="1">
                    <dc:Bounds x="0" y="0" width="600" height="300"/>
                    <draw:BPMNLabel/>
                  </draw:BPMNShape>
                  <draw:BPMNEdge bpmnElement="local:notice">
                    <di:waypoint x="50" y="20"/><di:waypoint x="50" y="100"/>
                  </draw:BPMNEdge>
                </draw:BPMNPlane>
              </draw:BPMNDiagram>
            </definitions>
            """);
        Assert.Empty(BpmnSchema.Validate(xml));
        var document = BpmnXml.Read(xml);
        Assert.NotEqual("Definitions", document.Model.Id);
        var nodes = document.Model.Processes[0].Nodes;
        Assert.Equal("sales", nodes[0].Lane);
        Assert.Equal("Definitions", nodes[0].Reference);
        Assert.Equal(BpmnEvent.Message, nodes[0].Event);
        Assert.Equal("other", nodes[1].CalledElement);
        Assert.Equal("call", nodes[2].AttachedTo);
        Assert.False(nodes[2].CancelActivity);
        var collaboration = Assert.Single(document.Model.Collaborations);
        Assert.Equal("orders", collaboration.Participants[1].ProcessRef);
        var message = Assert.Single(collaboration.Flows);
        Assert.Equal(("customer", "start", "Definitions"), (message.From, message.To, message.MessageRef));
        var diagram = Assert.Single(document.Diagrams);
        Assert.Equal("business", diagram.Root);
        Assert.True(Assert.Single(diagram.Shapes).Horizontal);
        Assert.Equal("company", diagram.Shapes[0].Element);
        Assert.Equal("notice", Assert.Single(diagram.Edges).Element);
        RoundTrip(document, out _);
    }

    [Fact]
    public void EditorsCanUseAnOwnerPropertyAndAnImplicitDataOutput()
    {
        var input = ProcessXml("""
            <task id="approve">
              <property id="slot" name="__targetRef_placeholder"/>
              <dataInputAssociation id="read"><sourceRef>data</sourceRef><targetRef>slot</targetRef></dataInputAssociation>
              <dataOutputAssociation id="save"><targetRef>data</targetRef></dataOutputAssociation>
            </task>
            <dataObjectReference id="data" dataObjectRef="value"/>
            <dataObject id="value"/>
            """);
        Assert.Empty(BpmnSchema.Validate(input));
        var document = BpmnXml.Read(input);
        var flows = Assert.Single(document.Model.Processes).Flows;
        Assert.Equal(("data", "approve"), (flows[0].From, flows[0].To));
        Assert.Equal(("approve", "data"), (flows[1].From, flows[1].To));
        RoundTrip(document, out _);
    }

    [Fact]
    public void ExplicitSchemaTypesAreEquivalentToConcreteElements()
    {
        var xml = ProcessXml("""
            <event id="a" xsi:type="tStartEvent">
              <eventDefinition xsi:type="b:tMessageEventDefinition"/>
            </event>
            <task id="b" xsi:type="b:tUserTask">
              <loopCharacteristics xsi:type="b:tStandardLoopCharacteristics"/>
            </task>
            <flowElement id="c" xsi:type="b:tServiceTask"/>
            <flowElement id="ab" xsi:type="b:tSequenceFlow" sourceRef="a" targetRef="b"/>
            <artifact id="note" xsi:type="b:tTextAnnotation"><text>Review</text></artifact>
            """);
        Assert.Empty(BpmnSchema.Validate(xml));
        var document = BpmnXml.Read(xml);
        var process = Assert.Single(document.Model.Processes);
        Assert.Equal([BpmnKind.Start, BpmnKind.UserTask, BpmnKind.ServiceTask, BpmnKind.Annotation],
            process.Nodes.Select(n => n.Kind));
        Assert.Equal(BpmnEvent.Message, process.Nodes[0].Event);
        Assert.Equal(BpmnLoop.Standard, process.Nodes[1].Loop);
        Assert.Equal("Review", process.Nodes[3].Name);
        Assert.Equal(BpmnFlowKind.Sequence, Assert.Single(process.Flows).Kind);
        RoundTrip(document, out _);
    }

    [Theory]
    [InlineData("""<task xsi:type="b:tScriptTask" id="task"/>""", "tScriptTask")]
    [InlineData("""<subProcess xsi:type="b:tTransaction" id="sub"/>""", "tTransaction")]
    public void SchemaValidUnsupportedSpecializationsDoNotBecomePlainTasks(string fragment, string type)
    {
        var xml = ProcessXml(fragment);
        Assert.Empty(BpmnSchema.Validate(xml));
        var error = Assert.Throws<InvalidDataException>(() => BpmnXml.Read(xml));
        Assert.Contains(type, error.Message);
    }

    [Theory]
    [InlineData("""<scriptTask id="task"/>""", "scriptTask")]
    [InlineData("""<complexGateway id="decision"/>""", "complexGateway")]
    [InlineData("""<subProcess id="sub" triggeredByEvent="true"/>""", "sub")]
    [InlineData("""<subProcess id="sub"><transaction id="inner"/></subProcess>""", "transaction")]
    [InlineData("""<startEvent id="start"><compensateEventDefinition/></startEvent>""", "compensateEventDefinition")]
    [InlineData("""<endEvent id="end"><cancelEventDefinition/></endEvent>""", "cancelEventDefinition")]
    [InlineData("""<startEvent id="start"><messageEventDefinition/><signalEventDefinition/></startEvent>""", "start")]
    [InlineData("""<endEvent id="end"><eventDefinitionRef>unknown</eventDefinitionRef></endEvent>""", "unknown")]
    [InlineData("""<callActivity id="task" xmlns:other="urn:other" calledElement="other:process"/>""", "other:process")]
    [InlineData("""<callActivity id="task" calledElement="unbound:process"/>""", "unbound:process")]
    [InlineData("""<boundaryEvent id="alert" attachedToRef="x" cancelActivity="bad"/>""", "cancelActivity")]
    [InlineData("""<laneSet><lane id="a"><flowNodeRef>missing</flowNodeRef></lane></laneSet>""", "missing")]
    [InlineData("""<task id="work"><dataInputAssociation id="load"><sourceRef>obj</sourceRef><targetRef>missing</targetRef></dataInputAssociation></task>""", "missing")]
    [InlineData("""<task id="work"><dataInputAssociation id="load"><sourceRef>a</sourceRef><sourceRef>b</sourceRef><targetRef>slot</targetRef></dataInputAssociation></task>""", "load")]
    public void UnsupportedAndMalformedInputIsNotCoercedToAValidNode(string fragment, string expected)
    {
        var error = Assert.Throws<InvalidDataException>(() => BpmnXml.Read(ProcessXml(fragment)));
        Assert.Contains(expected, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static XDocument ProcessXml(string fragment) => XDocument.Parse($"""
        <definitions xmlns="{Model}" xmlns:b="{Model}" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                     id="doc" targetNamespace="urn:example">
          <process id="process">{fragment}</process>
        </definitions>
        """);

    [Fact]
    public void BpmnFileReadImportsThirdPartyDiagramExtensionAndMetadata()
    {
        var xml = """
            <bpmn2:definitions xmlns:bpmn2="http://www.omg.org/spec/BPMN/20100524/MODEL"
                xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI"
                xmlns:dc="http://www.omg.org/spec/DD/20100524/DC"
                xmlns:di="http://www.omg.org/spec/DD/20100524/DI"
                xmlns:vendor="urn:vendor:bpmn" targetNamespace="urn:vendor:process">
              <bpmn2:collaboration id="Exchange">
                <bpmn2:extensionElements><vendor:planeInfo source="third-party"/></bpmn2:extensionElements>
                <bpmn2:participant id="Sender"/>
                <bpmn2:participant id="Receiver"/>
                <bpmn2:messageFlow id="Flow_1" sourceRef="Sender" targetRef="Receiver"/>
              </bpmn2:collaboration>
              <bpmndi:BPMNDiagram id="Diagram_1" name="Vendor view">
                <bpmndi:BPMNPlane bpmnElement="Exchange" vendor:style="compact">
                  <di:extension/>
                  <bpmndi:BPMNShape id="Shape_Start" bpmnElement="Sender" isHorizontal="true">
                    <dc:Bounds x="10" y="20" width="36" height="36"/>
                    <bpmndi:BPMNLabel><dc:Bounds x="10" y="60" width="36" height="12"/></bpmndi:BPMNLabel>
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNShape id="Shape_End" bpmnElement="Receiver">
                    <dc:Bounds x="110" y="20" width="36" height="36"/>
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNEdge id="Edge_Flow" bpmnElement="Flow_1"
                      sourceElement="Shape_Start" targetElement="Shape_End" messageVisibleKind="initiating">
                    <di:waypoint x="46" y="38"/><di:waypoint x="110" y="38"/>
                    <bpmndi:BPMNLabel><dc:Bounds x="68" y="40" width="24" height="12"/></bpmndi:BPMNLabel>
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn2:definitions>
            """;

        var document = ReadWithBpmnFile(xml);
        var diagram = Assert.Single(document.Diagrams);
        var start = Assert.Single(diagram.Shapes, shape => shape.Element == "Sender");
        var edge = Assert.Single(diagram.Edges);

        Assert.Equal("Vendor view", diagram.Name);
        Assert.True(start.Horizontal);
        Assert.Null(start.Expanded);
        Assert.Null(start.MarkerVisible);
        Assert.True(start.LabelVisible);
        Assert.Equal(new BpmnBounds(10, 60, 36, 12), start.Label!.Value);
        Assert.Equal(BpmnMessageVisibleKind.Initiating, edge.MessageVisibleKind);
        Assert.True(edge.LabelVisible);
        Assert.Equal(new BpmnBounds(68, 40, 24, 12), edge.Label!.Value);
        Assert.Equal(("Sender", "Receiver"), (edge.SourceElement, edge.TargetElement));
    }

    [Fact]
    public void BpmnFileReadReportsAnUnknownEventDefinitionClearly()
    {
        var xml = $"""
            <definitions xmlns="{Model}" id="definitions" targetNamespace="urn:example">
              <process id="process">
                <startEvent id="start"><eventDefinitionRef>missing_event</eventDefinitionRef></startEvent>
                <endEvent id="end"/>
                <sequenceFlow id="flow" sourceRef="start" targetRef="end"/>
              </process>
            </definitions>
            """;

        var error = Assert.Throws<InvalidDataException>(() => ReadWithBpmnFile(xml));

        Assert.Equal("Unknown event definition 'missing_event' on 'start'.", error.Message);
    }

    [Fact]
    public void BpmnFileReadReportsAnUnknownDiagramEndpointClearly()
    {
        var xml = $"""
            <definitions xmlns="{Model}"
                         xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI"
                         xmlns:di="http://www.omg.org/spec/DD/20100524/DI"
                         id="definitions" targetNamespace="urn:example">
              <process id="process">
                <startEvent id="start"/>
                <endEvent id="end"/>
                <sequenceFlow id="flow" sourceRef="start" targetRef="end"/>
              </process>
              <bpmndi:BPMNDiagram id="diagram">
                <bpmndi:BPMNPlane bpmnElement="process">
                  <bpmndi:BPMNEdge bpmnElement="flow" sourceElement="missing_shape">
                    <di:waypoint x="0" y="0"/><di:waypoint x="20" y="0"/>
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </definitions>
            """;

        var error = Assert.Throws<InvalidDataException>(() => ReadWithBpmnFile(xml));

        Assert.Equal("Unknown endpoint 'missing_shape' in BPMN diagram 'diagram'.", error.Message);
    }

    private static BpmnDocument ReadWithBpmnFile(string xml)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return BpmnFile.Read(input);
    }
}
