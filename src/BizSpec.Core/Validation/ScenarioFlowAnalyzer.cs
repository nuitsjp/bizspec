using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public sealed record ScenarioFlowAnalysis(
    IReadOnlyList<string> ExecutedTransitions,
    IReadOnlyList<(string First, string Second)> CausalPairs,
    IReadOnlyList<string> EndNodes,
    string? Outcome,
    IReadOnlyList<string> Errors)
{
    internal IReadOnlyList<(int From, int To)> Causes { get; init; } = [];
}

internal sealed class ServiceFlowGraph
{
    public Dictionary<string, ServiceNode> Nodes { get; }
    public Dictionary<string, ServiceTransition> Transitions { get; }
    public bool HasDuplicateIds { get; }

    public ServiceFlowGraph(
        Dictionary<string, ServiceNode> nodes,
        Dictionary<string, ServiceTransition> transitions,
        bool hasDuplicateIds)
    {
        Nodes = nodes;
        Transitions = transitions;
        HasDuplicateIds = hasDuplicateIds;
    }

    public (Func<string, string> Node, Func<ServiceTransition, string> Transition) Labels(BusinessTask? task)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var outcome in task?.Outcomes ?? []) names.TryAdd(outcome.Id, outcome.Name);
        string Node(string id) => Nodes.TryGetValue(id, out var node)
            ? node.FormatDisplayName(names, includeEndOutcome: true) : id;
        string Transition(ServiceTransition transition)
        {
            var guard = string.IsNullOrWhiteSpace(transition.Guard) ? "" : $"［{transition.Guard}］";
            return $"{Node(transition.From)}{guard} → {Node(transition.To)}";
        }
        return (Node, Transition);
    }

    public static ServiceFlowGraph Build(SystemUseCase useCase) =>
        Build(useCase.Nodes, useCase.Transitions);

    public static ServiceFlowGraph Build(IReadOnlyList<ServiceNode> nodeList, IReadOnlyList<ServiceTransition> transitionList)
    {
        var nodes = nodeList.ToFirstById(n => n.Id);
        var transitions = transitionList.ToFirstById(t => t.Id);
        return new ServiceFlowGraph(
            nodes,
            transitions,
            nodes.Count != nodeList.Count || transitions.Count != transitionList.Count);
    }
}

internal sealed class ScreenSpecIndex
{
    public ScreenSpec Spec { get; }
    public IReadOnlyList<ScreenItem> Items { get; }
    public Dictionary<string, ScreenItem> ItemsById { get; }
    public Dictionary<string, ScreenMessage> MessagesById { get; }
    public Dictionary<string, List<ScreenItem>> OperationsByTransitionId { get; }

    public ScreenSpecIndex(ScreenSpec spec)
    {
        Spec = spec;
        Items = spec.AllItems();
        ItemsById = new Dictionary<string, ScreenItem>(Items.Count, StringComparer.Ordinal);
        OperationsByTransitionId = new Dictionary<string, List<ScreenItem>>(StringComparer.Ordinal);
        foreach (var item in Items)
        {
            ItemsById.TryAdd(item.Id, item);
            foreach (var tid in item.Transitions)
            {
                if (!OperationsByTransitionId.TryGetValue(tid, out var list))
                {
                    list = [];
                    OperationsByTransitionId[tid] = list;
                }
                if (!list.Contains(item)) list.Add(item);
            }
        }
        MessagesById = spec.Messages.ToFirstById(m => m.Id);
    }
}

internal sealed class UiFlowGraph
{
    public UserInterface Ui { get; }
    public Dictionary<string, Screen> ScreensById { get; }
    public Dictionary<string, ScreenTransition> TransitionsById { get; }
    public bool HasDuplicateTransitionIds { get; }
    public Dictionary<string, ScreenSpecIndex> SpecIndexByScreenId { get; }

    private UiFlowGraph(
        UserInterface ui,
        Dictionary<string, Screen> screensById,
        Dictionary<string, ScreenTransition> transitionsById,
        bool hasDuplicateTransitionIds,
        Dictionary<string, ScreenSpecIndex> specIndexByScreenId)
    {
        Ui = ui;
        ScreensById = screensById;
        TransitionsById = transitionsById;
        HasDuplicateTransitionIds = hasDuplicateTransitionIds;
        SpecIndexByScreenId = specIndexByScreenId;
    }

    public string ScreenName(string id) => ScreensById.TryGetValue(id, out var screen) ? screen.Name : id;

    public string TransitionLabel(ScreenTransition transition) =>
        $"{ScreenName(transition.From)} → {ScreenName(transition.To)}（{transition.Event}）";

