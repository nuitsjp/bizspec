using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed partial class ModelValidator
{
    private static bool ValidateScenarioHeader(
        string sourceFile,
        string id,
        string name,
        HashSet<string> scenarioIds,
        List<Diagnostic> diagnostics,
        string prefix = "")
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            Error(diagnostics, sourceFile, prefix + "scenarios", "シナリオ ID が空です。");
            return false;
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            Error(diagnostics, sourceFile, $"{prefix}scenario:{id}", "シナリオ名（name）が空です。");
        }
        if (!scenarioIds.Add(id))
        {
            Error(diagnostics, sourceFile, $"{prefix}scenario:{id}", $"シナリオ ID '{id}' が重複しています。");
            return false;
        }
        return true;
    }

    private static void ValidateExcludedPairs(
        string sourceFile,
        List<ExcludedTransitionPair> excludedPairs,
        Func<string, (string From, string To)?> resolveEndpoints,
        HashSet<(string First, string Second)> coveredPairs,
        List<Diagnostic> diagnostics,
        Func<string, string>? resolveTransitionLabel = null,
        string? targetRoute = null,
        string? targetLabel = null,
        string? targetAnchor = null,
        string prefix = "")
    {
        var seen = new HashSet<(string First, string Second)>();
        for (var i = 0; i < excludedPairs.Count; i++)
        {
            var ex = excludedPairs[i];
            var loc = $"{prefix}excluded_pairs[{i}]";
            if (string.IsNullOrWhiteSpace(ex.First) || string.IsNullOrWhiteSpace(ex.Second))
            {
                Error(diagnostics, sourceFile, loc, "excluded_pairs には first と second の両方を指定してください。");
                continue;
            }
            if (string.IsNullOrWhiteSpace(ex.Reason))
            {
                Error(diagnostics, sourceFile, loc, $"対象外ペア '{ex.First} -> {ex.Second}' には reason（除外理由）が必要です。");
            }
            if (!seen.Add((ex.First, ex.Second)))
            {
                Error(diagnostics, sourceFile, loc, $"対象外ペア '{ex.First} -> {ex.Second}' が重複しています。");
                continue;
            }
            var firstEp = resolveEndpoints(ex.First);
            var secondEp = resolveEndpoints(ex.Second);
            if (firstEp is null)
            {
                Error(diagnostics, sourceFile, loc, $"excluded_pairs の first '{ex.First}' は対象となる遷移 ID ではありません。");
                continue;
            }
            if (secondEp is null)
            {
                Error(diagnostics, sourceFile, loc, $"excluded_pairs の second '{ex.Second}' は対象となる遷移 ID ではありません。");
                continue;
            }
            if (!string.Equals(firstEp.Value.To, secondEp.Value.From, StringComparison.Ordinal))
            {
                Error(diagnostics, sourceFile, loc, $"excluded_pairs の '{ex.First}' (→{firstEp.Value.To}) と '{ex.Second}' ({secondEp.Value.From}→) は連続する遷移ではありません。");
                continue;
            }
            if (coveredPairs.Contains((ex.First, ex.Second)))
            {
                var uiPair = resolveTransitionLabel is not null
                    ? $"「{resolveTransitionLabel(ex.First)}」→「{resolveTransitionLabel(ex.Second)}」"
                    : $"「{ex.First} → {ex.Second}」";
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    sourceFile,
                    loc,
                    $"対象外ペア '{ex.First} -> {ex.Second}' は既にシナリオで通過済みのため、excluded_pairs から削除できます。",
                    UiMessage: $"対象外の連続2遷移 {uiPair} は既にシナリオで通過済みのため、対象外宣言は不要です。",
                    TargetRoute: targetRoute,
                    TargetLabel: targetLabel,
                    TargetAnchor: targetAnchor));
            }
        }
    }

    private static HashSet<string> ComputeReachableNodes(string startId, IEnumerable<(string From, string To)> edges)
    {
        var adj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (from, to) in edges)
        {
            if (!adj.TryGetValue(from, out var list))
            {
                list = [];
                adj[from] = list;
            }
            list.Add(to);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { startId };
        var queue = new Queue<string>();
        queue.Enqueue(startId);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!adj.TryGetValue(cur, out var nexts)) continue;
            foreach (var next in nexts)
            {
                if (visited.Add(next)) queue.Enqueue(next);
            }
        }
        return visited;
    }
}
