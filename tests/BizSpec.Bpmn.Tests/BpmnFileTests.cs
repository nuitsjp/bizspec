using System.Text;
using System.Xml;
using System.Xml.Linq;
using BizSpec.Bpmn;

namespace BizSpec.Bpmn.Tests;

public sealed class BpmnFileTests
{
    private const string ModelNamespace = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private const string DiagramNamespace = "http://www.omg.org/spec/BPMN/20100524/DI";
    private const string DcNamespace = "http://www.omg.org/spec/DD/20100524/DC";
    private const string DiNamespace = "http://www.omg.org/spec/DD/20100524/DI";

    [Fact]
    public void SaveCreatesUtf8FileInASubdirectoryAndLoadPreservesJapaneseText()
    {
        InTemporaryDirectory(directory =>
        {
            var path = Path.Combine(directory, "nested", "注文", "model.bpmn");
            var source = new BpmnDocument(
                new BpmnModel
                {
                    Id = "definitions",
                    Name = "注文処理",
                    TargetNamespace = "urn:bizspec:test",
                    Processes = [new() { Id = "process", Name = "受付" }]
                },
                []);

            BpmnFile.Save(source, path);

            var bytes = File.ReadAllBytes(path);
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
            Assert.Contains("注文処理", text, StringComparison.Ordinal);
            Assert.Equal("注文処理", BpmnFile.Load(path).Model.Name);
            Assert.Equal("受付", BpmnFile.Load(path).Model.Processes[0].Name);
        });
    }

