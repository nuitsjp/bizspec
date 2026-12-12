using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

internal sealed record PrimePath(string Target, string[] Path, bool Covered)
{
    internal required string Route { get; init; }
    internal required IReadOnlyDictionary<string, string> Labels { get; init; }
}
internal sealed record PathSuggestion(string Target, string SourceFile, List<string> Path, string? Outcome)
{
    internal required TestSuite Suite { get; init; }
    internal required List<string[]> Covered { get; init; }
}
internal sealed record MissingPath(string Target, string[] Path);

/// <summary>通常の網羅判定から独立した、明示的に要求されたときだけ行う経路分析。</summary>
internal sealed partial class PathEvaluation
{
    private sealed record Edge(string Id, string From, string To);

    public List<PrimePath> PrimePaths { get; } = [];
    internal bool IncludesPrimePaths { get; private init; }
    public int UncoveredPrimePaths => PrimePaths.Count(p => !p.Covered);
    public List<PathSuggestion> Suggestions { get; } = [];
    public List<MissingPath> Unresolved { get; } = [];
    public bool LimitReached => _remaining < 0;

    // 長い経路のコピーと組み合わせの爆発を、ともに制限する。打ち切りは合格にしない。
    private int _remaining = 2_000_000;
    private bool Spend(int steps) => (_remaining -= steps) >= 0;

    public static PathEvaluation Evaluate(ModelAnalysisContext context, bool prime, bool suggest)
    {
        var result = new PathEvaluation { IncludesPrimePaths = prime };
        foreach (var suite in context.Tests.Suites)
        {
            if (result.LimitReached) return result;
            if (suite is SystemTests { UseCase.Kind: "user" }) continue;
            var report = suite.Coverage(context);
            var business = suite is BusinessTests buc ? context.GetBusinessGraph(buc.UseCase) : null;
            var service = suite switch
            {
                ManualTests manual => context.GetManualProcessGraph(manual.Task),
                SystemTests sys => context.GetServiceGraph(sys.UseCase),
                _ => null,
            };
            var edges = business is not null
                ? business.Transitions.Values.Select(t => new Edge(t.Id, t.From, t.To))
                : service!.Transitions.Values.Select(t => new Edge(t.Id, t.From, t.To));
            var parallel = business?.OutgoingByFork is not null || business?.IncomingByJoin is not null;
            var traces = suite.Scenarios.Select(sc => parallel
                ? Trace.Business(business!, (BusinessScenario)sc)
                : new Trace(sc.Path)).ToList();
            var required = result.Requirements(suite.Name, suite.SpecRoute, edges, report, traces);
            if (!suggest || required.Count == 0 || result.LimitReached) continue;
            if (parallel)
                result.SuggestParallel(suite, business!, required, Exclusions(report));
            else
            {
                bool Starts(string node) => (business?.Nodes[node].Kind ?? service!.Nodes[node].Kind) == "start";
                bool Ends(string node) => (business?.Nodes[node].Kind ?? service!.Nodes[node].Kind) == "end";
                var graph = edges.ToList();
                result.Suggest(suite, graph, graph.Where(e => Starts(e.From)), Ends, required,
                    Exclusions(report), path => service is null
                        ? ScenarioFlowAnalyzer.AnalyzeBusiness(business!, new BusinessScenario { Path = path })
                        : ScenarioFlowAnalyzer.AnalyzeService(service, new SystemScenario
                        {
                            Path = path,
                            Outcome = service.Nodes[service.Transitions[path[^1]].To].Outcome!,
                        }));
            }
            result.ReportMissing(suite.Name, required);
        }

        foreach (var sys in context.Model.Systems)
            foreach (var ui in sys.UserInterfaces)
            {
                if (result.LimitReached) return result;
                var graph = context.GetUiGraph(ui);
                var suites = context.Tests.Suites.OfType<SystemTests>()
                    .Where(s => s.System == sys && s.UseCase.Kind == "user" && s.UseCase.Ui == ui.Id).ToList();
                var report = context.GetUiCoverage(sys, ui).Report.Coverage;
                var traces = suites.SelectMany(s => s.Scenarios).SelectMany(sc => UiTraces(graph, sc.Path)).ToList();
                var edges = ui.Transitions.Where(t => t.IsConcreteInterScreen).Select(t => new Edge(t.Id, t.From, t.To));
                var required = result.Requirements(ui.Name, $"/systems/{sys.Id}/ui/{ui.Id}", edges, report, traces);
                if (!suggest || required.Count == 0 || result.LimitReached) continue;
                foreach (var suite in suites)
                {
                    var uc = suite.UseCase;
                    var scope = uc.Scope.ToHashSet(StringComparer.Ordinal);
                    var scoped = ui.Transitions.Where(t => scope.Contains(t.Id)).Select(t => new Edge(t.Id, t.From, t.To)).ToList();
                    var starts = scoped.Where(e => string.IsNullOrEmpty(uc.Entry) || e.Id == uc.Entry);
                    var excluded = Exclusions(suite.Coverage(context));
                    excluded.UnionWith(Exclusions(report));
                    result.Suggest(suite, scoped, starts, _ => true, required, excluded,
                        path => ScenarioFlowAnalyzer.AnalyzeUser(uc, graph, scope, new SystemScenario { Path = path }), graph);
                    if (required.Count == 0 || result.LimitReached) break;
                }
                result.ReportMissing(ui.Name, required);
            }
        return result;
    }

