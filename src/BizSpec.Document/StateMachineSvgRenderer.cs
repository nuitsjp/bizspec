using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

/// <summary>Document-domain adapter for the UML state-machine renderer.</summary>
public sealed partial class StateMachineSvgRenderer
{
    private readonly UmlStateMachineRenderer _renderer = new(
        "サイドメニューから直接開ける画面", name => $"{name} の画面仕様を開く");

    public string Render(
        UserInterface ui,
        IReadOnlySet<string>? scopeTransitions = null,
        string? entryTransitionId = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null)
    {
        var diagram = UmlMapper.ToStateMachine(ui);
        return _renderer.Render(diagram, scopeTransitions, entryTransitionId, coveredTransitions,
            highlightTransitions, markerSuffix);
    }

    internal PreparedLayout Prepare(UserInterface ui, bool isScoped, string? entryTransitionId = null)
    {
        var diagram = UmlMapper.ToStateMachine(ui);
        return new PreparedLayout
        {
            Ui = ui,
            Diagram = diagram,
            IsScoped = isScoped,
            EntryTransitionId = entryTransitionId,
            Prepared = _renderer.Prepare(diagram, isScoped, entryTransitionId),
        };
    }

    internal string RenderPrepared(
        PreparedLayout layout,
        IReadOnlySet<string>? scopeTransitions = null,
        IReadOnlySet<string>? coveredTransitions = null,
        IReadOnlySet<string>? highlightTransitions = null,
        string? markerSuffix = null,
        bool useSharedMarkers = false,
        string? screenRoutePrefix = null)
    {
        return _renderer.Render(layout.Prepared,
            scopeTransitions,
            coveredTransitions,
            highlightTransitions,
            markerSuffix,
            useSharedMarkers,
            screenRoutePrefix);
    }
}
