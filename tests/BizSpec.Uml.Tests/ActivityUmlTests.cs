using BizSpec.Uml;

namespace BizSpec.Uml.Tests;

public sealed class ActivityUmlTests
{
    [Fact]
    public void LayoutContainsStableShapeAndRouteIds()
    {
        var diagram = BasicDiagram();
        var layout = new UmlActivityRenderer().Layout(diagram);

        Assert.Equal(diagram.Nodes.Count, diagram.Nodes.Count(node => layout.Shapes.ContainsKey(node.Id)));
        Assert.Equal(diagram.Edges.Count, diagram.Edges.Count(edge => layout.Edges.ContainsKey(edge.Id)));
        Assert.Contains("e-decision", layout.Labels.Keys);
        Assert.All(diagram.Edges, edge => Assert.True(layout.Edges[edge.Id].Count >= 2));
        var decision = layout.Shapes["n-decision"];
        var decisionRoute = layout.Edges["e-decision"];
        Assert.Equal(decision.Right, decisionRoute[0].X, 6);
        Assert.Equal(decision.Cy, decisionRoute[0].Y, 6);
    }

    [Fact]
    public void RenderEscapesLabelsAndRendersUmlNotation()
    {
        var diagram = BasicDiagram();
        var svg = new UmlActivityRenderer().Render(diagram, highlightEdges: new[] { "e-decision" }.ToHashSet(StringComparer.Ordinal));

        Assert.Contains("data-element-id=\"n-start\"", svg);
        Assert.Contains("data-tid=\"e-decision\"", svg);
        Assert.Contains("is-highlighted", svg);
        Assert.Contains("&lt;value&gt;", svg);
        Assert.Contains("[yes]", svg);
    }

