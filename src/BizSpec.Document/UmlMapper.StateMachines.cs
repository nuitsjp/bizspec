using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

/// <summary>Maps document-domain models to semantic UML models.</summary>
public static partial class UmlMapper
{
    public static UmlStateMachine ToStateMachine(UserInterface ui)
    {
        ArgumentNullException.ThrowIfNull(ui);

        var ownerId = $"{ui.Id}:owner";
        var initialId = $"{ui.Id}:initial";
        var initial = new UmlPseudostate(initialId, UmlPseudostateKind.Initial);
        var initialTransition = new UmlTransition($"{ui.Id}:initial-transition", initialId, ui.InitialScreen);
        var internalTransitions = ui.Transitions.Where(t => t.From == t.To && t.From != "*")
            .ToLookup(t => t.From, t => ToTransition(t, t.From, t.To, UmlTransitionKind.Internal), StringComparer.Ordinal);
        var screenStates = ui.Screens.Select(screen => new UmlState(screen.Id, screen.Name)
        {
            Description = screen.Description,
            InternalTransitions = internalTransitions[screen.Id].ToArray()
        }).ToArray();

        var screenTransitions = new List<UmlTransition> { initialTransition };
        var ownerTransitions = new List<UmlTransition>();
        var localTransitions = new List<UmlTransition>();
        foreach (var transition in ui.Transitions)
        {
            if (transition.From == transition.To && transition.From != "*") continue;

            if (transition.From == "*" && transition.To == "*")
            {
                // The UI wildcard means the owning composite state, not an untyped vertex.
                ownerTransitions.Add(ToTransition(transition, ownerId, ownerId, UmlTransitionKind.Internal));
            }
            else if (transition.From == "*")
            {
                localTransitions.Add(ToTransition(transition, ownerId, transition.To, UmlTransitionKind.Local));
            }
            else if (transition.To == "*")
            {
                throw new InvalidDataException($"画面遷移 '{transition.Id}' の遷移先を '*' にできるのは全画面共通の内部遷移だけです。");
            }
            else
            {
                screenTransitions.Add(ToTransition(transition, transition.From, transition.To, UmlTransitionKind.External));
            }
        }

        var screenRegion = new UmlRegion($"{ui.Id}:screens", ui.Name)
        {
            States = screenStates,
            Pseudostates = [initial],
            Transitions = screenTransitions,
        };
        var machine = new UmlStateMachine(ui.Id, ui.Name) { Description = ui.Description };
        if (ownerTransitions.Count == 0 && localTransitions.Count == 0)
            return machine with { Regions = [screenRegion] };

        var owner = new UmlState(ownerId, ui.Name)
        {
            Regions = [screenRegion],
            InternalTransitions = ownerTransitions,
        };
        var entry = new UmlPseudostate($"{ui.Id}:entry", UmlPseudostateKind.Initial);

        return machine with
        {
            Regions =
            [
                new UmlRegion($"{ui.Id}:region", ui.Name)
                {
                    States = [owner],
                    Pseudostates = [entry],
                    Transitions = [new($"{ui.Id}:enter", entry.Id, owner.Id), .. localTransitions],
                },
            ],
        };
    }

    private static UmlTransition ToTransition(
        ScreenTransition source,
        string from,
        string to,
        UmlTransitionKind kind)
    {
        // In the source format an optional guard follows the event in square brackets.
        var name = source.Event.Trim();
        var bracket = name.EndsWith(']') ? name.LastIndexOf('[') : -1;
        UmlGuard? guard = null;
        if (bracket > 0 && char.IsWhiteSpace(name[bracket - 1]) && name[(bracket + 1)..^1].Trim() is { Length: > 0 } condition)
        {
            guard = new($"{source.Id}:guard", condition);
            name = name[..bracket].TrimEnd();
        }
        return new(source.Id, from, to)
        {
            Kind = kind,
            Triggers = name.Length == 0 ? [] : [new UmlEvent($"event:{name}", name)],
            Guard = guard,
            Effect = string.IsNullOrWhiteSpace(source.Effect) ? null : new UmlEffect($"{source.Id}:effect", source.Effect)
        };
    }
}
