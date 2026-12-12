using BizSpec.Bpmn;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Generation;

/// <summary>Maps a bizspec flow to a BPMN process without changing the scenario graph.</summary>
public static class BpmnMapper
{
    public static BpmnDocument Export(BizSpecModel model)
    {
        var context = new ModelAnalysisContext(model);
        var definitions = new BpmnModel { Id = "BizSpec", Name = model.Manifest.Name, Documentation = model.Manifest.Summary };
        var diagrams = new List<BpmnDiagram>();
        foreach (var useCase in model.BusinessUseCases) Add(Business(context, useCase));
        foreach (var task in model.Tasks.Where(t => t.Process is not null)) Add(Manual(context, task));
        return new(definitions, diagrams);

        void Add(Projection view)
        {
            definitions.Processes.Add(view.Process);
            definitions.Collaborations.Add(view.Pool);
            diagrams.Add(view.Layout());
        }
    }

    internal sealed class Projection
    {
        private readonly string _prefix;
        private readonly BpmnPositions _positions = new();
        public BpmnProcess Process { get; }
        public BpmnCollaboration Pool { get; }
        public Dictionary<string, BpmnLink> Links { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, BpmnEdgeStyle> Styles { get; } = new(StringComparer.Ordinal);
        public BpmnModel Model { get; }

        public Projection(BizSpecModel model, string prefix, string name, string description, string key)
        {
            _prefix = prefix;
            Process = new() { Id = $"{prefix}_process", Name = name, Documentation = description };
            Pool = new()
            {
                Id = $"{prefix}_collaboration", Name = name,
                Participants = [new() { Id = $"{prefix}_pool", Name = name, ProcessRef = Process.Id }],
            };
            Model = new() { Id = "BizSpec", Processes = [Process], Collaborations = [Pool] };
            if (model.BpmnLayout?.Views.GetValueOrDefault(key) is not { } view) return;
            foreach (var (id, position) in view.Nodes) _positions.Nodes[Node(id)] = position;
            foreach (var (id, position) in view.Gateways) _positions.Nodes[Gateway(id)] = position;
            foreach (var (id, route) in view.Edges) _positions.Edges[Edge(id)] = route;
        }

        public BpmnDiagram Layout() => BpmnAutoLayout.Create(Model, Pool.Id, _positions);
        public string Node(string id) => $"{_prefix}_node_{id}";
        public string Gateway(string id) => $"{_prefix}_gateway_{id}";
        public string Edge(string id) => $"{_prefix}_flow_{id}";
        public string Lane(string actor) => $"{_prefix}_lane_{actor}";

        public void AddLanes(BizSpecModel model)
        {
            var used = Process.Nodes.Select(n => n.Lane!).ToHashSet(StringComparer.Ordinal);
            foreach (var actor in model.Actors)
                if (used.Remove(Lane(actor.Id))) Process.Lanes.Add(new() { Id = Lane(actor.Id), Name = actor.Name });
            foreach (var id in used) Process.Lanes.Add(new() { Id = id, Name = Process.Name });
        }

        public void AddGateway(string source, string lane, bool before, IEnumerable<string> transitions, IReadOnlySet<string>? covered)
        {
            var gateway = Gateway(source);
            Process.Nodes.Add(new() { Id = gateway, Kind = BpmnKind.Exclusive, Lane = lane });
            var id = $"{_prefix}_bridge_{source}";
            Process.Flows.Add(new() { Id = id, From = before ? gateway : Node(source), To = before ? Node(source) : gateway });
            var keys = transitions.ToArray();
            Styles.Add(id, new(null, covered is not null && keys.Length > 0 && !keys.Any(covered.Contains), keys));
        }

        public void AddFlow(string id, string from, string to, string label, IReadOnlySet<string>? covered)
        {
            Process.Flows.Add(new() { Id = Edge(id), From = from, To = to, Name = label });
            Styles.Add(Edge(id), new(id, covered is not null && !covered.Contains(id)));
        }
    }