    [Fact]
    public void ValidatorReportsInvalidFinalAndMissingEndpoint()
    {
        var diagram = new UmlActivity(
            "activity:invalid",
            "Invalid",
            [new UmlActivityFinalNode("final")],
            [new UmlControlFlow("edge", "missing", "final"), new UmlControlFlow("edge", "final", "final")]);

        var diagnostics = UmlValidator.Validate(diagram);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "ACT_EDGE_SOURCE");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "ACT_FINAL_OUTGOING");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "ACT_ID_DUPLICATE");
    }

    [Fact]
    public void ForkJoinAndObjectFlowHaveDistinctNotation()
    {
        var diagram = new UmlActivity(
            "activity:parallel",
            "Parallel",
            [
                new UmlInitialNode("start"),
                new UmlForkNode("fork"),
                new UmlActionNode("left", "Left"),
                new UmlActionNode("right", "Right"),
                new UmlJoinNode("join"),
                new UmlCentralBufferNode("object", "Result", "ResultType"),
                new UmlCentralBufferNode("object-target", "Target", "ResultType"),
                new UmlActivityFinalNode("final"),
            ],
            [
                new UmlControlFlow("start-fork", "start", "fork"),
                new UmlControlFlow("fork-left", "fork", "left"),
                new UmlControlFlow("fork-right", "fork", "right"),
                new UmlControlFlow("left-join", "left", "join"),
                new UmlControlFlow("right-join", "right", "join"),
                new UmlControlFlow("join-final", "join", "final"),
                new UmlObjectFlow("object-flow", "object", "object-target"),
            ]);

        var svg = new UmlActivityRenderer().Render(diagram);
        Assert.Contains("data-element-id=\"fork\"", svg);
        Assert.Contains("data-element-id=\"join\"", svg);
        Assert.Contains("fl-object", svg);
        var diagnostics = UmlValidator.Validate(diagram);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code is "ACT_FORK_INCOMING" or "ACT_NODE_OUTGOING" or "ACT_NODE_FLOW_KIND");
    }

    [Fact]
    public void PartitionMembershipProducesSemanticBoundsAndLabel()
    {
        var diagram = new UmlActivity(
            "activity:partition",
            "Partition",
            [new UmlInitialNode("start"), new UmlActionNode("action", "Run") { PartitionId = "lane" }, new UmlActivityFinalNode("final")],
            [new UmlControlFlow("start-action", "start", "action"), new UmlControlFlow("action-final", "action", "final")],
            [new UmlActivityPartition("lane", "Worker")]);

        var renderer = new UmlActivityRenderer();
        var layout = renderer.Layout(diagram);
        var svg = renderer.Render(diagram, layout);

        Assert.Contains("lane", layout.Shapes.Keys);
        Assert.Contains("lane", layout.Labels.Keys);
        Assert.Contains("activity-partition", svg);
    }

    [Fact]
    public void DecisionInputsToOneFinalStaySeparateUntilTheTarget()
    {
        var diagram = new UmlActivity(
            "activity:fan-in",
            "Fan in",
            [new UmlInitialNode("start"), new UmlDecisionNode("first"), new UmlDecisionNode("second"), new UmlActivityFinalNode("final", "Done")],
            [
                new UmlControlFlow("start-first", "start", "first"),
                new UmlControlFlow("start-second", "start", "second"),
                new UmlControlFlow("first-final", "first", "final", "first"),
                new UmlControlFlow("second-final", "second", "final", "second"),
            ]);

        var layout = new UmlActivityRenderer().Layout(diagram);
        var first = layout.Edges["first-final"];
        var second = layout.Edges["second-final"];

        Assert.NotEqual(first[0], second[0]);
        Assert.Equal(first[^1], second[^1]);
        Assert.NotEqual(first[^2], second[^2]);
        Assert.DoesNotContain(
            first.Zip(first.Skip(1)),
            segment => second.Zip(second.Skip(1)).Any(other => segment.First == other.First && segment.Second == other.Second));
    }

    [Fact]
    public void PinsAreRectanglesWithReadableLabelsAndPinSpecificRoutes()
    {
        var action = new UmlActionNode("action", "Process")
        {
            Inputs = [new UmlInputPin("in-amount", "Amount", "Money") { Multiplicity = "1" }, new UmlInputPin("in-code", "Code", "string")],
            Outputs = [new UmlOutputPin("out-approved", "Approved", "bool")],
        };
        var diagram = new UmlActivity(
            "activity:pins",
            "Pins",
            [action, new UmlCentralBufferNode("input", "Input"), new UmlCentralBufferNode("output", "Output")],
            [
                new UmlObjectFlow("amount", "input", "action") { TargetPinId = "in-amount" },
                new UmlObjectFlow("code", "input", "action") { TargetPinId = "in-code" },
                new UmlObjectFlow("approved", "action", "output") { SourcePinId = "out-approved" },
            ]);

        var renderer = new UmlActivityRenderer();
        var layout = renderer.Layout(diagram);
        var svg = renderer.Render(diagram, layout);

        foreach (var pinId in new[] { "in-amount", "in-code", "out-approved" })
        {
            Assert.Contains(pinId, layout.Shapes.Keys);
            Assert.Equal(8, layout.Shapes[pinId].Width);
            Assert.Equal(8, layout.Shapes[pinId].Height);
        }
        Assert.NotEqual(layout.Shapes["in-amount"].Cy, layout.Shapes["in-code"].Cy);
        Assert.Equal(layout.Shapes["in-amount"].Cy, layout.Edges["amount"].Last().Y, 6);
        Assert.Equal(layout.Shapes["in-code"].Cy, layout.Edges["code"].Last().Y, 6);
        Assert.Equal(layout.Shapes["out-approved"].Cy, layout.Edges["approved"].First().Y, 6);
        Assert.Contains("<rect class=\"activity-pin\"", svg);
        Assert.Contains("Amount : Money", svg);
        Assert.Contains("Approved : bool", svg);
        Assert.Empty(UmlValidator.Validate(diagram));
    }

    [Fact]
    public void InterruptibleRegionDrawsLightningAndValidatesMembership()
    {
        var valid = new UmlActivity(
            "activity:interrupt",
            "Interrupt",
            [new UmlActionNode("inside", "Run"), new UmlActivityFinalNode("outside", "Stopped")],
            [new UmlControlFlow("cancel", "inside", "outside")],
            [new UmlActivityPartition("lane", "Worker") { Represents = "missing" }],
            interruptibleRegions: [new UmlInterruptibleActivityRegion("region", "Cancelable", ["inside"]) { InterruptingEdgeIds = ["cancel"] }]);

        var renderer = new UmlActivityRenderer();
        var layout = renderer.Layout(valid);
        var svg = renderer.Render(valid, layout);

        Assert.Contains("activity-interrupt", svg);
        Assert.Contains("data-element-id=\"cancel:interrupt\"", svg);
        Assert.Contains("ACT_PARTITION_REPRESENTS", UmlValidator.Validate(valid).Select(x => x.Code));

        var invalidRegion = valid with
        {
            Partitions = [],
            InterruptibleRegions = [new UmlInterruptibleActivityRegion("region", "Cancelable", ["inside"]) { InterruptingEdgeIds = ["outside-edge"] }],
            Edges = [new UmlControlFlow("outside-edge", "outside", "inside")],
        };
        var invalid = UmlValidator.Validate(invalidRegion);
        Assert.Contains(invalid, x => x.Code == "ACT_REGION_INTERRUPT_SOURCE");
        Assert.Contains(invalid, x => x.Code == "ACT_REGION_INTERRUPT_TARGET");
    }

    [Fact]
    public void ValidatorReportsPinOwnerMismatch()
    {
        var diagram = new UmlActivity(
            "activity:pin-owner",
            "Pin owner",
            [
                new UmlActionNode("first", "First") { Inputs = [new UmlInputPin("first-in", "Input")] },
                new UmlActionNode("second", "Second") { Inputs = [new UmlInputPin("second-in", "Input")] },
                new UmlCentralBufferNode("source", "Source"),
            ],
            [new UmlObjectFlow("wrong-owner", "source", "second") { TargetPinId = "first-in" }]);

        var diagnostics = UmlValidator.Validate(diagram);

        Assert.Contains(diagnostics, x => x.Code == "ACT_EDGE_TARGET_PIN_OWNER");
    }

    private static UmlActivity BasicDiagram() => new(
        "activity:basic",
        "Basic",
        [
            new UmlInitialNode("n-start"),
            new UmlActionNode("n-action", "<value>"),
            new UmlDecisionNode("n-decision"),
            new UmlActivityFinalNode("n-final", "Done"),
        ],
        [
            new UmlControlFlow("e-start", "n-start", "n-action"),
            new UmlControlFlow("e-action", "n-action", "n-decision"),
            new UmlControlFlow("e-decision", "n-decision", "n-final", "yes"),
        ]);
}
