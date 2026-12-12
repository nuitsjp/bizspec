using BizSpec.Bpmn;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed class BpmnSvgRenderer
{
    internal sealed record PreparedLayout(BpmnRenderer? Renderer, string Title, IReadOnlyDictionary<string, string>? FlowNodes = null);

    public string Render(BizSpecModel model, BusinessUseCase buc, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null) =>
        RenderPrepared(Prepare(model, buc), highlightTransitions, markerSuffix);

    public string RenderManualProcess(BizSpecModel model, BusinessTask task, IReadOnlySet<string>? highlightTransitions = null, string? markerSuffix = null) =>
        RenderPrepared(PrepareManualProcess(model, task), highlightTransitions, markerSuffix);

    internal PreparedLayout PrepareManualProcess(BizSpecModel model, BusinessTask task,
        IReadOnlySet<string>? coveredTransitions = null, ModelAnalysisContext? context = null)
    {
        var title = $"{task.Name} の独立プロセス図（BPMN）";
        if (task.Process is null || task.Process.Nodes.Count == 0) return new(null, title);
        context ??= new(model);
        return Create(BpmnMapper.Manual(context, task, coveredTransitions ?? context.GetManualProcessCoverage(task).CoveredTransitions), title);
    }

    internal PreparedLayout Prepare(BizSpecModel model, BusinessUseCase buc,
        IReadOnlySet<string>? coveredTransitions = null, ModelAnalysisContext? context = null)
    {
        var title = $"{buc.Name} の業務フロー図（BPMN）";
        if (buc.Nodes.Count == 0) return new(null, title);
        context ??= new(model);
        var view = BpmnMapper.Business(context, buc, coveredTransitions ?? context.GetBusinessCoverage(buc).CoveredTransitions);
        return Create(view, title) with { FlowNodes = buc.Nodes.ToDictionary(n => n.Id, n => view.Node(n.Id), StringComparer.Ordinal) };
    }

    private static PreparedLayout Create(BpmnMapper.Projection view, string title) =>
        new(new BpmnRenderer(view.Model, view.Layout(), view.Links, view.Styles), title);

    internal string RenderPrepared(PreparedLayout layout, IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null, bool useSharedMarkers = false) =>
        layout.Renderer?.RenderInline(layout.Title, highlightTransitions, markerSuffix, useSharedMarkers)
        ?? $"<svg class=\"diagram-svg\" viewBox=\"0 0 360 120\" role=\"img\" aria-label=\"{SvgHelper.Esc(layout.Title)}\"><rect class=\"pl\" x=\"1\" y=\"1\" width=\"358\" height=\"118\"/><text class=\"fs\" x=\"180\" y=\"64\" text-anchor=\"middle\">節点が定義されていません</text></svg>";
}
