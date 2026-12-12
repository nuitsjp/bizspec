using BizSpec.Yaml.Loading;
using BizSpec.Document;
using BizSpec.Core.Validation;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BizSpec.Tests;

public sealed class StateLabelPlacementTests
{
    [Fact]
    public void BizspecCliTransitionLabelsDoNotOverlapScreensOrEachOther()
    {
        var root = FindRepoRoot();
        var result = YamlModelValidator.LoadAndValidate(Path.Combine(root, "spec"), loadImages: false);
        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Diagnostics));

        var system = result.Model!.Systems.Single(s => s.Id == "bizspec-cli");
        var ui = system.UserInterfaces.Single(u => u.Id == "bizspec-cli");
        var renderCases = new List<(string Name, IReadOnlySet<string>? Scope, string? Entry)>
        {
            ("overview", null, null),
        };

        foreach (var useCase in system.SystemUseCases.Where(s => s.Kind == "user" && s.Ui == ui.Id))
        {
            renderCases.Add((
                useCase.Id,
                useCase.Scope.ToHashSet(StringComparer.Ordinal),
                useCase.Entry));
        }

        var renderer = new StateMachineSvgRenderer();
        foreach (var renderCase in renderCases)
        {
            AssertNoOverlaps(
                renderCase.Name,
                renderer.Render(ui, renderCase.Scope, renderCase.Entry));
        }
    }

    private static void AssertNoOverlaps(string renderName, string svg)
    {
        var screenRects = Rectangles(svg, "fb");
        var labelRects = PillRectangles(svg);
        var labelTexts = Regex.Matches(
                svg,
                "<g class=\"pill\"[^>]*>.*?<text[^>]*>(?<t>.*?)</text>",
                RegexOptions.Singleline | RegexOptions.CultureInvariant)
            .Select(m => m.Groups["t"].Value)
            .ToArray();

        Assert.NotEmpty(screenRects);
        Assert.NotEmpty(labelRects);
        Assert.Equal(labelRects.Count, labelTexts.Length);

        for (var i = 0; i < labelRects.Count; i++)
        {
            var labelRect = labelRects[i];
            foreach (var boxRect in screenRects)
            {
                Assert.False(
                    Overlaps(labelRect, boxRect),
                    $"{renderName}: transition label {i} overlaps a screen.");
            }

            for (var j = 0; j < i; j++)
            {
                Assert.False(
                    Overlaps(labelRect, labelRects[j]),
                    $"{renderName}: transition labels {i} '{labelTexts[i]}' and {j} '{labelTexts[j]}' overlap. {labelRect} / {labelRects[j]}");
            }
        }
    }

    private static List<Rect> Rectangles(string svg, string cssClass)
    {
        var matches = Regex.Matches(
            svg,
            $"<rect class=\"{Regex.Escape(cssClass)}\" x=\"(?<x>-?[0-9.]+)\" y=\"(?<y>-?[0-9.]+)\" width=\"(?<w>[0-9.]+)\" height=\"(?<h>[0-9.]+)\"",
            RegexOptions.CultureInvariant);
        return matches.Select(ToRect).ToList();
    }

    private static List<Rect> PillRectangles(string svg)
    {
        var matches = Regex.Matches(
            svg,
            "<g class=\"pill\"[^>]*><rect x=\"(?<x>-?[0-9.]+)\" y=\"(?<y>-?[0-9.]+)\" width=\"(?<w>[0-9.]+)\" height=\"(?<h>[0-9.]+)\"",
            RegexOptions.CultureInvariant);
        return matches.Select(ToRect).ToList();
    }

    private static Rect ToRect(Match match) => new(
        Parse(match, "x"), Parse(match, "y"),
        Parse(match, "x") + Parse(match, "w"), Parse(match, "y") + Parse(match, "h"));

    private static double Parse(Match match, string group) =>
        double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static bool Overlaps(Rect left, Rect right) =>
        left.X1 < right.X2 && right.X1 < left.X2 && left.Y1 < right.Y2 && right.Y1 < left.Y2;

    private readonly record struct Rect(double X1, double Y1, double X2, double Y2);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "bizspec.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root was not found.");
    }
}
