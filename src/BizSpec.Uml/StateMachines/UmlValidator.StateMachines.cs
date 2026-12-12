namespace BizSpec.Uml;

public static partial class UmlValidator
{
    // UML 2.5.1 §14. A transition always refers to vertices, never to the StateMachine itself.
    public static IReadOnlyList<UmlDiagnostic> Validate(UmlStateMachine diagram)
    {
        var diagnostics = new List<UmlDiagnostic>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var events = new Dictionary<string, UmlEvent>(StringComparer.Ordinal);
        var vertices = new Dictionary<string, UmlVertex>(StringComparer.Ordinal);
        var transitions = new List<UmlTransition>();
        var containers = new Dictionary<string, UmlRegion>(StringComparer.Ordinal);
        var parents = new Dictionary<string, UmlState>(StringComparer.Ordinal);

        void Add(string code, string id, string message) => diagnostics.Add(new("uml." + code, id, message));

        bool Register(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) Add("id-required", id, "要素のIDを指定してください。");
            else if (!ids.Add(id)) Add("id-duplicate", id, $"ID '{id}' が重複しています。");
            else return true;
            return false;
        }

        if (diagram.Regions.Count == 0) Add("state-machine.region-required", diagram.Id, "ステートマシンには領域が必要です。");
        foreach (var point in diagram.ConnectionPoints) VisitPoint(point);
        foreach (var region in diagram.Regions) VisitRegion(region, null);

        void VisitPoint(UmlPseudostate point)
        {
            if (point.Kind is not (UmlPseudostateKind.EntryPoint or UmlPseudostateKind.ExitPoint))
                Add("state.connection-point", point.Id, "接続点に指定できるのは入場点と退場点だけです。");
            if (Register(point.Id)) vertices.Add(point.Id, point);
        }

        void VisitRegion(UmlRegion region, UmlState? parent)
        {
            if (!Register(region.Id)) return;
            if (parent is not null) parents.Add(region.Id, parent);
            foreach (var kind in new[] { UmlPseudostateKind.Initial, UmlPseudostateKind.ShallowHistory, UmlPseudostateKind.DeepHistory })
                if (region.Pseudostates.Count(p => p.Kind == kind) > 1)
                    Add("region.unique-pseudostate", region.Id, $"1つの領域に置ける {kind} は1つまでです。");

            foreach (var vertex in region.Vertices)
            {
                if (!Register(vertex.Id)) continue;
                vertices.Add(vertex.Id, vertex);
                containers.Add(vertex.Id, region);
                if (vertex is not UmlState state) continue;
                if (state.ConnectionPoints.Count > 0 && !state.IsComposite)
                    Add("state.composite", state.Id, "接続点を持つ状態には領域が必要です。");
                foreach (var point in state.ConnectionPoints) VisitPoint(point);
                if (state.Entry is not null) Register(state.Entry.Id);
                if (state.DoActivity is not null) Register(state.DoActivity.Id);
                if (state.Exit is not null) Register(state.Exit.Id);
                foreach (var t in state.InternalTransitions)
                {
                    if (t.SourceId != state.Id || t.Kind != UmlTransitionKind.Internal)
                        Add("transition.internal-owner-required", t.Id, "内部遷移は定義した状態を遷移元にしてください。");
                    VisitTransition(t);
                }
                foreach (var child in state.Regions) VisitRegion(child, state);
            }
            foreach (var t in region.Transitions) VisitTransition(t);
        }

        void VisitTransition(UmlTransition t)
        {
            if (!Register(t.Id)) return;
            transitions.Add(t);
            foreach (var ev in t.Triggers)
            {
                if (ev.IsRelative && ev.Kind != UmlEventKind.Time)
                    Add("event.relative", ev.Id, "相対時間を指定できるのは時間イベントだけです。");
                if (events.TryAdd(ev.Id, ev)) Register(ev.Id);
                else if (events[ev.Id] != ev)
                    Add("event.conflict", t.Id, $"同じイベント '{ev.Id}' に異なる定義があります。");
            }
            if (t.Guard is not null) Register(t.Guard.Id);
            if (t.Effect is not null) Register(t.Effect.Id);
        }