    public string TransitionLabel(string id) =>
        TransitionsById.TryGetValue(id, out var transition) ? TransitionLabel(transition) : id;

    public static UiFlowGraph Build(UserInterface ui) =>
        Build(ui, ui.Screens.ToFirstById(s => s.Id), ui.Transitions.ToFirstById(t => t.Id));

    public static UiFlowGraph Build(UserInterface ui, Dictionary<string, Screen> screens,
        Dictionary<string, ScreenTransition> transitions)
    {
        var specs = new Dictionary<string, ScreenSpecIndex>(ui.ScreenSpecs.Count, StringComparer.Ordinal);
        foreach (var spec in ui.ScreenSpecs)
        {
            specs.TryAdd(spec.Id, new ScreenSpecIndex(spec));
        }
        return new UiFlowGraph(ui, screens, transitions, transitions.Count != ui.Transitions.Count, specs);
    }
}

/// <summary>シナリオの経路解釈を検証・網羅率・表示で共有する。図の配置は扱わない。</summary>
public static class ScenarioFlowAnalyzer
{
    public static ScenarioFlowAnalysis AnalyzeBusiness(BusinessUseCase useCase, BusinessScenario scenario) =>
        AnalyzeBusiness(BusinessFlowGraph.Build(useCase), scenario);

    internal static ScenarioFlowAnalysis AnalyzeBusiness(
        BusinessFlowGraph graph,
        BusinessScenario scenario,
        bool suppressDuplicateGraphError = false)
    {
        var errors = new List<string>();
        if (graph.HasDuplicateIds && !suppressDuplicateGraphError)
            errors.Add("節点または遷移の ID が重複しています。");
        if (scenario.Path.Count == 0)
            errors.Add("シナリオの path が空です。");
        foreach (var id in scenario.Path)
        {
            if (!graph.Transitions.TryGetValue(id, out var transition))
                errors.Add($"path に未定義の遷移 ID '{id}' が含まれています。");
            else if (!graph.Nodes.ContainsKey(transition.From) || !graph.Nodes.ContainsKey(transition.To))
                errors.Add($"遷移 '{id}' の節点が定義されていません。");
        }
        if (errors.Count > 0) return new([], [], [], null, errors);

        List<(int From, int To)> causes = [];
        var result = BusinessFlowSimulator.Simulate(scenario, graph, causes);
        return result.Errors.Count == 0
            ? new(result.ExecutedTransitions, result.CausalPairs, result.EndNodes, null, result.Errors) { Causes = causes }
            : new([], [], [], null, result.Errors);
    }

    public static ScenarioFlowAnalysis AnalyzeSystem(SystemUseCase useCase, SystemScenario scenario, UserInterface? ui = null)
    {
        if (scenario.Path.Count == 0)
            return new([], [], [], null, ["シナリオの path が空です。"]);

        if (useCase.Kind == "service")
            return AnalyzeService(ServiceFlowGraph.Build(useCase), scenario);

        if (ui is null)
            return new([], [], [], null, [$"未定義のユーザーインターフェース '{useCase.Ui}' を参照しています。"]);

        return AnalyzeUser(useCase, UiFlowGraph.Build(ui), useCase.Scope.ToHashSet(StringComparer.Ordinal), scenario);
    }

