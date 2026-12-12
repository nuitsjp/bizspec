using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using BizSpec.Uml;

namespace BizSpec.Document;

/// <summary>Maps BizSpec service use cases to the independent UML activity renderer.</summary>
public sealed class ActivitySvgRenderer
{
    private readonly UmlActivityRenderer _renderer = new();

    internal sealed class PreparedLayout
    {
        public required SystemUseCase Suc { get; init; }
        public required UmlActivity Diagram { get; init; }
        public required UmlLayout Layout { get; init; }
        public IReadOnlySet<string> CoveredTransitions { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    }

    public string Render(
        BizSpecModel model,
        SystemUseCase suc,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null)
    {
        var prepared = Prepare(model, suc);
        return RenderPrepared(prepared, highlightTransitions, markerSuffix, useSharedMarkers: false);
    }

    internal PreparedLayout Prepare(
        BizSpecModel model,
        SystemUseCase suc,
        IReadOnlySet<string>? coveredTransitions = null,
        ModelAnalysisContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(suc);
        var diagram = UmlMapper.ToActivity(model, suc);
        IReadOnlySet<string> covered = coveredTransitions ?? CoveredTransitions(suc, context);
        return new PreparedLayout
        {
            Suc = suc,
            Diagram = diagram,
            Layout = _renderer.Layout(diagram),
            CoveredTransitions = covered,
        };
    }

    internal string RenderPrepared(
        PreparedLayout layout,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return _renderer.Render(
            layout.Diagram,
            layout.Layout,
            highlightEdges: highlightTransitions,
            markerSuffix: markerSuffix,
            useSharedMarkers: useSharedMarkers,
            coveredEdges: layout.CoveredTransitions);
    }

    private static IReadOnlySet<string> CoveredTransitions(
        SystemUseCase suc,
        ModelAnalysisContext? context)
    {
        var graph = context?.GetServiceGraph(suc) ?? ServiceFlowGraph.Build(suc);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scenario in suc.Scenarios)
        {
            foreach (var transitionId in ScenarioFlowAnalyzer.AnalyzeService(graph, scenario).ExecutedTransitions)
                covered.Add(transitionId);
        }
        return covered;
    }
}
