using System.Xml.Linq;
using BizSpec.Uml;

namespace BizSpec.Uml.Tests;

public sealed class ClassRendererTests
{
    [Fact]
    public void FocusIncludesBothDirectionsAndRelationsAmongImmediateNeighbors()
    {
        var diagram = new UmlClassDiagram("classes", "Focus")
        {
            Classes = [new("z", "Z"), new("m", "M"), new("b", "B"), new("a", "A")],
            Relationships =
            [
                new("out", UmlRelationshipKind.Dependency, "m", "z"),
                new("in", UmlRelationshipKind.Generalization, "a", "m"),
                new("neighbor", UmlRelationshipKind.Dependency, "z", "a"),
                new("distant", UmlRelationshipKind.Dependency, "z", "b"),
            ],
        };
        var options = new UmlClassRenderOptions { FocusClassId = "m", IncludeLayoutHandles = true };
        var renderer = new UmlClassRenderer();

        var layout = renderer.Layout(diagram, options);
        var svg = XElement.Parse(renderer.Render(diagram, options));

        Assert.Equal(["m", "a", "z"], svg.Descendants("g").Attributes("data-node-id").Select(a => a.Value));
        Assert.Equal(["in", "neighbor", "out"], layout.Edges.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void HiddenEdgeStillReservesItsSlotAmongOppositeAndParallelEdges()
    {
        var diagram = new UmlClassDiagram("classes", "Parallel")
        {
            Classes = [new("a", "A"), new("b", "B")],
            Relationships =
            [
                new("first", UmlRelationshipKind.Dependency, "a", "b") { Name = "hide" },
                new("second", UmlRelationshipKind.Dependency, "b", "a") { Name = "hide" },
                new("third", UmlRelationshipKind.Dependency, "a", "b") { Name = "hide" },
            ],
        };
        var hints = new UmlClassViewLayout();
        hints.Edges.Add(new() { From = "a", To = "b", Label = "hide", Hide = true });
        var renderer = new UmlClassRenderer();
        var all = renderer.Layout(diagram);
        var filtered = renderer.Layout(diagram, new() { Layout = hints });

        Assert.DoesNotContain("first", filtered.Edges.Keys);
        Assert.Equal(all.Edges["second"], filtered.Edges["second"]);
        Assert.Equal(all.Edges["third"], filtered.Edges["third"]);
    }

    [Fact]
    public void RendererAndLayoutCoverClassesPackagesAndAllRelationshipKinds()
    {
        var diagram = CreateDiagram();
        var renderer = new UmlClassRenderer();

        var svg = renderer.Render(diagram);
        var layout = renderer.Layout(diagram);

        _ = XElement.Parse(svg);
        Assert.Contains("cd-rect", svg);
        Assert.Contains("cd-inh", svg);
        Assert.Contains("stroke-dasharray=\"5 3\"", svg);
        Assert.Contains("&lt;account&gt;", svg);
        Assert.Contains("class:account", layout.Shapes.Keys);
        Assert.Contains("package:domain", layout.Shapes.Keys);
        Assert.Equal(diagram.Relationships.Count, layout.Edges.Count);
    }

    [Fact]
    public void RendererReusesUmlLayoutCoordinatesAndManualHints()
    {
        var diagram = CreateDiagram();
        var renderer = new UmlClassRenderer();
        var first = renderer.Layout(diagram);
        var options = new UmlClassRenderOptions
        {
            Coordinates = first,
            IncludeLayoutHandles = true,
        };

        var svg = renderer.Render(diagram, options);
        Assert.Contains("data-node-id=\"class:account\"", svg);
        Assert.Contains("viewBox=\"", svg);
    }

    [Fact]
    public void HiddenRelationshipRemainsSemanticButHasNoLayoutRoute()
    {
        var diagram = CreateDiagram();
        var groupedViewHints = new UmlClassViewLayout();
        groupedViewHints.Edges.Add(new UmlClassEdgeLayout
        {
            From = "class:account",
            To = "class:contract",
            Label = "uses",
            Hide = true,
        });

        var layout = new UmlClassRenderer().Layout(diagram, new UmlClassRenderOptions
        {
            Layout = groupedViewHints,
        });

        Assert.Equal(diagram.Relationships.Count - 1, layout.Edges.Count);
        Assert.DoesNotContain("rel:dependency", layout.Edges.Keys);
        Assert.Contains("rel:generalization", layout.Edges.Keys);
        Assert.Contains(diagram.Relationships, relationship => relationship.Id == "rel:dependency");
    }

    [Fact]
    public void ImportedCoordinatesOnlyRenderIncludedRelationshipRoutes()
    {
        var diagram = CreateDiagram();
        var calculated = new UmlClassRenderer().Layout(diagram);
        var coordinates = new UmlLayout();
        coordinates.Edges["rel:dependency"] = calculated.Edges["rel:dependency"];

        var layout = new UmlClassRenderer().Layout(diagram, new UmlClassRenderOptions
        {
            Coordinates = coordinates,
        });

        Assert.Single(layout.Edges);
        Assert.Contains("rel:dependency", layout.Edges.Keys);
    }

    [Fact]
    public void SelfAssociationUsesTargetEndMultiplicityWhenBothEndsHaveSameType()
    {
        var classifier = new UmlClass("class:self", "Self");
        var relationship = new UmlClassRelationship("rel:self", UmlRelationshipKind.Association, classifier.Id, classifier.Id)
        {
            Name = "references",
            Ends =
            [
                new UmlAssociationEnd("parent", classifier.Id) { Multiplicity = "0..1" },
                new UmlAssociationEnd("child", classifier.Id) { Multiplicity = "1", IsNavigable = false },
            ],
        };
        var diagram = new UmlClassDiagram("classes", "Self")
        {
            Classes = [classifier],
            Relationships = [relationship],
        };

        var svg = new UmlClassRenderer().Render(diagram);

        Assert.Contains("references (0..1)", svg);
        Assert.DoesNotContain("references (1)", svg);
        var xmi = UmlXmi.Write(new("Example", [UmlView.Create(diagram)]));
        var reloaded = Assert.Single(UmlXmi.Read(xmi).Diagrams);
        Assert.Contains("references (0..1)", UmlSvg.Render(reloaded));
    }

    [Fact]
    public void ClassDiagramLayoutAndRelationshipsSurviveXmiRoundTrip()
    {
        var diagram = CreateDiagram();
        var original = UmlView.Create(diagram);
        var xml = UmlXmi.Write(new UmlDocument("Sample", [original]));
        var roundTrip = UmlXmi.Read(xml);
        var view = Assert.Single(roundTrip.Diagrams);
        var result = Assert.IsType<UmlClassDiagram>(view.Diagram);

        Assert.Equal(diagram.Classes.Count, result.Classes.Count);
        Assert.Equal(diagram.Relationships.Count, result.Relationships.Count);
        Assert.Equal(original.Layout.Shapes.Keys.OrderBy(id => id), view.Layout.Shapes.Keys.OrderBy(id => id));
        Assert.All(diagram.Relationships, relation => Assert.Contains(relation.Id, view.Layout.Edges.Keys));
    }

    private static UmlClassDiagram CreateDiagram()
    {
        var account = new UmlClass("class:account", "<account>")
        {
            PackageId = "package:domain",
            Attributes = [new UmlAttribute("class:account:id", "id") { Type = "string" }],
        };
        var baseClass = new UmlClass("class:entity", "Entity")
        {
            PackageId = "package:domain",
            IsAbstract = true,
        };
        var contract = new UmlClass("class:contract", "Contract")
        {
            PackageId = "package:api",
            IsInterface = true,
        };
        var generalization = new UmlClassRelationship("rel:generalization", UmlRelationshipKind.Generalization, account.Id, baseClass.Id);
        var realization = new UmlClassRelationship("rel:realization", UmlRelationshipKind.Realization, account.Id, contract.Id);
        var dependency = new UmlClassRelationship("rel:dependency", UmlRelationshipKind.Dependency, account.Id, contract.Id)
        {
            Name = "uses",
        };
        var association = new UmlClassRelationship("rel:composition", UmlRelationshipKind.Association, baseClass.Id, account.Id)
        {
            Name = "owns",
            Ends =
            [
                new UmlAssociationEnd("rel:composition:source", baseClass.Id),
                new UmlAssociationEnd("rel:composition:target", account.Id)
                {
                    Aggregation = UmlAggregationKind.Composite,
                    Multiplicity = "0..*",
                },
            ],
        };
        return new UmlClassDiagram("classes", "Sample クラス図")
        {
            Packages =
            [
                new UmlPackage("package:domain", "Domain"),
                new UmlPackage("package:api", "API"),
            ],
            Classes = [account, baseClass, contract],
            Relationships = [generalization, realization, dependency, association],
        };
    }
}
