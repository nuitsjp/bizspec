using BizSpec.Yaml.Loading;
using System.Globalization;
using System.Xml.Linq;
using BizSpec.Document;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class ClassDiagramLabelTests
{
    [Fact]
    public void RepresentativeModels_HaveNoLabelOverlapWithClassFrames()
    {
        var root = FindRepositoryRoot();
        var models = new[]
        {
            (Name: "self", Directory: Path.Combine(root, "spec")),
            (Name: "order-management", Directory: Path.Combine(root, "examples", "order-management")),
        };

        var checkedViews = 0;
        foreach (var modelCase in models)
        {
            var validation = YamlModelValidator.LoadAndValidate(modelCase.Directory);
            Assert.True(validation.IsValid, $"{modelCase.Name}: {string.Join(Environment.NewLine, validation.Errors)}");
            var model = validation.Model!;
            var renderer = new ClassDiagramSvgRenderer();

            CheckView($"{modelCase.Name}:all", renderer.Render(model));
            checkedViews++;

            foreach (var group in ClassDiagramSvgRenderer.GetOrderedGroups(model))
            {
                CheckView($"{modelCase.Name}:group:{group}", renderer.Render(model, groupFilter: group));
                checkedViews++;
            }

            foreach (var obj in model.Objects)
            {
                CheckView($"{modelCase.Name}:object:{obj.Id}", renderer.Render(model, focusObjectId: obj.Id));
                checkedViews++;
            }
        }

        Assert.True(checkedViews > 0);
    }

    private static void CheckView(string viewName, string svg)
    {
        var document = XElement.Parse(svg);
        var classRects = document
            .Descendants("rect")
            .Where(element => string.Equals(element.Attribute("class")?.Value, "cd-rect", StringComparison.Ordinal))
            .Select(ReadRect)
            .ToList();
        Assert.NotEmpty(classRects);

        var labelRects = document
            .Descendants("g")
            .Where(element => string.Equals(element.Attribute("class")?.Value, "pill", StringComparison.Ordinal))
            .Select(element =>
            (
                Text: element.Element("text")?.Value ?? "",
                Rect: ReadRect(element.Element("rect")!)
            ))
            .ToList();

        var overlaps =
            from label in labelRects
            from box in classRects
            let width = Math.Min(label.Rect.X2, box.X2) - Math.Max(label.Rect.X1, box.X1)
            let height = Math.Min(label.Rect.Y2, box.Y2) - Math.Max(label.Rect.Y1, box.Y1)
            where width >= 2.5 && height >= 2.5
            select $"{label.Text} ({width:0.##}x{height:0.##})";

        var failures = overlaps.ToList();
        Assert.True(failures.Count == 0, $"{viewName}: class-frame label overlap: {string.Join(", ", failures)}");
    }

    private static (double X1, double Y1, double X2, double Y2) ReadRect(XElement element)
    {
        static double Number(XElement source, string name) =>
            double.Parse(source.Attribute(name)!.Value, CultureInfo.InvariantCulture);

        var x = Number(element, "x");
        var y = Number(element, "y");
        return (x, y, x + Number(element, "width"), y + Number(element, "height"));
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "spec", "bizspec.yaml"))) return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
