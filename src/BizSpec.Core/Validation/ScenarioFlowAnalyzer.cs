using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed record ScenarioFlowAnalysis(
    IReadOnlyList<string> ExecutedTransitions,
    IReadOnlyList<(string First, string Second)> CausalPairs,
    IReadOnlyList<string> EndNodes,
    string? Outcome,
    IReadOnlyList<string> Errors,
    IReadOnlySet<(string WriterTaskId, string ReaderTaskId)>? CausalTaskPairs = null);

/// <summary>シナリオの経路解釈を検証・網羅率・表示で共有する。図の配置は扱わない。</summary>
public static class ScenarioFlowAnalyzer
{
    public static ScenarioFlowAnalysis AnalyzeBusiness(BusinessUseCase useCase, BusinessScenario scenario)
    {
        var errors = new List<string>();
        var nodes = useCase.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var transitions = useCase.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (nodes.Count != useCase.Nodes.Count || transitions.Count != useCase.Transitions.Count)
            errors.Add("節点または遷移の ID が重複しています。");
        if (scenario.Path.Count == 0) errors.Add("シナリオの path が空です。");
        foreach (var id in scenario.Path)
        {
            if (!transitions.TryGetValue(id, out var transition)) errors.Add($"path に未定義の遷移 ID '{id}' が含まれています。");
            else if (!nodes.ContainsKey(transition.From) || !nodes.ContainsKey(transition.To))
                errors.Add($"遷移 '{id}' の節点が定義されていません。");
        }
        if (errors.Count > 0) return new([], [], [], null, errors);
        var result = BusinessFlowSimulator.Simulate(useCase, scenario, nodes, transitions);
        return result.Errors.Count == 0
            ? new(result.ExecutedTransitions, result.CausalPairs, result.EndNodes, null, result.Errors, result.CausalTaskPairs)
            : new([], [], [], null, result.Errors);
    }

    public static ScenarioFlowAnalysis AnalyzeSystem(SystemUseCase useCase, SystemScenario scenario, UserInterface? ui = null)
    {
        var errors = new List<string>();
        var executed = new List<string>();
        var ends = new List<string>();
        var pairs = new List<(string First, string Second)>();
        string? outcome = null;
        if (scenario.Path.Count == 0) return new(executed, pairs, ends, null, ["シナリオの path が空です。"]);

        if (useCase.Kind == "service")
        {
            var nodes = useCase.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var transitions = useCase.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            if (nodes.Count != useCase.Nodes.Count || transitions.Count != useCase.Transitions.Count)
                errors.Add("節点または遷移の ID が重複しています。");
            foreach (var id in scenario.Path)
            {
                if (!transitions.TryGetValue(id, out var transition)) errors.Add($"path に未定義の処理遷移 ID '{id}' が含まれています。");
                else if (!nodes.ContainsKey(transition.From) || !nodes.ContainsKey(transition.To))
                    errors.Add($"遷移 '{id}' の節点が定義されていません。");
            }
            if (errors.Count > 0) return new(executed, pairs, ends, null, errors);
            var firstFrom = transitions[scenario.Path[0]].From;
            if (nodes.TryGetValue(firstFrom, out var firstNode) && firstNode.Kind != "start")
                errors.Add($"path が開始節点から始まっていません（先頭節点: '{firstFrom}'）。");
            var lastTo = transitions[scenario.Path[^1]].To;
            if (nodes.TryGetValue(lastTo, out var lastNode))
            {
                if (lastNode.Kind != "end") errors.Add($"path が終了節点で終わっていません（終端節点: '{lastTo}'）。");
                else
                {
                    ends.Add(lastTo);
                    outcome = lastNode.Outcome;
                    if (!string.Equals(outcome, scenario.Outcome, StringComparison.Ordinal))
                        errors.Add($"終端節点の outcome '{outcome}' とシナリオ宣言 '{scenario.Outcome}' が一致しません。");
                }
            }
            for (var i = 0; i < scenario.Path.Count - 1; i++)
            {
                var cur = transitions[scenario.Path[i]];
                var next = transitions[scenario.Path[i + 1]];
                if (!string.Equals(cur.To, next.From, StringComparison.Ordinal))
                    errors.Add($"path の遷移 '{cur.Id}' (→{cur.To}) と '{next.Id}' ({next.From}→) が連続していません。");
                else pairs.Add((cur.Id, next.Id));
            }
        }
        else
        {
            if (ui is null) return new(executed, pairs, ends, null, [$"未定義のユーザーインターフェース '{useCase.Ui}' を参照しています。"]);
            var transitions = ui.Transitions.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            if (transitions.Count != ui.Transitions.Count) errors.Add("画面遷移の ID が重複しています。");
            var scope = useCase.Scope.ToHashSet(StringComparer.Ordinal);
            foreach (var id in scenario.Path)
            {
                if (!transitions.ContainsKey(id))
                    errors.Add($"path に UI '{ui.Id}' で未定義の画面遷移 '{id}' が含まれています。");
                else if (!scope.Contains(id))
                    errors.Add($"path の画面遷移 '{id}' が scope に含まれていません。");
            }
            if (errors.Count > 0) return new(executed, pairs, ends, null, errors);
            if (!string.IsNullOrWhiteSpace(useCase.Entry) && scenario.Path[0] != useCase.Entry)
                errors.Add($"path が始点画面遷移 '{useCase.Entry}' から始まっていません。");
            string? screen = null;
            string? lastScreenTransitionId = null;
            for (var i = 0; i < scenario.Path.Count; i++)
            {
                var cur = transitions[scenario.Path[i]];
                if (cur.From == "*" && cur.To == "*") continue;
                if (cur.From != "*" && screen is not null && screen != cur.From)
                {
                    errors.Add($"path の画面遷移 '{lastScreenTransitionId}' (→{screen}) と '{cur.Id}' ({cur.From}→) が連続していません。");
                }
                screen = cur.To;
                lastScreenTransitionId = cur.Id;
            }
            if (screen is not null) ends.Add(screen);
            // UIの1-switchは具体的な画面間遷移の連続だけを対象にする。
            for (var i = 0; i < scenario.Path.Count - 1; i++)
            {
                var a = transitions[scenario.Path[i]];
                var b = transitions[scenario.Path[i + 1]];
                if (a.From != "*" && a.To != "*" && a.From != a.To
                    && b.From != "*" && b.To != "*" && b.From != b.To && a.To == b.From)
                    pairs.Add((a.Id, b.Id));
            }
            outcome = scenario.Outcome;
        }
        if (errors.Count == 0) executed.AddRange(scenario.Path);
        return errors.Count == 0 ? new(executed, pairs, ends, outcome, errors) : new([], [], [], null, errors);
    }
}
