using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed partial class PathEvaluation
{
    private void ReportMissing(string target, List<string[]> required)
    {
        foreach (var path in required) Unresolved.Add(new(target, path));
    }

    private void Suggest(TestSuite suite, List<Edge> edges, IEnumerable<Edge> starts, Func<string, bool> ends,
        List<string[]> required, HashSet<(string, string)> excluded, Func<List<string>, ScenarioFlowAnalysis> analyze,
        UiFlowGraph? ui = null)
    {
        var byId = edges.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var next = edges.ToLookup(e => e.From);
        foreach (var goal in required.OrderByDescending(p => p.Length).ToList())
        {
            if (!required.Contains(goal) || !goal.All(byId.ContainsKey)) continue;
            // 先頭の遷移に到達するまでと、目的の経路を通ったあとで同じ場所を再訪できる。
            Queue<(List<string> Path, bool Done)> queue = new();
            HashSet<(string Last, bool Done)> visited = [];
            foreach (var start in starts) Enqueue([], start, false);
            while (queue.TryDequeue(out var state))
            {
                if (LimitReached) return;
                var last = byId[state.Path[^1]];
                if (state.Done && ends(last.To))
                {
                    var flow = analyze(state.Path);
                    if (flow.Errors.Count != 0 || flow.CausalPairs.Any(excluded.Contains)) continue;
                    var traces = ui is null ? [new Trace(state.Path)] : UiTraces(ui, state.Path).ToList();
                    AddSuggestion(suite, state.Path, flow.Outcome == "" ? null : flow.Outcome, required,
                        p => p.Length == 1 ? state.Path.Contains(p[0]) : traces.Any(t => t.Contains(p)));
                    break;
                }
                var successors = ui is null ? next[last.To]
                    : edges.Where(e => e.From == "*" || last.To == "*" || e.From == last.To);
                foreach (var edge in successors)
                {
                    if (ui is not null && edge.From == edge.To && edge.Id != goal[0]) continue;
                    if (excluded.Contains((last.Id, edge.Id))) continue;
                    Enqueue(state.Path, edge, state.Done);
                }
            }

            void Enqueue(List<string> prefix, Edge edge, bool done)
            {
                var attach = !done && edge.Id == goal[0];
                var key = (attach ? goal[^1] : edge.Id, done || attach);
                if (!visited.Add(key) || !Spend(prefix.Count + (attach ? goal.Length : 1))) return;
                queue.Enqueue((attach ? [.. prefix, .. goal] : [.. prefix, edge.Id], key.Item2));
            }
        }
    }

    private void SuggestParallel(TestSuite suite, BusinessFlowGraph graph, List<string[]> required,
        HashSet<(string, string)> excluded)
    {
        Queue<List<string>> queue = new();
        foreach (var tr in graph.Transitions.Values)
            if (graph.Nodes[tr.From].Kind == "start") queue.Enqueue([tr.Id]);
        while (required.Count != 0 && queue.TryDequeue(out var path))
        {
            List<string> enabled = [];
            List<(int From, int To)> causes = [];
            var result = BusinessFlowSimulator.Simulate(new BusinessScenario { Path = path }, graph, causes, enabled);
            if (result.CausalPairs.Any(excluded.Contains)) continue;
            if (result.Errors.Count == 0)
            {
                var trace = new Trace(path, causes);
                AddSuggestion(suite, path, null, required, trace.Contains);
                continue;
            }
            foreach (var id in enabled)
            {
                if (!Spend(path.Count + 1)) return;
                queue.Enqueue([.. path, id]);
            }
        }
    }

    private void AddSuggestion(TestSuite suite, List<string> path, string? outcome, List<string[]> required,
        Predicate<string[]> covers)
    {
        List<string[]> covered = [];
        required.RemoveAll(part =>
        {
            if (!covers(part)) return false;
            covered.Add(part);
            return true;
        });
        if (covered.Count != 0)
            Suggestions.Add(new(suite.Name, suite.SourceFile, path, outcome) { Suite = suite, Covered = covered });
    }
}
