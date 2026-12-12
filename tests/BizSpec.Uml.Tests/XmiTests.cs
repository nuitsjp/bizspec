using System.Text;
using System.Xml;
using System.Xml.Linq;
using BizSpec.Uml;
using uml4net.xmi;

namespace BizSpec.Uml.Tests;

public sealed class XmiTests
{
    private static string Export() => UmlXmi.Write(new("Shop", [UmlView.Create(UseCaseTests.Example())]));

    [Fact]
    public void UseCaseXmiIsReadableByAnIndependentImplementation()
    {
        var xml = Export();
        using var scope = XmiReaderBuilder.Create()
            .WithLogger(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
            .UsingSettings(options =>
            {
                options.UseStrictReading = true;
                options.ThrowOnUnresolvedReferences = true;
            });
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var model = scope.Build().Read(stream, "shop.xmi");
        Assert.Single(model.DocumentRootElements);
        var root = Assert.Single(model.Packages);
        Assert.Equal("Shop", root.Name);
        var package = Assert.Single(root.PackagedElement.OfType<uml4net.Packages.IPackage>());
        Assert.Equal("Shop & customers", package.Name);
        var cases = package.PackagedElement.OfType<uml4net.UseCases.IUseCase>().ToDictionary(c => c.Name);
        Assert.Equal("Pay", Assert.Single(cases["Buy"].Include).Addition.Name);
        var extension = Assert.Single(cases["Apply <special> offer"].Extend);
        Assert.Equal("Buy", extension.ExtendedCase.Name);
        Assert.Equal("Discount", Assert.Single(extension.ExtensionLocation).Name);
        var association = Assert.Single(package.PackagedElement.OfType<uml4net.StructuredClassifiers.IAssociation>());
        Assert.Equal(["User", "Buy"], association.MemberEnd.Select(end => end.Type.Name));
    }

    [Fact]
    public void UseCaseModelAndNotationSurviveRoundTrip()
    {
        var xml = Export();
        var original = UmlView.Create(UseCaseTests.Example());
        var document = UmlXmi.Read(xml);
        var view = Assert.Single(document.Diagrams);
        var model = Assert.IsType<UmlUseCaseDiagram>(view.Diagram);
        Assert.Equal("case diagram", model.Id);
        Assert.Equal("Shop & services", model.Subject?.Name);
        var extension = Assert.Single(model.Relationships, r => r.Kind == UmlUseCaseLinkKind.Extend);
        Assert.Equal("amount < 100 & eligible", extension.Condition);
        Assert.Equal("discount", Assert.Single(extension.ExtensionLocations));
        Assert.Equal(original.Layout.Shapes, view.Layout.Shapes);
        foreach (var (id, points) in original.Layout.Edges) Assert.Equal(points, view.Layout.Edges[id]);
        Assert.Equal(original.Layout.Labels, view.Layout.Labels);
        Assert.Equal(xml, UmlXmi.Write(document));
    }

    [Fact]
    public void ReadsExternalSemanticModelWithDifferentNamespacePrefixes()
    {
        var input = """
            <u:Model xmlns:u="http://www.omg.org/spec/UML/20161101" xmlns:x="http://www.omg.org/spec/XMI/20131001" x:id="m" name="Catalog">
              <packagedElement x:type="u:Actor" x:id="buyer" name="Buyer"/>
              <packagedElement x:type="u:UseCase" x:id="order" name="Order"/>
              <packagedElement x:type="u:Association" x:id="places" memberEnd="left right">
                <ownedEnd x:id="left" type="buyer" association="places"/>
                <ownedEnd x:id="right" type="order" association="places"/>
              </packagedElement>
            </u:Model>
            """;
        var view = Assert.Single(UmlXmi.Read(input).Diagrams);
        Assert.Equal(2, view.Layout.Shapes.Count);
        Assert.Equal(2, view.Layout.Edges["places"].Count);
        Assert.Contains("Buyer", UmlSvg.Render(view));
    }

    [Fact]
    public void InvalidOrIncompleteGeometryCannotChangeTheMeaningOfADiagram()
    {
        void Reject(Action<XElement> mutate)
        {
            var root = XElement.Parse(Export());
            mutate(root);
            Assert.Throws<InvalidDataException>(() => UmlXmi.Read(root.ToString()));
        }
        static XElement First(XElement root, string type) =>
            root.Descendants("ownedElement").First(e => (string?)e.Attribute(UmlXmi.Xmi + "type") == "umldi:" + type);

        Reject(root => First(root, "UMLShape").Remove());
        Reject(root => First(root, "UMLEdge").Remove());
        Reject(root => First(root, "UMLLabel").SetAttributeValue("modelElement", "e1_user"));
        Reject(root =>
        {
            var edge = First(root, "UMLEdge");
            edge.SetAttributeValue("target", edge.Attribute("source")!.Value);
        });
        Reject(root => root.Descendants("bounds").First().SetAttributeValue("width", "-1"));
        Reject(root => root.Descendants("ownedEnd").First().SetAttributeValue(UmlXmi.Xmi + "type", "uml:Class"));
        Reject(root => root.Descendants("bounds").First().SetAttributeValue(UmlXmi.Xmi + "type", "uml:Bounds"));
        Reject(root => root.Descendants("include").First().SetAttributeValue(UmlXmi.Xmi + "type", "uml:Extend"));
        var view = UmlView.Create(UseCaseTests.Example());
        view.Layout.Edges.Remove("use");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Write(new("Broken", [view])));
        Assert.Throws<InvalidDataException>(() => UmlSvg.Render(view));
    }

    [Fact]
    public void InvalidReferencesUnknownVersionsAndInvalidCoordinatesAreRejected()
    {
        var doc = XDocument.Parse(Export());
        var oldVersion = doc.ToString().Replace("UML/20161101", "UML/20131001");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(oldVersion));
        var extension = doc.Descendants("extend").Single();
        extension.SetAttributeValue("extendedCase", "absent");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(doc.ToString()));
        doc = XDocument.Parse(Export());
        doc.Descendants("waypoint").First().SetAttributeValue("x", "NaN");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(doc.ToString()));
        doc = XDocument.Parse(Export());
        doc.Descendants("packagedElement").Last().SetAttributeValue(UmlXmi.Xmi + "id", "model");
        Assert.Throws<InvalidDataException>(() => UmlXmi.Read(doc.ToString()));
        Assert.Throws<XmlException>(() => UmlXmi.Read("<!DOCTYPE Model [<!ENTITY a 'x'>]><Model/>"));
    }
}
