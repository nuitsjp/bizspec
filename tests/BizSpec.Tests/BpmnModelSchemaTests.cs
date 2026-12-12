using BizSpec.Bpmn;
using BizSpec.Yaml.Loading;

namespace BizSpec.Tests;

public sealed class BpmnModelSchemaTests
{
    [Fact]
    public void BpmnModelYamlUsesSnakeCaseAndStringEnums()
    {
        var diagnostics = YamlSchemaValidator.Validate("business/bpmn/order-flow.yaml", """
            id: order-flow
            target_namespace: urn:bizspec:order
            processes:
              - id: main-process
                nodes:
                  - id: start
                    kind: start
                  - id: review-task
                    kind: user_task
                flows:
                  - id: start-review
                    from: start
                    to: review-task
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void BpmnModelYamlRejectsIntegerEnumsAndMissingProcessOrCollaboration()
    {
        Assert.NotEmpty(YamlSchemaValidator.Validate("business/bpmn/order-flow.yaml", """
            id: order-flow
            processes:
              - id: main-process
                nodes:
                  - id: start
                    kind: 0
            """));

        Assert.NotEmpty(YamlSchemaValidator.Validate("business/bpmn/order-flow.yaml", """
            id: order-flow
            """));

        Assert.NotEmpty(YamlSchemaValidator.Validate("business/bpmn/order-flow.yaml", """
            id: order-flow
            processes: []
            collaborations: []
            """));
    }

    [Fact]
    public void EmbeddedProcessBodyCannotCarryProcessIdentity()
    {
        var diagnostics = YamlSchemaValidator.Validate("business/bpmn/order-flow.yaml", """
            id: order-flow
            processes:
              - id: main-process
                nodes:
                  - id: embedded
                    kind: sub_process
                    body:
                      id: nested-process
                      nodes: []
            """);

        Assert.NotEmpty(diagnostics);
    }

    [Fact]
    public void IndependentDiagramViewAcceptsXmlIdsAndExpanded()
    {
        var diagnostics = YamlSchemaValidator.Validate("layouts/bpmn.yaml", """
            views:
              diagrams/order-flow/Process_1:
                nodes:
                  Process_1: { x: 10, y: 20, w: 300, h: 180, expanded: true }
                  Sub_1: { expanded: false }
                  Gateway_1: { marker_visible: false, label_pos: [0, 10.5] }
                edges:
                  Flow_1: { points: [[10, 20], [30, 40]] }
                  Message_1: { message_visible_kind: non_initiating }
            """);

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("nodes: { Task_1: { x: 7 } }")]
    [InlineData("nodes: { Task_1: { y: 7 } }")]
    [InlineData("nodes: { Task_1: { x: -1, y: 2 } }")]
    [InlineData("nodes: { Task_1: { w: 0 } }")]
    [InlineData("nodes: { Task_1: { h: -1 } }")]
    [InlineData("nodes: { Event_1: { label_pos: [0] } }")]
    [InlineData("nodes: { Gateway_1: { marker_visible: 1 } }")]
    [InlineData("edges: { Flow_1: { points: [[1, 2]] } }")]
    [InlineData("edges: { Message_1: { message_visible_kind: send } }")]
    public void IndependentDiagramRejectsMalformedPositionsAndDisplayOptions(string entry)
    {
        Assert.NotEmpty(YamlSchemaValidator.Validate("layouts/bpmn.yaml", $"""
            views:
              diagrams/order-flow/Process_1:
                {entry}
            """));
    }

    [Fact]
    public void BpmnModelsLoadFromBusinessBpmnDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-bpmn-model-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "business", "bpmn"));
        try
        {
            File.WriteAllText(Path.Combine(root, "bizspec.yaml"), "schema_version: \"0.1\"\nname: Sample\n");
            File.WriteAllText(Path.Combine(root, "business", "actors.yaml"), "actors: []\n");
            File.WriteAllText(Path.Combine(root, "business", "objects.yaml"), "objects: []\n");
            File.WriteAllText(Path.Combine(root, "business", "bpmn", "order-flow.yaml"), """
                id: order-flow
                processes:
                  - id: main-process
                    nodes:
                      - id: start
                        kind: start
                      - id: review-task
                        kind: user_task
                    flows:
                      - id: start-review
                        from: start
                        to: review-task
                """);

            var (model, diagnostics) = new ModelLoader().Load(root);

            Assert.NotNull(model);
            Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == BizSpec.Core.Validation.DiagnosticSeverity.Error);
            var bpmn = Assert.Single(model!.BpmnModels);
            Assert.Equal("order-flow", bpmn.Id);
            Assert.Equal(BpmnFlowKind.Sequence, Assert.Single(Assert.Single(bpmn.Processes).Flows).Kind);
            Assert.Contains("business/bpmn/order-flow.yaml", model.FileVersions.Keys);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
