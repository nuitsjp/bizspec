using BizSpec.Yaml.Loading;
using System.Xml.Linq;
using BizSpec.Bpmn;
using BizSpec.Cli;
using BizSpec.Document;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class BpmnIntegrationTests : IDisposable
{
    private readonly string _root = ManualProcessTests.CreateReviewModel();
    private readonly StringWriter _stdout = new();
    private readonly StringWriter _stderr = new();

    private static string Repo(string directory)
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "bizspec.slnx"))) return Path.Combine(current.FullName, directory);
        throw new DirectoryNotFoundException();
    }

    private void Write(string path, string content)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private int Run(params string[] args) => CliApp.Run(args, _stdout, _stderr);

    public void Dispose()
    {
        _stdout.Dispose();
        _stderr.Dispose();
        TemporaryFolder.Delete(_root);
    }

    [Theory]
    [InlineData("spec", 3)]
    [InlineData("examples/order-management", 2)]
    public void EveryBusinessProcessSurvivesSchemaValidationAndReimport(string directory, int count)
    {
        var model = YamlModelValidator.LoadAndValidate(Repo(directory), loadImages: false).Model!;
        var original = BpmnMapper.Export(model);
        Assert.Empty(BpmnValidator.Validate(original));
        var xml = BpmnXml.Write(original);
        Assert.Empty(BpmnSchema.Validate(xml));
        var restored = BpmnXml.Read(xml);
        Assert.Empty(BpmnValidator.Validate(restored));
        Assert.Equal(count, restored.Diagrams.Count);
        Assert.Equal(count, restored.Model.Processes.Count);
        Assert.True(XNode.DeepEquals(xml, BpmnXml.Write(restored)));
        foreach (var diagram in restored.Diagrams)
            Assert.Equal("svg", XElement.Parse(new BpmnRenderer(restored.Model, diagram).Render()).Name.LocalName);
    }

    [Fact]
    public void AlternateApprovalsMergeWithoutSynchronizingAndShareTheOriginalTransitionHighlight()
    {
        var model = YamlModelValidator.LoadAndValidate(Repo("examples/order-management")).Model!;
        var useCase = model.BusinessUseCases.Single(u => u.Id == "order-fulfillment");
        var document = BpmnMapper.Export(model);
        var process = document.Model.Processes.Single(p => p.Name == useCase.Name);
        var fork = process.Nodes.Single(n => n.Id.EndsWith("_node_fork-prepare", StringComparison.Ordinal));
        var incoming = Assert.Single(process.Flows, f => f.To == fork.Id);
        var merge = process.Nodes.Single(n => n.Id == incoming.From);
        Assert.Equal(BpmnKind.Exclusive, merge.Kind);
        Assert.Equal(BpmnKind.Parallel, fork.Kind);
        Assert.Equal(2, process.Flows.Count(f => f.To == merge.Id));
        Assert.Equal(2, process.Flows.Count(f => f.From == fork.Id));
        Assert.Contains(process.Nodes, n => n.Kind == BpmnKind.End && n.Event == BpmnEvent.Terminate);
        foreach (var transition in new[] { "t-credit-approved", "t-approval-approved" })
        {
            var svg = XElement.Parse(new BpmnSvgRenderer().Render(model, useCase, new HashSet<string> { transition }));
            var line = svg.Descendants("g").Single(g => (string?)g.Attribute("data-bpmn-id") == incoming.Id).Element("path")!;
            Assert.Contains("is-highlighted", line.Attribute("class")!.Value);
            Assert.Null(line.Attribute("data-tid"));
            Assert.Equal(useCase.Transitions.Count, svg.Descendants("path").Count(p => p.Attribute("data-tid") is not null));
        }
    }

    [Fact]
    public void AutomaticOrderFlowDoesNotPassThroughAnyUnrelatedTaskOrGateway()
    {
        var model = YamlModelValidator.LoadAndValidate(Repo("examples/order-management")).Model!;
        var document = BpmnMapper.Export(model);
        var elements = document.Model.Elements().ToDictionary(e => e.Id);
        foreach (var diagram in document.Diagrams)
        foreach (var edge in diagram.Edges)
        {
            var flow = (BpmnFlow)elements[edge.Element];
            foreach (var shape in diagram.Shapes)
            {
                if (shape.Element == flow.From || shape.Element == flow.To || elements[shape.Element] is not BpmnNode) continue;
                var box = shape.Bounds;
                foreach (var (a, b) in edge.Points.Zip(edge.Points.Skip(1)))
                {
                    Assert.True(Math.Min(a.X, b.X) >= box.Right || Math.Max(a.X, b.X) <= box.X ||
                        Math.Min(a.Y, b.Y) >= box.Bottom || Math.Max(a.Y, b.Y) <= box.Y,
                        $"{flow.Id} intersects {shape.Element}");
                }
            }
        }
        var order = document.Diagrams.Single(d => d.Root.Contains("fulfillment"));
        var join = order.Shapes.Single(s => s.Element.EndsWith("_join-ready", StringComparison.Ordinal)).Bounds;
        var stock = order.Edges.Single(e => e.Element.EndsWith("_t-stock-allocated", StringComparison.Ordinal));
        var invoice = order.Edges.Single(e => e.Element.EndsWith("_t-invoice-prepared", StringComparison.Ordinal));
        Assert.Equal(join.Cy, stock.Points[^1].Y);
        Assert.Equal(join.Cx, invoice.Points[^1].X);
        Assert.True(invoice.Points[^1].Y < join.Y);
    }

    [Fact]
    public void ParentAndCalledManualProcessAreInTheSameXmlWithTheRequestedGeometry()
    {
        Write("layouts/bpmn.yaml", """
            views:
              use-cases/paper-flow:
                nodes:
                  t-rev: { x: 298.25, y: 84, w: 214, h: 86 }
                gateways:
                  t-rev: { x: 588, y: 109 }
                edges:
                  rev-ok:
                    points: [[624, 127], [782, 127], [782, 87], [848, 87]]
                    label_pos: [708, 114]
              tasks/review-paper:
                nodes:
                  p-check: { x: 275, y: 70 }
            """);
        var file = Path.Combine(_root, "output", "both.bpmn");
        var result = Run("export-bpmn", _root, "-o", file);
        Assert.True(result == 0, _stderr.ToString());
        var document = BpmnFile.Load(file);
        var call = document.Model.Processes.SelectMany(p => p.Nodes).Single(n => n.Kind == BpmnKind.CallActivity);
        var child = document.Model.Processes.Single(p => p.Id == call.CalledElement);
        Assert.Contains(child.Nodes, n => n.Kind == BpmnKind.ManualTask);
        var parent = document.Diagrams.Single(d => d.Shapes.Any(s => s.Element == call.Id));
        Assert.Equal(new BpmnBounds(298.25, 84, 214, 86), parent.Shapes.Single(s => s.Element == call.Id).Bounds);
        Assert.Contains(parent.Shapes, s => s.Bounds.X == 588 && s.Bounds.Y == 109);
        var edge = parent.Edges.Single(e => e.Element.EndsWith("_rev-ok", StringComparison.Ordinal));
        Assert.Equal(new BpmnPoint(782, 87), edge.Points[2]);
        Assert.Equal(708, edge.Label!.Value.Cx);
        Assert.Equal(114, edge.Label!.Value.Cy);
        Assert.Contains(document.Diagrams.SelectMany(d => d.Shapes), s => s.Bounds.X == 275 && s.Bounds.Y == 70);

        var svg = Path.Combine(_root, "preview.svg");
        Assert.Equal(2, Run("render-bpmn", file, "-o", svg));
        Assert.Contains(parent.Id, _stderr.ToString());
        Assert.False(File.Exists(svg));
        Assert.Equal(0, Run("render-bpmn", file, "--diagram", parent.Id, "--output=" + svg));
        Assert.Contains("M624 127 L782 127 L782 87 L848 87", File.ReadAllText(svg));
    }

    [Fact]
    public void IndependentDiagramBelongsToBusinessButNeverChangesTheTestCatalog()
    {
        var before = YamlModelValidator.LoadAndValidate(_root).Model!;
        Write("business/bpmn/choice.yaml", """
            id: choice
            name: 承認先を選ぶ
            processes:
              - id: process
                nodes:
                  - { id: source, kind: start }
                  - { id: select, kind: inclusive, default_flow: standard }
                  - { id: low, kind: end, name: 通常 }
                  - { id: high, kind: end, name: 高額 }
                flows:
                  - { id: begin, from: source, to: select }
                  - { id: standard, from: select, to: low }
                  - { id: special, from: select, to: high, condition: "total > 100" }
            """);
        Write("layouts/bpmn.yaml", """
            views:
              diagrams/choice/process:
                nodes: { select: { x: 238, y: 72 } }
                edges: { special: { points: [[256, 108], [256, 160], [400, 160]] } }
            """);
        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Empty(result.Warnings);
        Assert.Equal(TestCaseCsvBuilder.Build(before), TestCaseCsvBuilder.Build(result.Model!));
        var html = new SingleFileHtmlBuilder().BuildDocument(result.Model!, isDevMode: false);
        Assert.Contains("data-route=\"/business/bpmn/choice\"", html);
        Assert.Contains("href=\"#/business/bpmn/choice\"", html);
        Assert.Contains("M256 108 L256 160 L400 160", html);
        Assert.Contains("total &gt; 100", html);
        Assert.DoesNotContain("/business/bpmn/choice", ViewerHtml.PageHtml(html, "/tests"));
        var file = Path.Combine(_root, "choice.bpmn");
        Assert.Equal(0, Run("export-bpmn", _root, "--definitions=choice", "--output", file));
        var process = Assert.Single(BpmnFile.Load(file).Model.Processes);
        Assert.Equal("standard", process.Nodes.Single(n => n.Kind == BpmnKind.Inclusive).DefaultFlow);
        Assert.Equal("total > 100", process.Flows.Single(f => f.Id == "special").Condition);
    }

    [Fact]
    public void RuleTaskAndTypedProcessInputsSurviveYamlExportAndSvgRendering()
    {
        const string input = "business/bpmn/decision.yaml";
        Write(input, """
            id: decision
            name: 申請の判断
            imports:
              - { namespace: "urn:rules", location: missing.dmn, import_type: "urn:dmn" }
            item_definitions:
              - { id: text, structure_ref: string, structure_namespace: "http://www.w3.org/2001/XMLSchema" }
            global_tasks:
              - { id: reviewer, kind: user_task, implementation: "##WebService" }
            processes:
              - id: review
                nodes:
                  - { id: input, kind: data_input, name: 申請, item_subject_ref: text, data_state: 受付済 }
                  - { id: output, kind: data_output, name: 結果, item_subject_ref: text }
                  - { id: apply, kind: business_rule_task, name: 申請を判定する }
                  - { id: verify, kind: call_activity, called_element: reviewer, name: 判定を確認 }
                flows:
                  - { id: next, from: apply, to: verify }
                  - { id: consume, kind: data_association, from: input, to: apply }
                  - { id: produce, kind: data_association, from: apply, to: output }
            """);
        var file = Path.Combine(_root, "decision.bpmn");
        var svg = Path.Combine(_root, "decision.svg");
        Assert.True(Run("export-bpmn", _root, "--definitions", "decision", "-o", file) == 0, _stderr.ToString());
        var model = BpmnFile.Load(file).Model;
        Assert.Equal("missing.dmn", Assert.Single(model.Imports).Location);
        Assert.Equal("http://www.w3.org/2001/XMLSchema", Assert.Single(model.ItemDefinitions).StructureNamespace);
        Assert.Equal("##WebService", Assert.Single(model.GlobalTasks).Implementation);
        var process = Assert.Single(model.Processes);
        Assert.Equal("reviewer", process.Nodes.Single(n => n.Kind == BpmnKind.CallActivity).CalledElement);
        Assert.Equal("text", process.Nodes.Single(n => n.Kind == BpmnKind.DataOutput).ItemSubjectRef);
        Assert.Equal("受付済", process.Nodes.Single(n => n.Kind == BpmnKind.DataInput).DataState);
        Assert.Equal(0, Run("render-bpmn", file, "-o", svg));
        Assert.Contains("申請 [受付済]", File.ReadAllText(svg));
    }

    [Fact]
    public void ExportCannotOverwriteAnInputModelFile()
    {
        var input = Path.Combine(_root, "business", "bpmn", "review.yaml");
        Write("business/bpmn/review.yaml", "id: review\nname: 審査\nprocesses: [{ id: proc, nodes: [{ id: task, kind: task }] }]");
        var original = File.ReadAllText(input);
        Assert.Equal(1, Run("export-bpmn", _root, "--definitions", "review", "-o", input));
        Assert.Contains("出力先", _stderr.ToString());
        Assert.Equal(original, File.ReadAllText(input));
    }

    [Fact]
    public void ShippingExampleRendersWithExplicitPositionAndDoesNotEnterTheBusinessExport()
    {
        var root = Repo("examples/order-management");
        var file = Path.Combine(_root, "shipping.bpmn");
        Assert.Equal(0, Run("export-bpmn", root, "--definitions", "shipping", "-o", file));
        var document = BpmnFile.Load(file);
        var diagram = Assert.Single(document.Diagrams);
        Assert.Equal(new BpmnBounds(165, 180, 142, 56), diagram.Shapes.Single(s => s.Element == "send").Bounds);
        Assert.Equal(BpmnMessageVisibleKind.Initiating, diagram.Edges.Single(e => e.Element == "outbound").MessageVisibleKind);
        var collaboration = Assert.Single(document.Model.Collaborations);
        Assert.Equal(2, collaboration.Flows.Count(f => f.Kind == BpmnFlowKind.Message));
        Assert.Equal("PT30M", document.Model.Processes[0].Nodes.Single(n => n.Event == BpmnEvent.Timer).Expression);
        var svg = Path.Combine(_root, "shipping.svg");
        Assert.Equal(0, Run("render-bpmn", file, "-o", svg));
        Assert.Contains("集荷を依頼する", File.ReadAllText(svg));
        Assert.Equal(0, Run("export-bpmn", root, "-o", file));
        Assert.DoesNotContain("PT30M", File.ReadAllText(file));
    }

    [Fact]
    public void CyclicAssociationAnchorsAreReportedUnlessAGivenRouteLocatesOneOfThem()
    {
        Write("business/bpmn/notes.yaml", """
            id: notes
            name: 確認事項
            processes:
              - id: review
                nodes:
                  - { id: memo, kind: annotation, name: 条件 }
                  - { id: detail, kind: annotation, name: 例外 }
                flows:
                  - { id: first, kind: association, from: memo, to: second }
                  - { id: second, kind: association, from: detail, to: first }
            """);
        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.FilePath == "business/bpmn/notes.yaml" && d.Message.Contains("循環参照"));
        Write("layouts/bpmn.yaml", """
            views:
              diagrams/notes/review:
                edges:
                  first: { points: [[120, 20], [160, 20]] }
            """);
        var file = Path.Combine(_root, "notes.bpmn");
        Assert.True(Run("export-bpmn", _root, "--definitions", "notes", "-o", file) == 0, _stderr.ToString());
        var diagram = Assert.Single(BpmnFile.Load(file).Diagrams);
        Assert.Equal(2, diagram.Edges.Count);
        Assert.Equal(new BpmnPoint(140, 20), diagram.Edges.Single(e => e.Element == "second").Points[^1]);
    }

    [Fact]
    public void InvalidDiagramIsReportedAtTheSourceAndCannotBeExported()
    {
        Write("business/bpmn/invalid.yaml", """
            id: invalid
            processes:
              - id: process
                nodes:
                  - { id: begin, kind: start }
                flows:
                  - { id: dangling, from: begin, to: missing }
            """);
        var result = YamlModelValidator.LoadAndValidate(_root);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, d => d.FilePath == "business/bpmn/invalid.yaml" && d.Element == "dangling" && d.Message.Contains("missing"));
        var file = Path.Combine(_root, "invalid.bpmn");
        Assert.Equal(1, Run("export-bpmn", _root, "--definitions", "invalid", "-o", file));
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("export-bpmn", "--definitions")]
    [InlineData("render-bpmn", "--diagram")]
    public void InvalidOptionsProduceUsageErrors(string command, string option)
    {
        Assert.Equal(2, Run(command, _root, option));
        Assert.Equal(2, Run(command, _root, "--unknown"));
        Assert.Equal(2, Run(command, _root, "-o", "--help-me"));
        Assert.Equal(2, Run(command));
        Assert.Equal(0, Run(command, "--help"));
        Assert.Contains(option, _stdout.ToString());
    }

    [Fact]
    public void XmlWithoutDiIsLaidOutButMalformedXmlCannotReplaceOutput()
    {
        var input = Path.Combine(_root, "input.bpmn");
        var output = Path.Combine(_root, "output.svg");
        Write("input.bpmn", """
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:test">
              <process id="test"><userTask id="review" name="審査する"/></process>
            </definitions>
            """);
        Assert.Equal(0, Run("render-bpmn", input, "-o", output));
        Assert.Contains("審査する", File.ReadAllText(output));
        Assert.Equal(1, Run("render-bpmn", input, "-o", input));
        Write("input.bpmn", "<definitions>");
        Assert.Equal(1, Run("render-bpmn", input, "-o", output));
        Assert.Contains("審査する", File.ReadAllText(output));
    }
}