        var incoming = transitions.ToLookup(t => t.TargetId, StringComparer.Ordinal);
        var outgoing = transitions.ToLookup(t => t.SourceId, StringComparer.Ordinal);
        foreach (var vertex in vertices.Values)
        {
            if (vertex is UmlFinalState && outgoing.Contains(vertex.Id))
                Add("final.outgoing-forbidden", vertex.Id, "終状態から外に遷移できません。");
            if (vertex is not UmlPseudostate p) continue;
            var nIn = incoming[p.Id].Count();
            var nOut = outgoing[p.Id].Count();
            var valid = p.Kind switch
            {
                UmlPseudostateKind.Initial => nIn == 0 && nOut <= 1,
                UmlPseudostateKind.DeepHistory or UmlPseudostateKind.ShallowHistory => nOut <= 1,
                UmlPseudostateKind.Choice or UmlPseudostateKind.Junction => nIn > 0 && nOut > 0,
                UmlPseudostateKind.Join => nIn >= 2 && nOut == 1,
                UmlPseudostateKind.Fork => nIn == 1 && nOut >= 2,
                UmlPseudostateKind.Terminate => nOut == 0,
                UmlPseudostateKind.EntryPoint or UmlPseudostateKind.ExitPoint => true,
                _ => false
            };
            if (!valid) Add("pseudostate.transitions", p.Id, $"{p.Kind} の入出力が不正です。入力{nIn}本、出力{nOut}本です。");
            if (p.Kind is UmlPseudostateKind.Fork or UmlPseudostateKind.Join)
            {
                var ends = p.Kind == UmlPseudostateKind.Fork
                    ? outgoing[p.Id].Select(t => t.TargetId) : incoming[p.Id].Select(t => t.SourceId);
                if (!InDistinctRegions(ends.ToArray()))
                    Add("pseudostate.regions", p.Id, "並行な枝は同じ直交状態の異なる領域につないでください。");
            }
        }

        foreach (var t in transitions)
        {
            if (!vertices.TryGetValue(t.SourceId, out var source))
                Add("transition.source-not-found", t.Id, $"遷移元 '{t.SourceId}' がありません。");
            if (!vertices.TryGetValue(t.TargetId, out var target))
                Add("transition.target-not-found", t.Id, $"遷移先 '{t.TargetId}' がありません。");
            if (source is null || target is null) continue;

            if (t.Kind == UmlTransitionKind.Internal && (source is not UmlState || !t.IsSelf))
                Add("transition.internal", t.Id, "内部遷移は同じ状態を遷移元と遷移先に指定してください。");
            if (t.Kind == UmlTransitionKind.Local &&
                source is not (UmlState { IsComposite: true } or UmlPseudostate { Kind: UmlPseudostateKind.EntryPoint }))
                Add("transition.local", t.Id, "局所遷移は複合状態または入場点から開始します。");
            if (t.Kind == UmlTransitionKind.External && source is UmlPseudostate { Kind: UmlPseudostateKind.EntryPoint })
                Add("transition.entry", t.Id, "入場点からは局所遷移を使います。");
            if (source is UmlPseudostate && t.Triggers.Count > 0)
                Add("transition.pseudo-trigger", t.Id, "擬似状態からの遷移にはトリガーを指定できません。");
            if (source is UmlPseudostate { Kind: UmlPseudostateKind.Initial } && t.Guard is not null)
                Add("transition.initial-guard", t.Id, "初期遷移にガード条件は指定できません。");
            if (source is UmlPseudostate { Kind: UmlPseudostateKind.Fork } && (target is UmlPseudostate || t.Guard is not null))
                Add("transition.fork", t.Id, "フォークの出力はガード条件を付けずに状態につないでください。");
            if (target is UmlPseudostate { Kind: UmlPseudostateKind.Join } &&
                (source is UmlPseudostate || t.Guard is not null || t.Triggers.Count > 0))
                Add("transition.join", t.Id, "ジョインの入力は状態からガード条件とトリガーを付けずにつないでください。");
        }
        return diagnostics;

        bool InDistinctRegions(string[] ends)
        {
            if (ends.Length < 2) return false;
            // Each pair must diverge below an orthogonal state, possibly above nested regions.
            var paths = ends.Select(RegionsOf).ToList();
            for (var i = 1; i < paths.Count; i++)
                for (var j = 0; j < i; j++)
                    if (!paths[i].Any(p => paths[j].TryGetValue(p.Key, out var other) && other != p.Value))
                        return false;
            return true;
        }

        Dictionary<string, string> RegionsOf(string vertex)
        {
            var path = new Dictionary<string, string>(StringComparer.Ordinal);
            while (containers.TryGetValue(vertex, out var region))
            {
                if (!parents.TryGetValue(region.Id, out var parent))
                {
                    path.Add("", region.Id);
                    break;
                }
                path.Add(parent.Id, region.Id);
                vertex = parent.Id;
            }
            return path;
        }
    }
}
