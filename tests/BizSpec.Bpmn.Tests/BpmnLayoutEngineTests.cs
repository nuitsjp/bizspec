using static BizSpec.Bpmn.BpmnLayoutEngine;

namespace BizSpec.Bpmn.Tests;

public class BpmnLayoutEngineTests
{
    private static VNode TaskBox(string id, string actor) =>
        new() { Id = id, ActorId = actor, Kind = "task", W = 100, H = 60 };

    [Fact]
    public void PinnedTaskExpandsLaneAndVerticalRouteConnectsAtBothBorders()
    {
        var a = TaskBox("a", "sales");
        var b = TaskBox("b", "stock");
        var layout = new BpmnPositions();
        layout.Nodes["a"] = new() { X = 420, Y = 360 };
        layout.Nodes["b"] = new() { X = 420, Y = 510 };
        var diagram = Arrange(["sales", "stock"], "sales", new() { ["a"] = a, ["b"] = b },
            [new("a", "b", "", "ship")], layout);

        Assert.InRange(diagram.Lanes[1].Top, 420, 510);
        Assert.Equal(diagram.Lanes[0].Bottom, diagram.Lanes[1].Top);
        var line = Assert.Single(diagram.Forward);
        Assert.Equal((470d, 420d), line.Points[0]);
        Assert.Equal((470d, 508d), line.Points[^1]);
        Assert.True(diagram.Height > 570);
    }

    [Fact]
    public void UnpinnedTaskStaysInItsLaneWhenThePreviousLaneGrows()
    {
        var a = TaskBox("a", "sales");
        var b = TaskBox("b", "stock");
        var layout = new BpmnPositions();
        layout.Nodes["a"] = new() { X = 930, Y = 420 };
        var diagram = Arrange(["sales", "stock"], "sales", new() { ["a"] = a, ["b"] = b },
            [new("a", "b", "", "ship")], layout);

        Assert.True(b.Cy - b.H / 2 > diagram.Lanes[0].Bottom);
        Assert.True(b.Cy + b.H / 2 < diagram.Lanes[1].Bottom);
        var line = Assert.Single(diagram.Backward);
        Assert.Equal(a.Cx, line.Points[0].X);
        Assert.Equal(b.Cx, line.Points[^1].X);
    }

    [Fact]
    public void ExplicitRoutePlacesLabelOnLongestSegmentAndReservesSpace()
    {
        var layout = new BpmnPositions();
        layout.Edges["retry"] = new() { Points = [[290, 80], [1400, 80], [1400, 600], [440, 600]] };
        var diagram = Arrange(["sales"], "sales",
            new() { ["a"] = TaskBox("a", "sales"), ["b"] = TaskBox("b", "sales") },
            [new("a", "b", "再申請", "retry")], layout);

        var line = Assert.Single(diagram.Forward);
        Assert.Equal(845, line.LabelX);
        Assert.Equal(66, line.LabelY);
        Assert.True(diagram.Width > 1400);
        Assert.True(diagram.Height > 600);
    }
}