    [Fact]
    public void ReadRejectsDocumentThatViolatesTheBundledXsd()
    {
        var xml = $"""
            <definitions xmlns="{ModelNamespace}" id="definitions" />
            """;

        var error = Assert.Throws<InvalidDataException>(() => ReadXml(xml));

        Assert.Contains("BPMN 2.0 XSD", error.Message, StringComparison.Ordinal);
        Assert.Contains("targetNamespace", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadRejectsXsdValidDocumentThatViolatesModelRules()
    {
        var xml = $"""
            <definitions xmlns="{ModelNamespace}" id="definitions" targetNamespace="urn:bizspec:test">
              <process id="process">
                <startEvent id="start" />
              </process>
            </definitions>
            """;

        Assert.Empty(BpmnSchema.Validate(XDocument.Parse(xml)));
        var error = Assert.Throws<InvalidDataException>(() => ReadXml(xml));

        Assert.Contains("process", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadRejectsXsdValidDocumentWithInvalidDiagramCoordinates()
    {
        var xml = DiagramXml("-1");

        Assert.Empty(BpmnSchema.Validate(XDocument.Parse(xml)));
        var error = Assert.Throws<InvalidDataException>(() => ReadXml(xml));

        Assert.Contains("start", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadDoesNotResolveExternalSchemaReferences()
    {
        var xml = $"""
            <definitions xmlns="{ModelNamespace}"
                         xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                         xsi:schemaLocation="{ModelNamespace} https://external.invalid/bpmn.xsd"
                         id="definitions"
                         targetNamespace="urn:bizspec:test" />
            """;

        var document = ReadXml(xml);

        Assert.Equal("definitions", document.Model.Id);
    }

    [Fact]
    public void ReadProhibitsDtdBeforeReadingAnExternalResource()
    {
        var xml = $"""
            <!DOCTYPE definitions SYSTEM "https://external.invalid/bpmn.dtd">
            <definitions xmlns="{ModelNamespace}" id="definitions" targetNamespace="urn:bizspec:test" />
            """;

        var error = Assert.Throws<XmlException>(() => ReadXml(xml));

        Assert.Contains("DTD", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadLeavesTheInputStreamOpen()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(MinimalDefinitionsXml()));

        BpmnFile.Read(input);

        Assert.True(input.CanRead);
        input.Position = 0;
        Assert.NotEqual(-1, input.ReadByte());
    }

    [Fact]
    public void SaveDoesNotOverwriteAnExistingFileWhenTheDocumentIsInvalid()
    {
        InTemporaryDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.bpmn");
            var original = Encoding.UTF8.GetBytes("do not replace this file");
            File.WriteAllBytes(path, original);
            var invalid = new BpmnDocument(
                new BpmnModel
                {
                    Id = "definitions",
                    Processes =
                    [
                        new()
                        {
                            Id = "broken",
                            Nodes = [new() { Id = "start", Kind = BpmnKind.Start }]
                        }
                    ]
                },
                []);

            var error = Assert.Throws<InvalidDataException>(() => BpmnFile.Save(invalid, path));

            Assert.Contains("broken", error.Message, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllBytes(path));
        });
    }

    [Fact]
    public void SaveAndLoadRoundTripDiagramInterchange()
    {
        InTemporaryDirectory(directory =>
        {
            var path = Path.Combine(directory, "diagram.bpmn");
            var process = new BpmnProcess
            {
                Id = "process",
                Nodes =
                [
                    new() { Id = "start", Kind = BpmnKind.Start },
                    new() { Id = "task", Kind = BpmnKind.Task, Name = "確認" },
                    new() { Id = "end", Kind = BpmnKind.End }
                ],
                Flows =
                [
                    new() { Id = "start_to_task", From = "start", To = "task" },
                    new() { Id = "task_to_end", From = "task", To = "end" }
                ]
            };
            var diagram = new BpmnDiagram { Id = "diagram", Root = "process" };
            diagram.Shapes.Add(new("start", new(20, 30, 36, 36)));
            diagram.Shapes.Add(new("task", new(120, 20, 100, 60)) { Label = new(120, 90, 100, 20) });
            diagram.Shapes.Add(new("end", new(280, 30, 36, 36)));
            diagram.Edges.Add(new("start_to_task", [new(56, 48), new(120, 48)]));
            diagram.Edges.Add(new("task_to_end", [new(220, 48), new(280, 48)]));
            var source = new BpmnDocument(
                new BpmnModel
                {
                    Id = "definitions",
                    TargetNamespace = "urn:bizspec:test",
                    Processes = [process]
                },
                [diagram]);

            BpmnFile.Save(source, path);
            var actual = BpmnFile.Load(path);

            Assert.Equivalent(source.Model, actual.Model, strict: true);
            var actualDiagram = Assert.Single(actual.Diagrams);
            Assert.Equal(diagram.Id, actualDiagram.Id);
            Assert.Equal(diagram.Root, actualDiagram.Root);
            Assert.Equal(diagram.Shapes, actualDiagram.Shapes);
            Assert.Equal(diagram.Edges.Count, actualDiagram.Edges.Count);
            for (var index = 0; index < diagram.Edges.Count; index++)
            {
                var expectedEdge = diagram.Edges[index];
                var actualEdge = actualDiagram.Edges[index];
                Assert.Equal(expectedEdge.Element, actualEdge.Element);
                Assert.Equal(expectedEdge.Points, actualEdge.Points);
                Assert.Equal(expectedEdge.SourceElement, actualEdge.SourceElement);
                Assert.Equal(expectedEdge.TargetElement, actualEdge.TargetElement);
                Assert.Equal(expectedEdge.Label, actualEdge.Label);
                Assert.Equal(expectedEdge.IsLoop, actualEdge.IsLoop);
            }
        });
    }

    private static BpmnDocument ReadXml(string xml)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return BpmnFile.Read(input);
    }

    private static string MinimalDefinitionsXml() => $"""
        <definitions xmlns="{ModelNamespace}" id="definitions" targetNamespace="urn:bizspec:test" />
        """;

    private static string DiagramXml(string x) => $"""
        <definitions xmlns="{ModelNamespace}"
                     xmlns:bpmndi="{DiagramNamespace}"
                     xmlns:dc="{DcNamespace}"
                     xmlns:di="{DiNamespace}"
                     id="definitions"
                     targetNamespace="urn:bizspec:test">
          <process id="process">
            <startEvent id="start" />
            <endEvent id="end" />
            <sequenceFlow id="flow" sourceRef="start" targetRef="end" />
          </process>
          <bpmndi:BPMNDiagram id="diagram">
            <bpmndi:BPMNPlane id="plane" bpmnElement="process">
              <bpmndi:BPMNShape id="start_shape" bpmnElement="start">
                <dc:Bounds x="{x}" y="10" width="36" height="36" />
              </bpmndi:BPMNShape>
              <bpmndi:BPMNEdge id="flow_edge" bpmnElement="flow">
                <di:waypoint x="36" y="28" />
                <di:waypoint x="100" y="28" />
              </bpmndi:BPMNEdge>
            </bpmndi:BPMNPlane>
          </bpmndi:BPMNDiagram>
        </definitions>
        """;

    private static void InTemporaryDirectory(Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "BizSpec.Bpmn.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
