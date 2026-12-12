using System.Xml.Linq;

namespace BizSpec.Uml.Tests;

public sealed class StateMachineTests
{
    [Fact]
    public void LayoutExposesStableVertexAndTransitionGeometry()
    {
        var diagram = BasicDiagram();
        var layout = new UmlStateMachineRenderer().Layout(diagram);
        var region = Assert.Single(diagram.Regions);

        Assert.All(region.States, state => Assert.Contains(state.Id, layout.Shapes.Keys));
        Assert.All(region.Pseudostates, pseudo => Assert.Contains(pseudo.Id, layout.Shapes.Keys));
        Assert.All(region.FinalStates, final => Assert.Contains(final.Id, layout.Shapes.Keys));
        Assert.Contains("start-transition", layout.Edges.Keys);
        Assert.Contains("move", layout.Edges.Keys);
        Assert.Contains("finish", layout.Edges.Keys);
        Assert.DoesNotContain("self", layout.Edges.Keys);
        Assert.Contains("move", layout.Labels.Keys);
    }

    [Fact]
    public void RenderUsesTriggerGuardEffectAndFinalNotation()
    {
        var svg = new UmlStateMachineRenderer().Render(BasicDiagram());

        Assert.Contains("data-tid=\"move\"", svg);
        Assert.Contains("[ready]", svg);
        Assert.Contains("/ persist", svg);
        Assert.Contains("class=\"fk\"", svg);
    }

    [Fact]
    public void UmlSvgAcceptsLayoutWithFinalTransition()
    {
        var view = UmlView.Create(BasicDiagram());

        var svg = UmlSvg.Render(view);

        Assert.Contains("data-tid=\"finish\"", svg);
    }

    [Fact]
    public void ImportedCompositeStateUsesItsOwnNameAndSuppliedFrame()
    {
        var machine = new UmlStateMachine("lifecycle", "Life cycle")
        {
            Regions = [new("main")
            {
                States = [new("work", "In progress")
                {
                    Regions = [new("steps") { States = [new("assigned", "Assigned")] }]
                }]
            }]
        };
        var view = UmlView.Create(machine);
        view.Layout.Shapes["work"] = new(-15, -5, 1200, 480);
        var loaded = Assert.Single(UmlXmi.Read(UmlXmi.Write(new("Test", [view]))).Diagrams);
        var svg = XElement.Parse(UmlSvg.Render(loaded));
        var frame = Assert.Single(svg.Descendants(), e => (string?)e.Attribute("class") == "stm-comp");
        Assert.Equal(-15, (double)frame.Attribute("x")!);
        Assert.Equal(-5, (double)frame.Attribute("y")!);
        Assert.Equal(1200, (double)frame.Attribute("width")!);
        Assert.Equal(480, (double)frame.Attribute("height")!);
        Assert.Equal("In progress", Assert.Single(svg.Descendants(), e => (string?)e.Attribute("class") == "stm-comp-title").Value);
    }

    [Fact]
    public void SelfTransitionIsExternalButInternalTransitionHasNoRoute()
    {
        var self = Assert.Single(BasicDiagram().Regions[0].States[0].InternalTransitions);

        Assert.Equal(UmlTransitionKind.Internal, self.Kind);
        Assert.True(self.IsSelf);
        Assert.Empty(self.Triggers);
    }

    [Fact]
    public void RenderUsesDistinctSynchronizationAndDecisionSymbols()
    {
        var diagram = ParallelMachine();
        Assert.Empty(UmlValidator.Validate(diagram));
        var svg = new UmlStateMachineRenderer().Render(diagram);

        Assert.Contains("<rect class=\"fk\"", svg);
        Assert.Contains("<circle class=\"fk\"", svg);
        Assert.Contains("data-element-id=\"junction\"", svg);
        Assert.Contains("<polygon class=\"fb\"", svg);
        Assert.Contains("stroke-dasharray=\"7 5\"", svg);
    }

    [Fact]
    public void ValidatorReportsDuplicateIdsAndUnknownEndpoints()
    {
        var diagram = new UmlStateMachine("state:invalid", "Invalid")
        {
            Regions =
            [
                new UmlRegion("r")
                {
                    States = [new UmlState("same", "A"), new UmlState("same", "B")],
                    Transitions = [new UmlTransition("bad", "same", "missing")],
                },
            ],
        };

        var diagnostics = UmlValidator.Validate(diagram);

        Assert.Contains(diagnostics, d => d.ElementId == "same");
        Assert.Contains(diagnostics, d => d.ElementId == "bad");
    }

    internal static UmlStateMachine ParallelMachine() => new("parallel", "Processing")
    {
        Regions =
        [
            new("main")
            {
                States =
                [
                    new("working", "Working")
                    {
                        Entry = new("begin", "start()"),
                        DoActivity = new("do", "run()"),
                        Exit = new("stop", "commit()"),
                        Regions =
                        [
                            new("north", "Credit") { States = [new("check", "Check")] },
                            new("south", "Stock") { States = [new("reserve", "Reserve")] }
                        ]
                    }
                ],
                Pseudostates =
                [
                    new("start", UmlPseudostateKind.Initial),
                    new("junction", UmlPseudostateKind.Junction),
                    new("choice", UmlPseudostateKind.Choice),
                    new("fork", UmlPseudostateKind.Fork),
                    new("join", UmlPseudostateKind.Join)
                ],
                FinalStates = [new("complete")],
                Transitions =
                [
                    new("t1", "start", "junction"), new("t2", "junction", "choice"),
                    new("t3", "choice", "fork") { Guard = new("allowed", "approved") },
                    new("t4", "fork", "check"), new("t5", "fork", "reserve"),
                    new("t6", "check", "join"), new("t7", "reserve", "join"),
                    new("t8", "join", "complete")
                ]
            }
        ]
    };

    private static UmlStateMachine BasicDiagram()
    {
        var initial = new UmlPseudostate("start", UmlPseudostateKind.Initial);
        var idle = new UmlState("idle", "Idle")
        {
            InternalTransitions =
            [
                new UmlTransition("self", "idle", "idle")
                {
                    Kind = UmlTransitionKind.Internal,
                },
            ],
        };
        return new UmlStateMachine("state:basic", "Basic")
        {
            Regions =
            [
                new UmlRegion("region")
                {
                    States = [idle, new UmlState("done", "Done")],
                    Pseudostates = [initial],
                    FinalStates = [new UmlFinalState("final")],
                    Transitions =
                    [
                        new UmlTransition("start-transition", "start", "idle"),
                        new UmlTransition("move", "idle", "done")
                        {
                            Triggers = [new UmlEvent("move-event", "Move", UmlEventKind.Signal)],
                            Guard = new UmlGuard("move-guard", "ready"),
                            Effect = new UmlEffect("move-effect", "persist"),
                        },
                        new UmlTransition("finish", "done", "final"),
                    ],
                },
            ],
        };
    }
}
