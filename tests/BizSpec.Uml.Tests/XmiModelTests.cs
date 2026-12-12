using System.Text;
using System.Xml.Linq;
using uml4net.xmi;

namespace BizSpec.Uml.Tests;

public sealed class XmiModelTests
{
    private static UmlClassDiagram Classes() => new("types", "Types")
    {
        Classes =
        [
            new("job", "Job")
            {
                Attributes = [new("n", "number")
                {
                    Type = "String", Multiplicity = "0..1", IsReadOnly = true, IsStatic = true,
                    Visibility = UmlVisibility.Private, DefaultValue = "x < y & z"
                }],
                Operations = [new("assign", "assign")
                {
                    Parameters = [new("user", "user") { Type = "User", Direction = UmlParameterDirection.InOut }],
                    ReturnType = "Boolean", ReturnMultiplicity = "1", Visibility = UmlVisibility.Public
                }]
            },
            new("person", "User"),
            new("contract", "Runnable") { IsInterface = true }
        ],
        Relationships =
        [
            new("implements", UmlRelationshipKind.Realization, "job", "contract"),
            new("ownership", UmlRelationshipKind.Association, "person", "job")
            {
                Ends =
                [
                    new("owner", "person") { IsNavigable = false, Multiplicity = "1" },
                    new("jobs", "job") { Name = "jobs", Multiplicity = "0..*", Aggregation = UmlAggregationKind.Composite }
                ]
            }
        ]
    };

    private static UmlStateMachine Machine() => new("lifecycle", "Life cycle")
    {
        Regions =
        [
            new("root")
            {
                Pseudostates = [new("initial", UmlPseudostateKind.Initial)],
                States =
                [
                    new("open", "Open")
                    {
                        InternalTransitions = [new("refresh", "open", "open")
                        {
                            Kind = UmlTransitionKind.Internal, Triggers = [new("pulse", "tick", UmlEventKind.Signal)]
                        }]
                    },
                    new("closed", "Closed")
                ],
                FinalStates = [new("final")],
                Transitions =
                [
                    new("create", "initial", "open"),
                    new("close", "open", "closed")
                    {
                        Triggers = [new("pulse", "tick", UmlEventKind.Signal), new("time", "10:00", UmlEventKind.Time)],
                        Guard = new("guard", "items > 0"), Effect = new("effect", "notify()")
                    },
                    new("finish", "closed", "final")
                ]
            }
        ]
    };

    private static UmlActivity Activity() => new("work", "Assign")
    {
        Nodes =
        [
            new UmlInitialNode("start"),
            new UmlActionNode("take", "Take")
            {
                Outputs = [new("out", "job", "Job") { Multiplicity = "1" }],
                PartitionId = "worker", Constraints = [new("limit", "hours < 8", "policy")]
            },
            new UmlActionNode("process", "Process")
            {
                Inputs = [new("in", "job", "Job") { Multiplicity = "1" }], PartitionId = "worker"
            },
            new UmlActivityFinalNode("done")
        ],
        Edges =
        [
            new UmlControlFlow("begin", "start", "take"),
            new UmlObjectFlow("send", "take", "process", "accepted") { SourcePinId = "out", TargetPinId = "in" },
            new UmlControlFlow("end", "process", "done")
        ],
        Partitions = [new("worker", "Worker", ["take", "process"])],
        InterruptibleRegions = [new("interrupt", "Execution", ["take", "process"]) { InterruptingEdgeIds = ["end"] }]
    };

    private static UmlDocument Sample() => new("Scheduler",
        [UmlView.Create(UseCaseTests.Example()), UmlView.Create(Classes()), UmlView.Create(Machine()), UmlView.Create(Activity())]);

    [Fact]
    public void ModuleCanBeUsedWithoutAnyOtherBizSpecAssembly()
    {
        Assert.Equal("2.5.1", UmlVersion.Number);
        Assert.DoesNotContain(typeof(UmlXmi).Assembly.GetReferencedAssemblies(),
            name => name.Name!.StartsWith("BizSpec.", StringComparison.Ordinal));
    }

