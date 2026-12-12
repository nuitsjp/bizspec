using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

public static partial class UmlMapper
{
    /// <summary>Maps one service use case to an independent UML activity view.</summary>
    public static UmlActivity ToActivity(BizSpecModel model, SystemUseCase suc)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(suc);

        var outcomes = model.Tasks.FirstOrDefault(task => string.Equals(task.Id, suc.Refines, StringComparison.Ordinal))?
            .Outcomes.ToDictionary(outcome => outcome.Id, outcome => outcome.Name, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var nodes = suc.Nodes.Select(node => MapNode(node, outcomes) with { Description = node.Description ?? "" }).ToArray();
        var edges = suc.Transitions
            .Select(transition => (UmlActivityEdge)new UmlControlFlow(
                transition.Id,
                transition.From,
                transition.To,
                NormalizeGuard(transition.Guard)))
            .ToArray();
        return new UmlActivity(suc.Id, suc.Name, nodes, edges) { Description = suc.Summary };
    }

    private static UmlActivityNode MapNode(ServiceNode node, IReadOnlyDictionary<string, string> outcomes)
    {
        var name = node.Name ?? "";
        return node.Kind switch
        {
            "start" => new UmlInitialNode(node.Id),
            "end" => new UmlActivityFinalNode(node.Id, node.Outcome is { } outcome
                ? outcomes.GetValueOrDefault(outcome, outcome)
                : name),
            "action" => new UmlActionNode(node.Id, string.IsNullOrWhiteSpace(name) ? node.Id : name),
            "decision" => new UmlDecisionNode(node.Id, name),
            "merge" => new UmlMergeNode(node.Id, name),
            _ => throw new InvalidDataException($"アクティビティのノード '{node.Id}' の種類 '{node.Kind}' は使えません。"),
        };
    }

    private static string? NormalizeGuard(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
