using System.Xml.Linq;
using BizSpec.Cli;
using BizSpec.Document;
using BizSpec.Uml;
using BizSpec.Yaml.Loading;

namespace BizSpec.Tests;

public sealed class UmlIntegrationTests
{
    private static string Repo(string name)
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "bizspec.slnx"))) return Path.Combine(current.FullName, name);
        throw new DirectoryNotFoundException();
    }

    [Theory]
    [InlineData("spec")]
    [InlineData("examples/order-management")]
    public void EveryUmlViewKeepsItsNodesRoutesAndLabelsWhenReopened(string folder)
    {
        var model = YamlModelValidator.LoadAndValidate(Repo(folder), loadImages: false).Model!;
        var document = UmlMapper.Export(model);
        Assert.Equal(2 + model.Systems.Count + model.UserInterfaces.Count + model.SystemUseCases.Count(s => s.Kind == "service"),
            document.Diagrams.Count);
        var xmi = UmlXmi.Write(document);
        Assert.Equal(xmi, UmlXmi.Write(UmlMapper.Export(model)));
        var root = XElement.Parse(xmi);
        var ids = root.DescendantsAndSelf().Attributes(UmlXmi.Xmi + "id").ToDictionary(a => a.Value, a => a.Parent!);
        foreach (var a in root.Descendants().Attributes().Where(a => a.Name.Namespace == XNamespace.None &&
                     a.Name.LocalName is "type" or "source" or "target" or "modelElement" or "memberEnd" or "association" or
                         "event" or "signal" or "subject" or "general" or "supplier" or "client" or "navigableOwnedEnd" or
                         "annotatedElement" or "constrainedElement"))
            foreach (var id in a.Value.Split(' ')) Assert.True(ids.ContainsKey(id), $"{a.Parent?.Name} references missing ID {id}");
        foreach (var edge in root.Descendants("ownedElement").Where(e => (string?)e.Attribute(UmlXmi.Xmi + "type") == "umldi:UMLEdge"))
        {
            Assert.NotNull(edge.Attribute("source"));
            Assert.NotNull(edge.Attribute("target"));
            Assert.True(edge.Elements("waypoint").Count() >= 2);
        }
        var reloaded = UmlXmi.Read(xmi);
        Assert.Equal(document.Name, reloaded.Name);
        Assert.Equal(document.Diagrams.Select(v => v.Diagram.Id), reloaded.Diagrams.Select(v => v.Diagram.Id));
        foreach (var (before, after) in document.Diagrams.Zip(reloaded.Diagrams))
        {
            Assert.IsType(before.Diagram.GetType(), after.Diagram);
            Assert.Empty(UmlValidator.Validate(after.Diagram));
            Assert.Equal(before.Layout.Shapes, after.Layout.Shapes);
            Assert.Equal(before.Layout.Labels, after.Layout.Labels);
            Assert.Equal(before.Layout.Edges.Count, after.Layout.Edges.Count);
            foreach (var (key, points) in before.Layout.Edges)
                Assert.Equal(points, after.Layout.Edges[key]);
            var svg = XElement.Parse(UmlSvg.Render(after));
            Assert.Equal("{http://www.w3.org/2000/svg}svg", svg.Name.ToString());
            Assert.NotNull(svg.Element(svg.Name.Namespace + "style"));
            Assert.DoesNotContain("data-nav=", svg.ToString());
        }
        Assert.Equal(xmi, UmlXmi.Write(reloaded));
    }

    [Fact]
    public void SourceDescriptionsSurviveAsUmlCommentsOnTheRightElements()
    {
        var model = YamlModelValidator.LoadAndValidate(Repo("examples/order-management"), loadImages: false).Model!;
        var xmi = UmlXmi.Write(UmlMapper.Export(model));
        var diagrams = UmlXmi.Read(xmi).Diagrams.ToDictionary(v => v.Diagram.Id, v => v.Diagram);
        var business = Assert.IsType<UmlUseCaseDiagram>(diagrams["business"]);
        var actor = model.Actors.First(a => a.Role.Length != 0);
        Assert.Equal(actor.Role, business.Actors.Single(a => a.Name == actor.Name).Description);
        var useCase = model.BusinessUseCases.First(b => b.Summary.Length != 0);
        Assert.Equal(useCase.Summary, business.UseCases.Single(b => b.Id == useCase.Id).Description);
        var source = model.Objects.First(o => o.Attributes.Any(a => !string.IsNullOrWhiteSpace(a.Description)));
        var attribute = source.Attributes.First(a => !string.IsNullOrWhiteSpace(a.Description));
        var classifier = Assert.IsType<UmlClassDiagram>(diagrams["classes"]).Classes.Single(c => c.Name == source.Name);
        Assert.Equal(source.Description, classifier.Description);
        Assert.Equal(attribute.Description, classifier.Attributes.Single(a => a.Name == attribute.Name).Description);
        var ui = Assert.IsType<UmlStateMachine>(diagrams["systems/order-sys/ui/order-portal"]);
        Assert.Equal(model.UserInterfaces.Single(u => u.Id == "order-portal").Description, ui.Description);
        var activity = Assert.IsType<UmlActivity>(diagrams["systems/order-sys/activities/credit-check"]);
        var service = model.SystemUseCases.Single(u => u.Id == "credit-check");
        Assert.Equal(service.Summary, activity.Description);
        Assert.Equal(service.Nodes.Single(n => n.Id == "load-info").Description,
            activity.Nodes.Single(n => n.Id == "load-info").Description);
    }

    [Fact]
    public void GuardedAlternativesShareOneSignalAndEachPathReachesItsOwnScreen()
    {
        var model = YamlModelValidator.LoadAndValidate(Repo("examples/order-management"), loadImages: false).Model!;
        var ui = model.UserInterfaces.Single(u => u.Id == "order-portal");
        var view = UmlView.Create(UmlMapper.ToStateMachine(ui));
        var xml = UmlXmi.Write(new("Order", [view]));
        var machine = Assert.IsType<UmlStateMachine>(Assert.Single(UmlXmi.Read(xml).Diagrams).Diagram);
        var region = Assert.Single(machine.Regions);
        var ok = Assert.Single(region.Transitions, t => t.Id == "tr-submit-ok");
        var invalid = Assert.Single(region.States.Single(s => s.Id == "order-form").InternalTransitions);
        Assert.Equal(Assert.Single(ok.Triggers), Assert.Single(invalid.Triggers));
        Assert.Equal("「登録」を押す", ok.EventText);
        Assert.Equal("入力不備なし", ok.Guard?.Expression);
        Assert.Equal("入力不備あり", invalid.Guard?.Expression);
        Assert.Equal("order-list", ok.TargetId);
        Assert.Equal("order-form", invalid.TargetId);
        Assert.DoesNotContain(invalid.Id, view.Layout.Edges.Keys);
        Assert.Equal(2, XElement.Parse(xml).Descendants("guard").Count());
        foreach (var t in region.Transitions)
        {
            var points = view.Layout.Edges[t.Id];
            var from = view.Layout.Shapes[t.SourceId];
            var to = view.Layout.Shapes[t.TargetId];
            Assert.InRange(points[0].Y, from.Y, from.Bottom);
            Assert.InRange(points[^1].Y, to.Y - 2, to.Bottom + 2);
            if (!view.Layout.Labels.TryGetValue(t.Id, out var label)) continue;
            Assert.Contains(points.Zip(points.Skip(1)), pair =>
                pair.First.Y == label.Cy && pair.Second.Y == label.Cy &&
                Math.Min(pair.First.X, pair.Second.X) <= label.X &&
                Math.Max(pair.First.X, pair.Second.X) >= label.Right);
        }
    }

    [Fact]
    public void CommonScreenOperationsKeepBothEntryStepsAndTheirScope()
    {
        var model = YamlModelValidator.LoadAndValidate(Repo("spec"), loadImages: false).Model!;
        var ui = model.UserInterfaces.Single(u => u.Id == "bizspec-cli-viewer");
        var view = UmlView.Create(UmlMapper.ToStateMachine(ui));
        var loaded = Assert.Single(UmlXmi.Read(UmlXmi.Write(new("UI", [view]))).Diagrams);
        var root = Assert.Single(Assert.IsType<UmlStateMachine>(loaded.Diagram).Regions);
        var owner = Assert.Single(root.States);
        var screens = Assert.Single(owner.Regions);
        CheckEntry(root, owner.Id);
        CheckEntry(screens, ui.InitialScreen);
        Assert.Equal(ui.Transitions.Count(t => t.From == "*" && t.To == "*"), owner.InternalTransitions.Count);
        Assert.Equal(ui.Transitions.Count(t => t.From == "*" && t.To != "*"),
            root.Transitions.Count(t => t.Kind == UmlTransitionKind.Local && t.SourceId == owner.Id));
        var local = Assert.Single(root.Transitions, t => t.Id == "tr-nav-overview");
        Assert.Contains(local.Id, loaded.Layout.Labels.Keys);
        var svg = XElement.Parse(UmlSvg.Render(loaded));
        Assert.Contains(svg.Descendants(svg.Name.Namespace + "text"), label => label.Value == local.EventText);

        void CheckEntry(UmlRegion region, string target)
        {
            var initial = Assert.Single(region.Pseudostates);
            Assert.Equal(UmlPseudostateKind.Initial, initial.Kind);
            var entry = Assert.Single(region.Transitions, t => t.SourceId == initial.Id);
            Assert.Equal(target, entry.TargetId);
            Assert.True(loaded.Layout.Shapes[initial.Id].Bottom < loaded.Layout.Shapes[target].Y);
            Assert.Empty(entry.Triggers);
        }
    }

    [Fact]
    public void ClassDiagramKeepsTheManualCoordinatesOfTheSelfModel()
    {
        var model = YamlModelValidator.LoadAndValidate(Repo("spec"), loadImages: false).Model!;
        var layout = model.ClassDiagramLayout!.Views["all"];
        var classes = Assert.Single(UmlMapper.Export(model).Diagrams, v => v.Diagram.Id == "classes");
        var reloaded = Assert.Single(UmlXmi.Read(UmlXmi.Write(new("Self", [classes]))).Diagrams);
        var relations = Assert.IsType<UmlClassDiagram>(reloaded.Diagram).Relationships;
        Assert.Equal(layout.Edges.Count(e => e.Hide), relations.Count(r => !reloaded.Layout.Edges.ContainsKey(r.Id)));
        Assert.Contains(relations, r => r.Kind == UmlRelationshipKind.Dependency && r.Name == "配置対象 (1)" && r.Ends.Count == 0);
        Assert.Contains("参照 (0..1)", XElement.Parse(UmlSvg.Render(reloaded)).Value);
        Assert.NotEmpty(layout.Nodes);
        foreach (var (key, box) in layout.Nodes)
        {
            var actual = classes.Layout.Shapes["class:" + key];
            Assert.Equal(box.X, actual.X, precision: 5);
            Assert.Equal(box.Y, actual.Y, precision: 5);
        }
    }

    [Fact]
    public void CommandLineSelectsADiagramAndProtectsSourceFiles()
    {
        var temp = Directory.CreateTempSubdirectory("bizspec-uml-");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            int Run(params string[] args) => CliApp.Run(args, output, error);
            var folder = Repo("examples/order-management");
            var file = Path.Combine(temp.FullName, "all.xmi");
            var svg = Path.Combine(temp.FullName, "classes.svg");
            Assert.Equal(0, Run("export-uml", folder, "-o", file));
            var initial = File.ReadAllText(file);
            Assert.Equal(8, UmlXmi.Read(initial).Diagrams.Count);
            Assert.Contains("systems/order-sys/ui/order-portal", output.ToString());
            Assert.Equal(2, Run("render-uml", file, "-o", svg));
            Assert.False(File.Exists(svg));
            Assert.Contains("classes", error.ToString());
            Assert.Equal(2, Run("render-uml", file, "--diagram=missing", "-o", svg));
            Assert.Equal(0, Run("render-uml", file, "--diagram", "classes", "-o", svg));
            Assert.Contains("受注", XElement.Load(svg).Value);
            Assert.Equal(1, Run("render-uml", file, "--diagram=classes", "--output=" + file));
            Assert.Equal(initial, File.ReadAllText(file));
            var single = Path.Combine(temp.FullName, "ui.xmi");
            Assert.Equal(0, Run("export-uml", folder, "--diagram=systems/order-sys/ui/order-portal", "-o", single));
            Assert.Equal(0, Run("render-uml", single, "-o", svg));
            Assert.Contains("受注", XElement.Load(svg).Value);
            var prior = File.ReadAllText(svg);
            File.WriteAllText(single, "<invalid/>");
            Assert.Equal(1, Run("render-uml", single, "-o", svg));
            Assert.Equal(prior, File.ReadAllText(svg));
            Assert.Equal(2, Run("export-uml", folder, "--diagram"));
            Assert.Equal(2, Run("render-uml", "--unknown"));
            Assert.Equal(0, Run("export-uml", "--help"));
            Assert.Equal(0, Run("render-uml", "--help"));
        }
        finally { TemporaryFolder.Delete(temp.FullName); }
    }
}
