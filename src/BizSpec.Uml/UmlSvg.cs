namespace BizSpec.Uml;

public static class UmlSvg
{
    private static readonly Lazy<string> Styles = new(() =>
    {
        using var stream = typeof(UmlSvg).Assembly.GetManifestResourceStream("BizSpec.Uml.Diagram.css")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    });

    public static string Render(UmlView view)
    {
        UmlValidator.RequireValid(view.Diagram);
        UmlGeometry.Check(view);
        var svg = view.Diagram switch
        {
            UmlUseCaseDiagram diagram => new UmlUseCaseRenderer().Render(diagram, layout: view.Layout),
            UmlClassDiagram diagram => new UmlClassRenderer().Render(diagram, new() { Coordinates = view.Layout }),
            UmlActivity diagram => new UmlActivityRenderer().Render(diagram, view.Layout),
            UmlStateMachine diagram => new UmlStateMachineRenderer().Render(diagram, view.Layout),
            _ => throw new NotSupportedException(view.Diagram.GetType().Name)
        };
        return Standalone(svg);
    }

    internal static string Standalone(string svg)
    {
        var start = svg.IndexOf('>');
        var style = "<style>svg{font-family:system-ui,sans-serif;--accent:#0f766e;--accent-soft:#f0fdfa}\n" + Styles.Value + "</style>";
        return svg.Insert(start + 1, style).Insert(4, " xmlns=\"http://www.w3.org/2000/svg\"");
    }

    internal static UmlBounds ViewBox(UmlLayout layout)
    {
        double left = 0, top = 0, right = 0, bottom = 0;
        void Include(double x, double y)
        {
            left = Math.Min(left, x - 16);
            top = Math.Min(top, y - 16);
            right = Math.Max(right, x + 16);
            bottom = Math.Max(bottom, y + 16);
        }

        foreach (var rect in layout.Shapes.Values.Concat(layout.Labels.Values))
        {
            Include(rect.X, rect.Y);
            Include(rect.Right, rect.Bottom);
        }
        foreach (var points in layout.Edges.Values)
            foreach (var point in points) Include(point.X, point.Y);
        return right > left && bottom > top ? new(left, top, right - left, bottom - top) : new(0, 0, 360, 120);
    }

    internal static string Bounds(UmlBounds b) =>
        $"{SvgHelper.F(b.X)} {SvgHelper.F(b.Y)} {SvgHelper.F(b.Width)} {SvgHelper.F(b.Height)}";
}
