using System.Xml.Linq;

namespace BizSpec.Uml.Tests;

public sealed class BehaviorConformanceTests
{
    [Fact]
    public void OrthogonalRegionsContainTheirOwnVerticesAndPreserveActions()
    {
        var machine = StateMachineTests.ParallelMachine();
        var view = UmlView.Create(machine);
        var boxes = view.Layout.Shapes;
        Assert.True(boxes["north"].Right <= boxes["south"].X);
        Assert.True(boxes["working"].Y > boxes["fork"].Bottom);
        Assert.True(boxes["working"].Bottom < boxes["join"].Y);
        foreach (var (region, state) in new[] { ("north", "check"), ("south", "reserve") })
        {
            Assert.InRange(boxes[state].X, boxes[region].X, boxes[region].Right - boxes[state].Width);
            Assert.InRange(boxes[state].Y, boxes[region].Y, boxes[region].Bottom - boxes[state].Height);
        }
        var xml = UmlXmi.Write(new("Example", [view]));
        var restored = Assert.Single(UmlXmi.Read(xml).Diagrams);
        var svg = UmlSvg.Render(restored);
        Assert.Contains("entry / start()", svg);
        Assert.Contains("do / run()", svg);
        Assert.Contains("exit / commit()", svg);
        Assert.Equal(8, restored.Layout.Edges.Count);
        Assert.Equal(xml, UmlXmi.Write(new("Example", [restored])));
    }

    [Fact]
    public void RejectsParallelBranchesInTheSameRegionAndGuardsOnForkAndJoin()
    {
        var machine = StateMachineTests.ParallelMachine();
        var outer = machine.Regions[0];
        var bad = outer.Transitions.Select(t => t.Id switch
        {
            "t5" => t with { TargetId = "check", Guard = new("bad", "x") },
            "t7" => t with { SourceId = "check", Triggers = [new("event", "received")] },
            _ => t
        }).ToArray();
        var errors = UmlValidator.Validate(machine with { Regions = [outer with { Transitions = bad }] });
        Assert.Equal(2, errors.Count(e => e.Code == "uml.pseudostate.regions"));
        Assert.Contains(errors, e => e.Code == "uml.transition.fork");
        Assert.Contains(errors, e => e.Code == "uml.transition.join");
    }

    [Fact]
    public void PreservesConnectionPointsHistoryAndTriggers()
    {
        var composite = new UmlState("active", "Active")
        {
            ConnectionPoints = [new("enter", UmlPseudostateKind.EntryPoint), new("leave", UmlPseudostateKind.ExitPoint)],
            Regions =
            [
                new("inner")
                {
                    States = [new("running", "Running")],
                    Pseudostates = [new("shallow", UmlPseudostateKind.ShallowHistory), new("deep", UmlPseudostateKind.DeepHistory)],
                    Transitions =
                    [
                        new("to-history", "enter", "deep") { Kind = UmlTransitionKind.Local },
                        new("resume", "deep", "running"),
                        new("pause", "running", "leave")
                        {
                            Triggers =
                            [
                                new("request", "stop", UmlEventKind.Call),
                                new("delay", "5 s", UmlEventKind.Time) { IsRelative = true },
                                new("cancel", "cancelled", UmlEventKind.Change),
                                new("other", "all", UmlEventKind.Any)
                            ]
                        }
                    ]
                }
            ]
        };
        var machine = new UmlStateMachine("life", "Life")
        {
            Regions =
            [
                new("root")
                {
                    States = [composite], Pseudostates = [new("initial", UmlPseudostateKind.Initial), new("stop", UmlPseudostateKind.Terminate)],
                    Transitions = [new("start", "initial", "enter"), new("finish", "leave", "stop")]
                }
            ]
        };
        var xml = UmlXmi.Write(new("Lifecycle", [UmlView.Create(machine)]));
        var document = UmlXmi.Read(xml);
        var view = Assert.Single(document.Diagrams);
        var state = Assert.IsType<UmlStateMachine>(view.Diagram).Regions[0].States[0];
        Assert.Equal(2, state.ConnectionPoints.Count);
        var pause = Assert.Single(state.Regions[0].Transitions, t => t.Id == "pause");
        Assert.Equal("stop, after (5 s), when (cancelled), all", pause.FormatLabel());
        Assert.Equal(view.Layout.Shapes["active"].X, view.Layout.Shapes["enter"].Cx);
        Assert.Equal(view.Layout.Shapes["active"].Right, view.Layout.Shapes["leave"].Cx);
        Assert.Contains("H*", XElement.Parse(UmlSvg.Render(view)).Value);
        Assert.Equal(xml, UmlXmi.Write(document));
    }

    [Fact]
    public void DiagnosticsIdentifyTheBrokenElementBeforeRendering()
    {
        var machine = new UmlStateMachine("faulty", "Faulty")
        {
            Regions =
            [
                new("root")
                {
                    States = [new("idle", "Idle")],
                    Pseudostates = [new("start", UmlPseudostateKind.Initial), new("again", UmlPseudostateKind.Initial)],
                    FinalStates = [new("end")],
                    Transitions =
                    [
                        new("one", "start", "idle", "start") { Guard = new("guard", "true") },
                        new("two", "end", "idle"),
                        new("three", "idle", "end") { Kind = UmlTransitionKind.Internal },
                        new("four", "idle", "idle") { Kind = UmlTransitionKind.Local }
                    ]
                }
            ]
        };
        var diagnostics = UmlValidator.Validate(machine);
        foreach (var id in new[] { "root", "one", "end", "three", "four" })
            Assert.Contains(diagnostics, d => d.ElementId == id);
        Assert.Throws<InvalidDataException>(() => UmlView.Create(machine));
    }
}