    internal static ScenarioFlowAnalysis AnalyzeService(
        ServiceFlowGraph graph,
        SystemScenario scenario,
        bool suppressDuplicateGraphError = false)
    {
        if (scenario.Path.Count == 0)
            return new([], [], [], null, ["シナリオの path が空です。"]);

        var errors = new List<string>();
        if (graph.HasDuplicateIds && !suppressDuplicateGraphError)
            errors.Add("節点または遷移の ID が重複しています。");
        foreach (var id in scenario.Path)
        {
            if (!graph.Transitions.TryGetValue(id, out var transition))
                errors.Add($"path に未定義の処理遷移 ID '{id}' が含まれています。");
            else if (!graph.Nodes.ContainsKey(transition.From) || !graph.Nodes.ContainsKey(transition.To))
                errors.Add($"遷移 '{id}' の節点が定義されていません。");
        }
        if (errors.Count > 0) return new([], [], [], null, errors);

        var firstFrom = graph.Transitions[scenario.Path[0]].From;
        if (graph.Nodes[firstFrom].Kind != "start")
            errors.Add($"path が開始節点から始まっていません（先頭節点: '{firstFrom}'）。");

        var ends = new List<string>(1);
        string? outcome = null;
        var lastTo = graph.Transitions[scenario.Path[^1]].To;
        var lastNode = graph.Nodes[lastTo];
        if (lastNode.Kind != "end")
        {
            errors.Add($"path が終了節点で終わっていません（終端節点: '{lastTo}'）。");
        }
        else
        {
            ends.Add(lastTo);
            outcome = lastNode.Outcome;
            if (!string.Equals(outcome, scenario.Outcome, StringComparison.Ordinal))
                errors.Add($"終端節点の outcome '{outcome}' とシナリオ宣言 '{scenario.Outcome}' が一致しません。");
        }

        var pairs = new List<(string First, string Second)>(Math.Max(0, scenario.Path.Count - 1));
        for (var i = 0; i < scenario.Path.Count - 1; i++)
        {
            var cur = graph.Transitions[scenario.Path[i]];
            var next = graph.Transitions[scenario.Path[i + 1]];
            if (!string.Equals(cur.To, next.From, StringComparison.Ordinal))
                errors.Add($"path の遷移 '{cur.Id}' (→{cur.To}) と '{next.Id}' ({next.From}→) が連続していません。");
            else
                pairs.Add((cur.Id, next.Id));
        }

        return errors.Count == 0
            ? new(scenario.Path.ToArray(), pairs, ends, outcome, errors)
            : new([], [], [], null, errors);
    }

    internal static ScenarioFlowAnalysis AnalyzeUser(
        SystemUseCase useCase,
        UiFlowGraph uiGraph,
        HashSet<string> scope,
        SystemScenario scenario,
        bool suppressDuplicateGraphError = false)
    {
        if (scenario.Path.Count == 0)
            return new([], [], [], null, ["シナリオの path が空です。"]);

        var errors = new List<string>();
        if (uiGraph.HasDuplicateTransitionIds && !suppressDuplicateGraphError)
            errors.Add("画面遷移の ID が重複しています。");

        foreach (var id in scenario.Path)
        {
            if (!uiGraph.TransitionsById.ContainsKey(id))
                errors.Add($"path に UI '{uiGraph.Ui.Id}' で未定義の画面遷移 '{id}' が含まれています。");
            else if (!scope.Contains(id))
                errors.Add($"path の画面遷移 '{id}' が scope に含まれていません。");
        }
        if (errors.Count > 0) return new([], [], [], null, errors);

        if (!string.IsNullOrWhiteSpace(useCase.Entry) && scenario.Path[0] != useCase.Entry)
            errors.Add($"path が始点画面遷移 '{useCase.Entry}' から始まっていません。");

        string? screen = null;
        string? lastScreenTransitionId = null;
        for (var i = 0; i < scenario.Path.Count; i++)
        {
            var cur = uiGraph.TransitionsById[scenario.Path[i]];
            if (cur.From == "*" && cur.To == "*") continue;
            if (cur.From != "*" && screen is not null && screen != cur.From)
            {
                errors.Add($"path の画面遷移 '{lastScreenTransitionId}' (→{screen}) と '{cur.Id}' ({cur.From}→) が連続していません。");
            }
            screen = cur.To;
            lastScreenTransitionId = cur.Id;
        }

        if (errors.Count > 0) return new([], [], [], null, errors);

        var ends = screen is not null ? (IReadOnlyList<string>)[screen] : [];
        // UIの1-switchは具体的な画面間遷移同士の接続を対象にし、
        // 同一画面にとどまる内部遷移（*→*）や自己遷移（X→X）を挟んでも直前の画面間遷移を引き継ぐ。
        // サイドメニュー等のローカル遷移（*→画面）で別画面へ移動した場合は直前の流入文脈をリセットする。
        var pairs = new List<(string First, string Second)>();
        string? lastInterScreenId = null;
        string? lastInterScreenTo = null;
        for (var i = 0; i < scenario.Path.Count; i++)
        {
            var tr = uiGraph.TransitionsById[scenario.Path[i]];
            if (tr.IsConcreteInterScreen)
            {
                if (lastInterScreenId is not null && string.Equals(lastInterScreenTo, tr.From, StringComparison.Ordinal))
                {
                    pairs.Add((lastInterScreenId, tr.Id));
                }
                lastInterScreenId = tr.Id;
                lastInterScreenTo = tr.To;
            }
            else if (tr.From == "*" && tr.To != "*")
            {
                lastInterScreenId = null;
                lastInterScreenTo = null;
            }
        }
        return new(scenario.Path.ToArray(), pairs, ends, scenario.Outcome, errors);
    }
}