    internal static Projection Manual(ModelAnalysisContext context, BusinessTask task, IReadOnlySet<string>? covered = null)
    {
        var view = new Projection(context.Model, $"manual_{task.Id}", task.Name, task.Summary, $"tasks/{task.Id}");
        var process = task.Process!;
        var names = task.Outcomes.ToFirstById(o => o.Id);
        foreach (var node in process.Nodes)
        {
            var kind = node.Kind switch
            {
                "start" => BpmnKind.Start,
                "end" => BpmnKind.End,
                "decision" or "merge" => BpmnKind.Exclusive,
                "action" => BpmnKind.ManualTask,
                _ => throw new InvalidDataException(node.Kind),
            };
            var name = kind switch
            {
                BpmnKind.End => node.Outcome is { } outcome ? names.GetValueOrDefault(outcome)?.Name ?? outcome : "終了",
                BpmnKind.ManualTask => node.FormatDisplayName(),
                _ => node.Name ?? "",
            };
            view.Process.Nodes.Add(new() { Id = view.Node(node.Id), Lane = view.Lane(task.Actor), Name = name,
                Kind = kind, Documentation = node.Description });
        }
        view.AddLanes(context.Model);
        foreach (var tr in process.Transitions)
            view.AddFlow(tr.Id, view.Node(tr.From), view.Node(tr.To), tr.Guard ?? "", covered);
        return view;
    }

    internal static Projection Business(ModelAnalysisContext context, BusinessUseCase useCase, IReadOnlySet<string>? covered = null)
    {
        var model = context.Model;
        var view = new Projection(model, $"uc_{useCase.Id}", useCase.Name, useCase.Summary, $"use-cases/{useCase.Id}");
        var incoming = useCase.Transitions.ToLookup(t => t.To);
        var outgoing = useCase.Transitions.ToLookup(t => t.From);
        var tasks = useCase.Nodes.Where(n => n.Task is not null).ToDictionary(n => n.Id, n => context.TasksById[n.Task!]);
        var actors = tasks.ToDictionary(pair => pair.Key, pair => pair.Value.Actor);
        var splits = new HashSet<string>(StringComparer.Ordinal);
        var merges = new HashSet<string>(StringComparer.Ordinal);

        foreach (var n in useCase.Nodes)
        {
            var actor = actors.GetValueOrDefault(n.Id)
                ?? incoming[n.Id].Select(t => actors.GetValueOrDefault(t.From)).FirstOrDefault(a => a is not null)
                ?? outgoing[n.Id].Select(t => actors.GetValueOrDefault(t.To)).FirstOrDefault(a => a is not null)
                ?? model.Actors.FirstOrDefault()?.Id ?? "default";
            actors[n.Id] = actor;
            var lane = view.Lane(actor);
            var node = new BpmnNode { Id = view.Node(n.Id), Lane = lane, Name = n.Name ?? "" };
            view.Process.Nodes.Add(node);
            if (tasks.TryGetValue(n.Id, out var task))
            {
                node.Name = task.Name;
                node.Documentation = task.Summary;
                node.Kind = task.Kind switch
                {
                    "manual" when task.Process is not null => BpmnKind.CallActivity,
                    "manual" => BpmnKind.ManualTask,
                    "user" => BpmnKind.UserTask,
                    "service" => BpmnKind.ServiceTask,
                    _ => BpmnKind.Task,
                };
                if (node.Kind == BpmnKind.CallActivity)
                {
                    node.CalledElement = $"manual_{task.Id}_process";
                    view.Links[node.Id] = new($"#/business/tasks/{task.Id}", $"{task.Name} の独立プロセスを開く");
                }
                else if (context.SystemUseCaseByTaskId.TryGetValue(task.Id, out var system))
                    view.Links[node.Id] = new($"#/systems/{system.SystemId}/use-cases/{system.Id}", $"{task.Name} のシステム詳細を開く");
                if (task.Outcomes.Count > 1)
                {
                    splits.Add(n.Id);
                    view.AddGateway(n.Id, lane, before: false, outgoing[n.Id].Select(t => t.Id), covered);
                }
            }
            else
            {
                node.Kind = n.Kind switch
                {
                    "start" => BpmnKind.Start, "end" => BpmnKind.End,
                    "fork" or "join" => BpmnKind.Parallel,
                    _ => throw new InvalidDataException(n.Kind),
                };
                if (n.Terminate) node.Event = BpmnEvent.Terminate;
                // A bizspec fork fires on each arrival. A parallel gateway with several inputs would wait for all of them.
                if (n.Kind == "fork" && incoming[n.Id].Count() > 1)
                {
                    merges.Add(n.Id);
                    view.AddGateway(n.Id, lane, before: true, incoming[n.Id].Select(t => t.Id), covered);
                }
            }
        }
        view.AddLanes(model);
        foreach (var tr in useCase.Transitions)
        {
            var split = splits.Contains(tr.From);
            var label = split ? tasks[tr.From].Outcomes.FirstOrDefault(o => o.Id == tr.Outcome)?.Name ?? tr.Outcome ?? "" : "";
            view.AddFlow(tr.Id, split ? view.Gateway(tr.From) : view.Node(tr.From),
                merges.Contains(tr.To) ? view.Gateway(tr.To) : view.Node(tr.To), label, covered);
        }
        return view;
    }
}