    private static IEnumerable<Trace> UiTraces(UiFlowGraph graph, List<string> path)
    {
        // 画面間の経路では、自己遷移と内部遷移をまたぎ、共通メニューからの移動で区切る（ADR-56）。
        List<string> segment = [];
        foreach (var id in path)
        {
            var tr = graph.TransitionsById[id];
            if (tr.IsConcreteInterScreen) segment.Add(id);
            else if (tr.From == "*" && tr.To != "*" && segment.Count > 0)
            {
                yield return new Trace(segment);
                segment = [];
            }
        }
        if (segment.Count > 0) yield return new Trace(segment);
    }

    private static HashSet<(string, string)> Exclusions(UseCaseCoverageReport report) =>
        report.Pairs.Where(p => p.Status == PairCoverageStatus.Excluded).Select(p => (p.FirstId, p.SecondId)).ToHashSet();

    private List<string[]> Requirements(string target, string route, IEnumerable<Edge> edges, UseCaseCoverageReport report,
        List<Trace> traces)
    {
        List<string[]> missing = report.UncoveredTransitions.Keys.Select(id => new[] { id }).ToList();
        foreach (var pair in report.Pairs.Where(p => p.Status == PairCoverageStatus.Uncovered))
            missing.Add([pair.FirstId, pair.SecondId]);
        if (!IncludesPrimePaths) return missing;
        var labels = new Dictionary<string, string>(report.UncoveredTransitions, StringComparer.Ordinal);
        foreach (var pair in report.Pairs)
        {
            labels.TryAdd(pair.FirstId, pair.FirstLabel);
            labels.TryAdd(pair.SecondId, pair.SecondLabel);
        }
        var excluded = Exclusions(report);
        var outgoing = edges.ToLookup(e => e.From);
        var incoming = edges.ToLookup(e => e.To);
        // 単純経路を後ろへ伸ばし、閉路または両端を伸ばせない経路だけを採用する。
        foreach (var group in outgoing)
        {
            var start = group.Key;
            Stack<Edge[]> stack = new();
            foreach (var edge in group) stack.Push([edge]);
            while (stack.TryPop(out var path))
            {
                var last = path[^1];
                if (last.To != start)
                {
                    var used = path.Select(e => e.From).ToHashSet(StringComparer.Ordinal);
                    used.Add(last.To);
                    var extended = false;
                    foreach (var next in outgoing[last.To])
                    {
                        if ((next.To != start && used.Contains(next.To)) || excluded.Contains((last.Id, next.Id))) continue;
                        if (!Spend(path.Length + 1)) return missing;
                        stack.Push([.. path, next]);
                        extended = true;
                    }
                    if (extended || incoming[start].Any(e => (e.From == last.To || !used.Contains(e.From))
                            && !excluded.Contains((e.Id, path[0].Id)))) continue;
                }
                if (!Spend(path.Length)) return missing;
                var ids = path.Select(e => e.Id).ToArray();
                var covered = traces.Any(t => t.Contains(ids));
                PrimePaths.Add(new(target, ids, covered) { Route = route, Labels = labels });
                if (!covered && ids.Length > 2) missing.Add(ids);
            }
        }
        return missing;
    }

    // 並行枝の実行順序に影響されないように、同一シナリオ内の遷移の発生位置をたどる。
    private sealed record Trace(List<string> Steps, List<(int From, int To)>? Causes = null)
    {
        public static Trace Business(BusinessFlowGraph graph, BusinessScenario sc)
        {
            List<(int, int)> causes = [];
            BusinessFlowSimulator.Simulate(sc, graph, causes);
            return new(sc.Path, causes);
        }

        public bool Contains(string[] path)
        {
            if (path.Length > Steps.Count) return false;
            if (Causes is null)
            {
                for (var i = 0; i <= Steps.Count - path.Length; i++)
                    if (Steps[i] == path[0] && path.SequenceEqual(Steps.Skip(i).Take(path.Length))) return true;
                return false;
            }
            var indices = Enumerable.Range(0, Steps.Count).Where(i => Steps[i] == path[0]).ToHashSet();
            foreach (var id in path.Skip(1))
            {
                indices = Causes.Where(c => indices.Contains(c.From) && Steps[c.To] == id).Select(c => c.To).ToHashSet();
                if (indices.Count == 0) return false;
            }
            return indices.Count != 0;
        }
    }
}
