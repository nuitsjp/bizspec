using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnXmlTests
{
    // BPMN 2.0.2 Tables 2.1 and 2.2, including each non-interrupting boundary variant.
    public static IEnumerable<object[]> EventCases()
    {
        foreach (var (kind, events) in new Dictionary<BpmnKind, BpmnEvent[]>
        {
            [BpmnKind.Start] = [BpmnEvent.None, BpmnEvent.Message, BpmnEvent.Timer, BpmnEvent.Signal, BpmnEvent.Conditional],
            [BpmnKind.End] = [BpmnEvent.None, BpmnEvent.Message, BpmnEvent.Terminate, BpmnEvent.Signal, BpmnEvent.Error, BpmnEvent.Escalation],
            [BpmnKind.Catch] = [BpmnEvent.Link, BpmnEvent.Message, BpmnEvent.Timer, BpmnEvent.Signal, BpmnEvent.Conditional],
            [BpmnKind.Throw] = [BpmnEvent.Link, BpmnEvent.Message, BpmnEvent.Signal, BpmnEvent.Escalation],
            [BpmnKind.Boundary] = [BpmnEvent.Message, BpmnEvent.Timer, BpmnEvent.Error, BpmnEvent.Signal, BpmnEvent.Conditional]
        })
        {
            foreach (var eventType in events)
                yield return [kind, eventType, true];
        }
        foreach (var eventType in new[] { BpmnEvent.Message, BpmnEvent.Timer, BpmnEvent.Escalation, BpmnEvent.Signal, BpmnEvent.Conditional })
            yield return [BpmnKind.Boundary, eventType, false];
    }

    [Theory]
    [MemberData(nameof(EventCases))]
    public void EventDefinitionsKeepPhaseConditionPayloadAndInterruptingBehavior(
        BpmnKind kind, BpmnEvent eventType, bool cancel)
    {
        var node = new BpmnNode
        {
            Kind = kind, Id = "event", Name = "Payment", Event = eventType, Documentation = "Payment processing",
            AttachedTo = kind == BpmnKind.Boundary ? "pay" : null,
            CancelActivity = cancel,
            Reference = eventType switch
            {
                BpmnEvent.Message => "message",
                BpmnEvent.Signal => "signal",
                BpmnEvent.Escalation => "escalation",
                BpmnEvent.Error => "error",
                _ => null
            },
            Expression = eventType switch
            {
                BpmnEvent.Timer => "PT5M",
                BpmnEvent.Conditional => "amount > 0 && amount < 20",
                BpmnEvent.Link => "Payment received",
                _ => null
            }
        };
        var source = Document(new() { Id = "orders", Nodes = [new() { Kind = BpmnKind.Task, Id = "pay" }, node] });
        source.Model.Messages.Add(new() { Id = "message", Name = "Notification" });
        source.Model.Signals.Add(new() { Id = "signal", Name = "Paid" });
        source.Model.Escalations.Add(new() { Id = "escalation", Name = "Manager" });
        source.Model.Errors.Add(new() { Id = "error", Name = "Declined" });
        var copy = RoundTrip(source, out var xml);
        Assert.Equivalent(source.Model, copy.Model, strict: true);
        var serialized = xml.Descendants().Single(e => (string?)e.Attribute("id") == "event");
        Assert.Equal(kind switch
        {
            BpmnKind.Start => "startEvent",
            BpmnKind.End => "endEvent",
            BpmnKind.Catch => "intermediateCatchEvent",
            BpmnKind.Throw => "intermediateThrowEvent",
            BpmnKind.Boundary => "boundaryEvent",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        }, serialized.Name.LocalName);
        if (eventType != BpmnEvent.None)
            Assert.NotNull(serialized.Element(Model + (eventType.ToString().ToLowerInvariant() + "EventDefinition")));
        if (kind == BpmnKind.Boundary)
        {
            Assert.Equal(cancel, (bool?)serialized.Attribute("cancelActivity"));
            Assert.Equal("pay", (string?)serialized.Attribute("attachedToRef"));
        }
    }

    [Theory]
    [InlineData(BpmnTimer.Cycle, "timeCycle", "R5/PT10M")]
    [InlineData(BpmnTimer.Date, "timeDate", "2030-04-15T00:00:00Z")]
    [InlineData(BpmnTimer.Duration, "timeDuration", "PT1H")]
    public void TimerExpressionsUseTheDeclaredType(BpmnTimer timer, string element, string expression)
    {
        var source = Document(new()
        {
            Id = "schedule",
            Nodes = [new() { Kind = BpmnKind.Start, Id = "start", Event = BpmnEvent.Timer, Timer = timer, Expression = expression }]
        });
        var copy = RoundTrip(source, out var xml);
        Assert.Equivalent(source.Model, copy.Model, strict: true);
        Assert.Equal(expression, xml.Descendants(Model + element).Single().Value);
    }

    [Theory]
    [InlineData(BpmnTimer.Duration)]
    [InlineData(BpmnTimer.Date)]
    [InlineData(BpmnTimer.Cycle)]
    public void EmptyTimerDefinitionKeepsTheTimerType(BpmnTimer timer)
    {
        var source = Document(new()
        {
            Id = "schedule",
            Nodes = [new() { Kind = BpmnKind.Start, Id = "start", Event = BpmnEvent.Timer, Timer = timer }]
        });
        var copy = RoundTrip(source, out var xml);
        Assert.Equivalent(source.Model, copy.Model, strict: true);
        if (timer == BpmnTimer.Duration)
            Assert.Empty(xml.Descendants(Model + "timerEventDefinition").Single().Elements());
    }

    [Fact]
    public void DiagramGeometryAndOptionalBooleansSurviveRepeatedShapesOnDifferentPlanes()
    {
        var process = new BpmnProcess
        {
            Id = "p",
            Nodes =
            [
                new() { Id = "start", Kind = BpmnKind.Start },
                new() { Id = "end", Kind = BpmnKind.End },
                new() { Id = "sub", Kind = BpmnKind.SubProcess, Body = new BpmnProcess() }
            ],
            Flows = [new() { Id = "move", From = "start", To = "end" }]
        };
        var first = new BpmnDiagram { Id = "view", Name = "Full", Root = "p" };
        var second = new BpmnDiagram { Id = "detail", Root = "p" };
        first.Shapes.Add(new("start", new(-12.75, 0, 40, 40)) { Label = new(-23, 41, 90, 22) });
        first.Shapes.Add(new("end", new(210.125, 7.25, 40, 40)));
        first.Shapes.Add(new("sub", new(50, 80, 250, 80)) { Expanded = true, Horizontal = false, MarkerVisible = true });
        second.Shapes.Add(new("sub", new(0, 0, 90, 80)) { Expanded = false, Horizontal = true, MarkerVisible = false });
        first.Edges.Add(new("move", [new(27.25, 20), new(95, 20), new(95, 27.25), new(210.125, 27.25)])
        {
            Label = new(65.1, 31, 60, 24)
        });
        var model = Document(process).Model;
        model.Messages.Add(new() { Id = "sub_shape" });
        model.Messages.Add(new() { Id = "view_plane" });
        model.Messages.Add(new() { Id = "move_edge" });

        var copy = RoundTrip(new(model, [first, second]), out var xml);
        Assert.Equal(2, xml.Descendants(Diagram + "BPMNPlane").Count());
        Assert.Equal(4, xml.Descendants(Diagram + "BPMNShape").Count());
        Assert.Equal(2, copy.Diagrams.Count);
        Assert.Equal(first.Id, copy.Diagrams[0].Id);
        Assert.Equal(first.Name, copy.Diagrams[0].Name);
        Assert.Equal(first.Root, copy.Diagrams[0].Root);
        Assert.Equal(first.Shapes, copy.Diagrams[0].Shapes);
        Assert.Equal(second.Shapes, copy.Diagrams[1].Shapes);
        var edge = Assert.Single(copy.Diagrams[0].Edges);
        Assert.Equal(first.Edges[0].Label, edge.Label);
        Assert.Equal(first.Edges[0].Points, edge.Points);
        var ids = xml.Descendants().Attributes("id").Select(a => a.Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }
}
