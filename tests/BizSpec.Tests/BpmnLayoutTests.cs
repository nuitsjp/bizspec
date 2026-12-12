using System.Xml.Linq;
using BizSpec.Core.Generation;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class BpmnLayoutTests : IDisposable
{
    private readonly string _root = ManualProcessTests.CreateReviewModel();
    private readonly ModelValidator _validator = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ValidationResult Load(string yaml)
    {
        Directory.CreateDirectory(Path.Combine(_root, "layouts"));
        File.WriteAllText(Path.Combine(_root, "layouts", "bpmn.yaml"), yaml);
        var result = _validator.LoadAndValidate(_root);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Diagnostics));
        return result;
    }

    [Fact]
    public void ParentAndManualProcessShareCoordinatesWithTheirHtmlAndHighlightedViews()
    {
        var automatic = _validator.LoadAndValidate(_root).Model!;
        var renderer = new BpmnSvgRenderer();
        var original = renderer.Render(automatic, automatic.BusinessUseCases[0]);
        var result = Load("""
            views:
              use-cases/paper-flow:
                nodes:
                  t-rev: { x: 1200, y: 700 }
                  e-ok: { x: 1800, y: 700 }
                gateways:
                  t-rev: { x: 1550, y: 760 }
                edges:
                  rev-ok:
                    points: [[1586, 778], [1700, 778], [1700, 712], [1798, 712]]
                    label_pos: [1630, 760]
              tasks/review-paper:
                nodes:
                  p-check: { x: 250, y: 48 }
                edges:
                  pt-ok: { label_pos: [650, 70] }
            """);
        Assert.Empty(result.Warnings);
        var model = result.Model!;
        Assert.Contains("layouts/bpmn.yaml", model.FileVersions.Keys);
        var parent = XElement.Parse(renderer.Render(model, model.BusinessUseCases[0], new HashSet<string> { "rev-ok" }));
        Assert.NotEqual(XElement.Parse(original).Attribute("viewBox")!.Value, parent.Attribute("viewBox")!.Value);
        Assert.Contains(parent.Descendants("rect"), r => (double?)r.Attribute("x") == 1200 && (double?)r.Attribute("y") == 700);
        Assert.StartsWith("1568,760 ", parent.Descendants("polygon").Single().Attribute("points")!.Value);
        var edge = parent.Descendants("path").Single(p => (string?)p.Attribute("data-tid") == "rev-ok");
        Assert.Contains("is-highlighted", edge.Attribute("class")!.Value);
        const string path = "M1586 778 L1700 778 L1700 712 L1798 712";
        Assert.Equal(path, edge.Attribute("d")!.Value);
        Assert.Contains(parent.Descendants("text"), t => t.Value == "承認済み" && (double?)t.Attribute("x") == 1630);

        var child = XElement.Parse(renderer.RenderManualProcess(model, model.Tasks.Single()));
        Assert.Contains(child.Descendants("rect"), r => (double?)r.Attribute("x") == 250 && (double?)r.Attribute("y") == 48);
        Assert.Contains(child.Descendants("text"), t => t.Value == "不備なし" && (double?)t.Attribute("x") == 650);
        var html = new SingleFileHtmlBuilder().BuildDocument(model, isDevMode: false);
        Assert.Contains(path, html);
        Assert.Contains("x=\"650\" y=\"74\" text-anchor=\"middle\">不備なし", html);
    }

    [Fact]
    public void MissingReferencesWarnWithoutInvalidatingTheBusinessModel()
    {
        var result = Load("""
            views:
              tasks/missing: {}
              use-cases/paper-flow:
                nodes: { unknown: { x: 100, y: 100 } }
                gateways: { s: { x: 200, y: 100 } }
                edges: { orphan: { points: [[100, 100], [200, 100]] } }
            """);
        Assert.Equal(4, result.Warnings.Count);
        foreach (var key in new[] { "tasks/missing", "nodes.unknown", "gateways.s", "edges.orphan" })
            Assert.Contains(result.Warnings, w => w.FilePath == "layouts/bpmn.yaml" && w.Element.EndsWith(key, StringComparison.Ordinal));
    }
}