    [Fact]
    public void IndependentReaderResolvesClassifiersTriggersPartitionsAndPins()
    {
        var xml = UmlXmi.Write(Sample());
        using var scope = XmiReaderBuilder.Create()
            .WithLogger(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
            .UsingSettings(options =>
            {
                options.UseStrictReading = true;
                options.ThrowOnUnresolvedReferences = true;
            });
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var root = Assert.Single(scope.Build().Read(stream, "all.xmi").Packages);
        var elements = root.PackagedElement.OfType<uml4net.Packages.IPackage>().SelectMany(p => p.PackagedElement).ToArray();
        var job = Assert.Single(elements.OfType<uml4net.StructuredClassifiers.IClass>(), c => c.Name == "Job");
        Assert.Equal("String", Assert.Single(job.OwnedAttribute).Type.Name);
        Assert.Equal(["User", "Boolean"], Assert.Single(job.OwnedOperation).OwnedParameter.Select(p => p.Type.Name));
        var machine = Assert.Single(elements.OfType<uml4net.StateMachines.IStateMachine>());
        var close = Assert.Single(Assert.Single(machine.Region).Transition, t => t.Source.Name == "Open" && t.Target.Name == "Closed");
        Assert.Equal("Open", close.Source.Name);
        Assert.Equal("Closed", close.Target.Name);
        Assert.Equal(["tick", "10:00"], close.Trigger.Select(t => t.Event.Name));
        var condition = Assert.Single(Assert.Single(close.Guard).Specification);
        Assert.Equal("items > 0", Assert.Single(Assert.IsAssignableFrom<uml4net.Values.IOpaqueExpression>(condition).Body));
        Assert.Equal("notify()", Assert.Single(Assert.IsAssignableFrom<uml4net.CommonBehavior.IOpaqueBehavior>(Assert.Single(close.Effect)).Body));
        var activity = Assert.Single(elements.OfType<uml4net.Activities.IActivity>());
        var flow = Assert.Single(activity.Edge.OfType<uml4net.Activities.IObjectFlow>());
        Assert.IsAssignableFrom<uml4net.Actions.IOutputPin>(flow.Source);
        Assert.IsAssignableFrom<uml4net.Actions.IInputPin>(flow.Target);
        Assert.Equal(2, Assert.Single(activity.Group.OfType<uml4net.Activities.IActivityPartition>()).Node.Count);
    }

    [Fact]
    public void AllFourDiagramKindsPreserveUmlAndUmlDiOnRoundTrip()
    {
        var expected = UmlXmi.Write(Sample());
        var document = UmlXmi.Read(expected);
        Assert.Equal(4, document.Diagrams.Count);
        foreach (var view in document.Diagrams) Assert.Equal("svg", XElement.Parse(UmlSvg.Render(view)).Name.LocalName);
        var job = Assert.IsType<UmlClassDiagram>(document.Diagrams[1].Diagram).Classes.Single(c => c.Id == "job");
        Assert.Equal("x < y & z", Assert.Single(job.Attributes).DefaultValue);
        Assert.Equal(UmlParameterDirection.InOut, Assert.Single(Assert.Single(job.Operations).Parameters).Direction);
        var region = Assert.Single(Assert.IsType<UmlStateMachine>(document.Diagrams[2].Diagram).Regions);
        var close = Assert.Single(region.Transitions, t => t.Id == "close");
        Assert.Equal("items > 0", close.Guard?.Expression);
        Assert.Equal("notify()", close.Effect?.Body);
        Assert.Single(Assert.Single(region.States, s => s.Id == "open").InternalTransitions);
        var activity = Assert.IsType<UmlActivity>(document.Diagrams[3].Diagram);
        Assert.Equal("out", Assert.Single(activity.Edges.OfType<UmlObjectFlow>()).SourcePinId);
        Assert.Equal("end", Assert.Single(Assert.Single(activity.InterruptibleRegions).InterruptingEdgeIds));
        Assert.Equal("hours < 8", Assert.Single(activity.Nodes[1].Constraints).Expression);
        Assert.Equal(expected, UmlXmi.Write(document));
    }

    [Fact]
    public void ReferencesMustResolveBeforeLocalIdsAreDecoded()
    {
        var xml = UmlXmi.Write(new("Shared names", [UmlView.Create(Machine()), UmlView.Create(Machine() with { Id = "other" })]));
        Assert.Equal(2, UmlXmi.Read(xml).Diagrams.Count);

        var model = XElement.Parse(xml);
        model.Descendants("transition").First(t => (string?)t.Attribute("target") == "e1_open").SetAttributeValue("target", "e2_open");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(model.ToString()));
        model = XElement.Parse(xml);
        model.Descendants("ownedElement").First(s => (string?)s.Attribute("modelElement") == "e1_open")
            .SetAttributeValue("modelElement", "e2_open");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(model.ToString()));
        model = XElement.Parse(xml);
        model.Descendants("packagedElement").First(s => s.Attribute("signal") != null).SetAttributeValue("signal", "e1_open");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(model.ToString()));
        model = XElement.Parse(UmlXmi.Write(Sample()));
        model.Descendants("ownedRule").Single().SetAttributeValue("constrainedElement", "missing");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(model.ToString()));
    }

    [Fact]
    public void OrthogonalRegionsNeedBoundsForTheirSeparators()
    {
        var machine = new UmlStateMachine("machine", "Parallel")
        {
            Regions = [new("left") { States = [new("a", "A")] }, new("right") { States = [new("b", "B")] }]
        };
        var view = UmlView.Create(machine);
        Assert.True(view.Layout.Shapes.Remove("right"));
        Assert.Throws<InvalidDataException>(() => UmlSvg.Render(view));
        Assert.Throws<InvalidDataException>(() => UmlXmi.Write(new("Test", [view])));
    }

    [Fact]
    public void ScopedMemberNamesAndReverseAssociationEndsRoundTrip()
    {
        var diagram = Classes();
        var job = diagram.Classes[0];
        var user = diagram.Classes[1] with { Attributes = [new("n", "number") { Multiplicity = " 0 .. * " }] };
        var reversed = diagram.Relationships[1] with { Ends = diagram.Relationships[1].Ends.Reverse().ToArray() };
        diagram = diagram with
        {
            Classes = [job, user, diagram.Classes[2]],
            Relationships = [diagram.Relationships[0], reversed, new("knows", UmlRelationshipKind.Association, "person", "person")]
        };
        var xml = UmlXmi.Write(new("Types", [UmlView.Create(diagram)]));
        var ids = XElement.Parse(xml).DescendantsAndSelf().Attributes(UmlXmi.Xmi + "id").Select(a => a.Value).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        var document = UmlXmi.Read(xml);
        var view = Assert.Single(document.Diagrams);
        var model = Assert.IsType<UmlClassDiagram>(view.Diagram);
        Assert.Equal(2, model.Classes.Count(c => c.Attributes.Any(a => a.Id == "n")));
        Assert.Equal("0..*", Assert.Single(model.Classes.Single(c => c.Id == user.Id).Attributes).Multiplicity);
        var association = Assert.Single(model.Relationships, r => r.Id == "ownership");
        Assert.Equal(user.Id, association.SourceId);
        Assert.Equal(job.Id, association.TargetId);
        Assert.Contains("knows", view.Layout.Edges.Keys);
        var svg = UmlSvg.Render(view);
        Assert.Contains("text-decoration=\"underline\"", svg);
        Assert.Contains("{readOnly}", svg);
        Assert.Equal(xml, UmlXmi.Write(document));
    }

    [Fact]
    public void ReadsPackagesFromTheDiagramReferencesWithoutAnExporterHint()
    {
        var xmi = XElement.Parse(UmlXmi.Write(Sample()));
        var documentation = Assert.Single(xmi.Elements(UmlXmi.Xmi + "documentation"));
        Assert.Equal("UML 2.5.1", (string?)documentation.Attribute("shortDescription"));
        documentation.Remove();
        var views = UmlXmi.Read(xmi.ToString()).Diagrams;
        Assert.Equal(4, views.Count);
        Assert.Equal(3, Assert.IsType<UmlClassDiagram>(views[1].Diagram).Classes.Count);
        Assert.Equal(3, Assert.IsType<UmlUseCaseDiagram>(views[0].Diagram).UseCases.Count);
        foreach (var view in views) Assert.NotEmpty(UmlSvg.Render(view));
    }

    [Fact]
    public void ReadsMixedSemanticModelWithoutLosingEitherDiagram()
    {
        const string input = """
            <u:Model xmlns:u="http://www.omg.org/spec/UML/20161101" xmlns:x="http://www.omg.org/spec/XMI/20131001" x:id="catalog" name="Catalog">
              <packagedElement x:type="u:Actor" x:id="user" name="User"/>
              <packagedElement x:type="u:UseCase" x:id="pay" name="Pay"/>
              <packagedElement x:type="u:Class" x:id="receipt" name="Receipt"/>
              <packagedElement x:type="u:Class" x:id="line" name="Line"/>
              <packagedElement x:type="u:Association" x:id="buys">
                <ownedEnd x:id="a" type="user"/><ownedEnd x:id="b" type="pay"/>
              </packagedElement>
              <packagedElement x:type="u:Association" x:id="contains">
                <ownedEnd x:id="c" type="receipt"/><ownedEnd x:id="d" type="line"/>
              </packagedElement>
            </u:Model>
            """;
        var views = UmlXmi.Read(input).Diagrams;
        Assert.Equal(["catalog/use-cases", "catalog/classes"], views.Select(v => v.Diagram.Id));
        Assert.Equal("buys", Assert.Single(views[0].Layout.Edges.Keys));
        Assert.Equal("contains", Assert.Single(views[1].Layout.Edges.Keys));
    }
}
