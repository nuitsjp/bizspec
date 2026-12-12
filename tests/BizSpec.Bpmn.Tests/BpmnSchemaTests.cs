using System.Xml.Linq;
using BizSpec.Bpmn;

namespace BizSpec.Bpmn.Tests;

public sealed class BpmnSchemaTests
{
    private const string ModelNamespace = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private const string DiagramNamespace = "http://www.omg.org/spec/BPMN/20100524/DI";
    private const string DcNamespace = "http://www.omg.org/spec/DD/20100524/DC";
    private const string DiNamespace = "http://www.omg.org/spec/DD/20100524/DI";

    [Theory]
    [InlineData("<definitions targetNamespace='urn:example'/>")]
    [InlineData("<definitions xmlns='urn:example' targetNamespace='urn:example'/>")]
    [InlineData("<process xmlns='" + ModelNamespace + "'/>")]
    public void ADocumentMustHaveTheBpmnDefinitionsRoot(string xml)
    {
        var error = Assert.Single(BpmnSchema.Validate(XDocument.Parse(xml)));
        Assert.Contains("definitions", error);
    }

    [Fact]
    public void MinimalDefinitionsDocumentIsValid()
    {
        var document = XDocument.Parse($"""
            <definitions xmlns="{ModelNamespace}" id="Definitions_1" targetNamespace="urn:bizspec:test" />
            """);

        Assert.Empty(BpmnSchema.Validate(document));
    }

    [Fact]
    public void ProcessDocumentIsValid()
    {
        var document = XDocument.Parse($"""
            <definitions xmlns="{ModelNamespace}" id="Definitions_1" targetNamespace="urn:bizspec:test">
              <process id="Process_1" isExecutable="false">
                <startEvent id="StartEvent_1" />
                <task id="Task_1" />
                <endEvent id="EndEvent_1" />
                <sequenceFlow id="Flow_1" sourceRef="StartEvent_1" targetRef="Task_1" />
                <sequenceFlow id="Flow_2" sourceRef="Task_1" targetRef="EndEvent_1" />
              </process>
            </definitions>
            """);

        Assert.Empty(BpmnSchema.Validate(document));
    }

    [Fact]
    public void MissingRequiredAttributeIsRejected()
    {
        var document = XDocument.Parse($"""
            <definitions xmlns="{ModelNamespace}" id="Definitions_1" />
            """);

        var errors = BpmnSchema.Validate(document);

        Assert.Contains(errors, error => error.Contains("targetNamespace", StringComparison.Ordinal));
    }

    [Fact]
    public void DiagramInterchangeDocumentIsValid()
    {
        var document = XDocument.Parse($"""
            <definitions xmlns="{ModelNamespace}"
                         xmlns:bpmndi="{DiagramNamespace}"
                         xmlns:dc="{DcNamespace}"
                         xmlns:di="{DiNamespace}"
                         id="Definitions_1"
                         targetNamespace="urn:bizspec:test">
              <process id="Process_1">
                <startEvent id="StartEvent_1" />
              </process>
              <bpmndi:BPMNDiagram id="BPMNDiagram_1">
                <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNShape id="BPMNShape_1" bpmnElement="StartEvent_1">
                    <dc:Bounds x="100" y="100" width="36" height="36" />
                  </bpmndi:BPMNShape>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </definitions>
            """);

        Assert.Empty(BpmnSchema.Validate(document));
    }

    [Fact]
    public void InstanceSchemaLocationIsNotResolved()
    {
        var document = XDocument.Parse($"""
            <definitions xmlns="{ModelNamespace}"
                         xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                         xsi:schemaLocation="{ModelNamespace} https://external.invalid/bpmn.xsd"
                         id="Definitions_1"
                         targetNamespace="urn:bizspec:test" />
            """);

        Assert.Empty(BpmnSchema.Validate(document));
    }

    [Fact]
    public void ExternalDtdIsNotResolved()
    {
        var document = new XDocument(
            new XDocumentType("definitions", null, "https://external.invalid/bpmn.dtd", null),
            new XElement(
                XName.Get("definitions", ModelNamespace),
                new XAttribute("id", "Definitions_1"),
                new XAttribute("targetNamespace", "urn:bizspec:test")));

        Assert.Empty(BpmnSchema.Validate(document));
    }

    [Fact]
    public async Task ConcurrentValidationIsThreadSafe()
    {
        var document = XDocument.Parse($"""
            <definitions xmlns="{ModelNamespace}" id="Definitions_1" targetNamespace="urn:bizspec:test" />
            """);

        var results = await Task.WhenAll(
            Enumerable.Range(0, 32).Select(_ => Task.Run(() => BpmnSchema.Validate(document))));

        Assert.All(results, Assert.Empty);
    }

    [Fact]
    public void AllBundledSchemasUseTheExpectedLogicalNames()
    {
        var resources = typeof(BpmnSchema).Assembly.GetManifestResourceNames();
        var expected = new[] { "BPMN20.xsd", "BPMNDI.xsd", "DC.xsd", "DI.xsd", "Semantic.xsd" };

        Assert.All(expected, fileName =>
            Assert.Contains("BizSpec.Bpmn.Schemas." + fileName, resources));
    }
}
