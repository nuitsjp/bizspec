using System.Xml.Linq;
using BizSpec.Uml;

namespace BizSpec.Uml.Tests;

public sealed class UseCaseTests
{
    internal static UmlUseCaseDiagram Example() => new("case diagram", "Shop & customers",
        [new("user", "User", true), new("guest", "Guest")],
        [new("buy", "Buy") { ExtensionPoints = [new("discount", "Discount")] },
            new("pay", "Pay"), new("offer", "Apply <special> offer")],
        [new("actor-general", "guest", "user", UmlUseCaseLinkKind.Generalization),
            new("use", "user", "buy", UmlUseCaseLinkKind.Association),
            new("payment", "buy", "pay", UmlUseCaseLinkKind.Include),
            new("special", "offer", "buy", UmlUseCaseLinkKind.Extend)
            {
                ExtensionLocations = ["discount"], Condition = "amount < 100 & eligible"
            }])
    {
        Subject = new("shop", "Shop & services")
    };

    [Fact]
    public void StandaloneSvgIncludesBoundaryLocationsLinksAndArrowheads()
    {
        var diagram = Example();
        Assert.Empty(UmlValidator.Validate(diagram));
        var view = UmlView.Create(diagram);
        Assert.Equal(6, view.Layout.Shapes.Count);
        Assert.Equal(4, view.Layout.Edges.Count);
        var svg = UmlSvg.Render(view);
        Assert.Equal(svg, UmlSvg.Render(UmlView.Create(diagram)));
        var xml = XDocument.Parse(svg);
        XNamespace ns = "http://www.w3.org/2000/svg";
        Assert.NotNull(xml.Root!.Element(ns + "style"));
        Assert.Equal(3, xml.Descendants(ns + "ellipse").Count());
        Assert.Single(xml.Descendants(ns + "rect"));
        Assert.Contains("«include»", xml.Root.Value);
        Assert.Contains("«extend»", xml.Root.Value);
        Assert.Contains("Discount [amount < 100 & eligible]", xml.Root.Value);
        Assert.Equal(3, xml.Descendants(ns + "polyline").Count(e => e.Attribute("marker-end") != null));
        Assert.DoesNotContain("data-nav", svg);
        Assert.Contains("data-nav=\"#/buy\"", new UmlUseCaseRenderer().Render(diagram, id => "#/" + id));
    }

    [Fact]
    public void RejectsIncludeAndGeneralizationCycles()
    {
        var model = Example();
        var cyclic = model with
        {
            Relationships =
            [
                .. model.Relationships,
                new("back", "pay", "buy", UmlUseCaseLinkKind.Include),
                new("child", "user", "guest", UmlUseCaseLinkKind.Generalization)
            ]
        };
        Assert.Equal(2, UmlValidator.Validate(cyclic).Count(e => e.Code == "UC_CYCLE"));
        Assert.Throws<InvalidDataException>(() => UmlView.Create(cyclic));
    }

    [Theory]
    [InlineData("pay", "discount")]
    [InlineData("buy", "unknown")]
    [InlineData("buy", null)]
    public void ExtensionRequiresLocationOnTarget(string target, string? location)
    {
        var diagram = Example() with
        {
            Relationships = [new("x", "offer", target, UmlUseCaseLinkKind.Extend)
                { ExtensionLocations = location is null ? [] : [location] }]
        };
        Assert.Contains(UmlValidator.Validate(diagram), e => e.Code == "UC_EXTENSION_LOCATION");
    }

    [Fact]
    public void ChecksNamesIdentitiesAndEndpointTypesBeforeLayout()
    {
        var model = Example() with
        {
            Actors = [new("foo", " "), new("foo", "Guest")],
            Relationships = [
                new("non-binary", "buy", "offer", UmlUseCaseLinkKind.Association),
                new("invalid", "foo", "buy", UmlUseCaseLinkKind.Include),
                new("missing", "foo", "other", UmlUseCaseLinkKind.Generalization),
                new("condition", "buy", "pay", UmlUseCaseLinkKind.Include) { Condition = "x" }
            ]
        };
        var issues = UmlValidator.Validate(model);
        Assert.Single(issues, i => i.Code == "UC_ID");
        Assert.Single(issues, i => i.Code == "UC_NAME");
        Assert.Equal(3, issues.Count(i => i.Code == "UC_ENDPOINT"));
        Assert.Single(issues, i => i.Code == "UC_EXTENSION");
    }
}
