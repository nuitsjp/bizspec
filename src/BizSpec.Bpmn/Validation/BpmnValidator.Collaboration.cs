namespace BizSpec.Bpmn;

internal sealed partial class BpmnValidation
{
    private void CheckCollaboration(BpmnCollaboration collaboration, IReadOnlyList<BpmnDiagram> diagrams)
    {
        foreach (var participant in collaboration.Participants)
        {
            if (participant.ProcessRef is not null)
                CheckReference(participant, participant.ProcessRef, model.Processes, "参加者のプロセス");
        }
        foreach (var artifact in collaboration.Artifacts)
        {
            if (!artifact.IsArtifact || artifact.Lane is not null)
                Issue(artifact, "コラボレーションにはレーンに属さない注釈とグループだけを成果物として置けます。");
            CheckNode(artifact);
        }

        // BPMN §9.3 allows one internal process without a visible pool boundary.
        // Some interchange documents depict its nodes directly on the collaboration plane.
        var shown = diagrams.Where(d => d.Root == collaboration.Id)
            .SelectMany(d => d.Shapes).Select(s => s.Element).ToHashSet();
        BpmnProcess? internalProcess = null;
        var messages = collaboration.Flows.Where(f => f.Kind == BpmnFlowKind.Message).ToList();
        foreach (var flow in collaboration.Flows)
        {
            CheckFlow(flow);
            if (flow.Kind == BpmnFlowKind.Association)
                continue;
            if (flow.Kind != BpmnFlowKind.Message)
            {
                Issue(flow, "コラボレーションに置けるのはメッセージフローと関連だけです。");
                continue;
            }
            var sender = ParticipantOf(flow.From, true);
            var receiver = ParticipantOf(flow.To, false);
            if (sender is null)
                Issue(flow, $"メッセージの送信元「{flow.From}」はこのコラボレーションに属する参加者か、送信できる作業またはイベントを指定してください。");
            if (receiver is null)
                Issue(flow, $"メッセージの受信先「{flow.To}」はこのコラボレーションに属する参加者か、受信できる作業またはイベントを指定してください。");
            if (sender is not null && sender == receiver)
                Issue(flow, "メッセージフローは異なる参加者の間に接続してください。");
            if (sender is not null && receiver is not null)
            {
                var from = (Resolve(flow.From) as BpmnNode)?.Reference;
                var to = (Resolve(flow.To) as BpmnNode)?.Reference;
                var message = flow.MessageRef ?? from ?? to;
                if (from is not null && from != message || to is not null && to != message)
                    Issue(flow, "送信元、受信先、メッセージフローで異なるメッセージを参照しています。");
            }
        }

        // BPMN 10.5.3–4: multiple outgoing messages from an end event require a Multiple event.
        foreach (var group in messages.GroupBy(f => f.From))
            if (group.Count() > 1 && Resolve(group.Key) is BpmnNode { Kind: BpmnKind.Throw or BpmnKind.End } source)
                Issue(source, "このイベントから送信できるメッセージフローは1本までです。");
        foreach (var group in messages.GroupBy(f => f.To))
            if (group.Count() > 1 && Resolve(group.Key) is BpmnNode { Kind: BpmnKind.Catch or BpmnKind.Boundary } target)
                Issue(target, "このイベントで受信できるメッセージフローは1本までです。");

        BpmnElement? ParticipantOf(string id, bool sending)
        {
            if (Resolve(id) is BpmnParticipant participant)
                return collaboration.Participants.Contains(participant) ? participant : null;
            if (Resolve(id) is not BpmnNode node || !rootProcesses.TryGetValue(node, out var process))
                return null;
            var allowed = node.Kind switch
            {
                BpmnKind.Start or BpmnKind.Catch or BpmnKind.Boundary => !sending && node.Event == BpmnEvent.Message,
                BpmnKind.Throw or BpmnKind.End => sending && node.Event == BpmnEvent.Message,
                BpmnKind.SendTask => sending,
                BpmnKind.ReceiveTask => !sending,
                _ => node.IsActivity
            };
            if (!allowed) return null;
            if (collaboration.Participants.FirstOrDefault(p => p.ProcessRef == process.Id) is { } pool) return pool;
            if (!shown.Contains(id)) return null;
            internalProcess ??= process;
            return process == internalProcess ? process : null;
        }
    }
}
