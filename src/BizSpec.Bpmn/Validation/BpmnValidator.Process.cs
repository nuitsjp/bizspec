namespace BizSpec.Bpmn;

internal sealed partial class BpmnValidation
{
    private void CheckProcess(BpmnProcess process, BpmnElement owner, BpmnProcess root, HashSet<string> parentData)
    {
        var lanes = LaneIds(process.Lanes).ToHashSet();
        var nodes = process.Nodes.ToLookup(n => n.Id);
        var data = new HashSet<string>(parentData);
        data.UnionWith(process.Nodes.Where(n => n.IsData).Select(n => n.Id));
        var sequences = process.Flows.Where(f => f.Kind == BpmnFlowKind.Sequence).ToList();
        var incoming = sequences.ToLookup(f => f.To);
        var outgoing = sequences.ToLookup(f => f.From);
        var attached = process.Nodes.Where(n => n.Kind == BpmnKind.Boundary).ToLookup(n => n.AttachedTo);

        // BPMN 10.5.2–3: start and end may both be implicit, independently at each level.
        if (process.Nodes.Any(n => n.Kind == BpmnKind.Start) != process.Nodes.Any(n => n.Kind == BpmnKind.End))
            Issue(owner, "開始イベントと終了イベントは同じ階層に両方を置くか、両方を省略してください。");

        foreach (var node in process.Nodes)
        {
            rootProcesses[node] = root;
            CheckNode(node);
            if (node.IsProcessPort && owner is BpmnNode)
                Issue(node, "データ入力とデータ出力は最上位のプロセスに定義してください。");
            if (node.Lane is not null && (!lanes.Contains(node.Lane) || !IsFlowNode(node)))
                Issue(node, $"レーン「{node.Lane}」に所属できるのは同じ階層のアクティビティ、イベント、ゲートウェイです。");
            if (node.Kind == BpmnKind.DataObjectReference &&
                (node.Reference is null || !data.Contains(node.Reference) || Resolve(node.Reference) is not BpmnNode { Kind: BpmnKind.DataObject }))
                Issue(node, $"参照できる範囲にデータオブジェクト「{node.Reference}」がありません。");
            if (node.Kind == BpmnKind.Boundary && (node.AttachedTo is null || !nodes[node.AttachedTo].Any(n => n.IsActivity)))
                Issue(node, $"境界イベントの取り付け先「{node.AttachedTo}」には同じ階層のアクティビティを指定してください。");
            if (node.DefaultFlow is not null && !outgoing[node.Id].Any(f => f.Id == node.DefaultFlow))
                Issue(node, $"既定フロー「{node.DefaultFlow}」にはこの節点から出るシーケンスフローを指定してください。");
            var inputCount = incoming[node.Id].Count();
            var outputCount = outgoing[node.Id].Count();
            if (node.IsEvent)
                CheckEvent(node, owner is BpmnNode, inputCount, outputCount);
            if (node.Instantiate && inputCount != 0)
                Issue(node, "プロセスを開始するノードにシーケンスフローは入れられません。");
            if (node.Kind == BpmnKind.EventBased)
                CheckEventGateway(node, outgoing[node.Id], nodes, incoming, attached);
            else if (node.IsGateway && inputCount < 2 && outputCount < 2)
                Issue(node, "ゲートウェイは複数のシーケンスフローを合流または分岐させてください。");
            if (node.Body is not null)
                CheckProcess(node.Body, node, root, data);
        }
        CheckLinks(process);
        // BPMN 10.5.6: an interrupting handler excludes other handlers for the same declaration.
        var declarations = process.Nodes.Where(n => n.Kind == BpmnKind.Boundary && n.Reference is not null)
            .GroupBy(n => (n.AttachedTo, n.Event, n.Reference));
        foreach (var handlers in declarations)
        {
            if (handlers.Count() > 1 && handlers.FirstOrDefault(n => n.CancelActivity) is { } interrupting)
                Issue(interrupting, $"イベント「{interrupting.Reference}」で作業を中断する場合、同じ作業のほかの境界イベントでこのイベントを受け取れません。");
        }

        foreach (var flow in process.Flows)
        {
            CheckFlow(flow);
            switch (flow.Kind)
            {
                case BpmnFlowKind.Sequence:
                    var source = nodes[flow.From].FirstOrDefault();
                    if (source is null || !IsFlowNode(source))
                        Issue(flow, $"シーケンスフローの始点「{flow.From}」は同じ階層のフローノードを指定してください。");
                    if (!nodes[flow.To].Any(IsFlowNode))
                        Issue(flow, $"シーケンスフローの終点「{flow.To}」は同じ階層のフローノードを指定してください。");
                    if (flow.Condition is not null && source?.IsActivity != true && source?.Kind is not (BpmnKind.Exclusive or BpmnKind.Inclusive))
                        Issue(flow, "条件式を指定できるのはアクティビティ、排他ゲートウェイ、包括ゲートウェイから出るフローです。");
                    break;
                case BpmnFlowKind.DataAssociation:
                    // BPMN 10.4.1: catch events produce data and throw events consume it.
                    var input = data.Contains(flow.From) && Resolve(flow.From) is not BpmnNode { Kind: BpmnKind.DataOutput } &&
                        nodes[flow.To].Any(n => n.IsActivity || n.Kind is BpmnKind.Throw or BpmnKind.End);
                    var output = data.Contains(flow.To) && Resolve(flow.To) is not BpmnNode { Kind: BpmnKind.DataInput } &&
                        nodes[flow.From].Any(n => n.IsActivity || n.Kind is BpmnKind.Start or BpmnKind.Catch or BpmnKind.Boundary);
                    if (!input && !output)
                        Issue(flow, $"データ関連「{flow.From}」から「{flow.To}」の端点または向きが不正です。データの入力先はアクティビティか送出イベント、出力元はアクティビティか捕捉イベントです。");
                    break;
                case BpmnFlowKind.Association:
                    break;
                default:
                    Issue(flow, "プロセス内にはシーケンスフロー、関連、データ関連だけを置けます。");
                    break;
            }
        }
    }

    private static IEnumerable<string> LaneIds(IEnumerable<BpmnLane> lanes)
    {
        foreach (var lane in lanes)
        {
            yield return lane.Id;
            foreach (var child in LaneIds(lane.Children))
                yield return child;
        }
    }

    private void CheckEvent(BpmnNode node, bool embedded, int incoming, int outgoing)
    {
        // BPMN Tables 2.1 and 2.2, restricted by the event's position in the process.
        var allowed = node.Kind switch
        {
            BpmnKind.Start when embedded => node.Event == BpmnEvent.None,
            BpmnKind.Start => node.Event is BpmnEvent.None or BpmnEvent.Message or BpmnEvent.Timer
                or BpmnEvent.Signal or BpmnEvent.Conditional,
            BpmnKind.End => node.Event is BpmnEvent.None or BpmnEvent.Message or BpmnEvent.Terminate
                or BpmnEvent.Signal or BpmnEvent.Error or BpmnEvent.Escalation,
            BpmnKind.Catch => node.Event is BpmnEvent.Message or BpmnEvent.Timer or BpmnEvent.Conditional
                or BpmnEvent.Signal or BpmnEvent.Link,
            BpmnKind.Throw => node.Event is BpmnEvent.Message or BpmnEvent.Signal or BpmnEvent.Link or BpmnEvent.Escalation,
            BpmnKind.Boundary => node.Event switch
            {
                BpmnEvent.Message or BpmnEvent.Timer or BpmnEvent.Signal or BpmnEvent.Conditional or BpmnEvent.Escalation => true,
                BpmnEvent.Error => node.CancelActivity,
                _ => false
            },
            _ => false
        };
        if (!allowed)
            Issue(node, node.Kind switch
            {
                BpmnKind.Start when embedded => "埋め込みサブプロセスの開始イベントにはトリガーを指定できません。",
                BpmnKind.Boundary when node.Event == BpmnEvent.Error => "エラー境界イベントは作業を中断する設定にしてください。",
                _ => $"イベント「{node.Event}」はこの位置では使用できません。"
            });

        var needsInput = node.Kind is not (BpmnKind.Start or BpmnKind.Boundary) &&
            !(node.Kind == BpmnKind.Catch && node.Event == BpmnEvent.Link);
        var needsOutput = node.Kind != BpmnKind.End &&
            !(node.Kind == BpmnKind.Throw && node.Event == BpmnEvent.Link);
        if (needsInput != (incoming > 0))
            Issue(node, needsInput ? "このイベントには入るシーケンスフローが必要です。" : "このイベントにシーケンスフローは入れられません。");
        if (needsOutput != (outgoing > 0))
            Issue(node, needsOutput ? "このイベントから出るシーケンスフローが必要です。" : "このイベントからシーケンスフローは出せません。");
    }

    private void CheckLinks(BpmnProcess process)
    {
        foreach (var group in process.Nodes.Where(n => n.Event == BpmnEvent.Link).GroupBy(n => n.Expression))
        {
            var catchCount = group.Count(n => n.Kind == BpmnKind.Catch);
            if (catchCount != 1 || !group.Any(n => n.Kind == BpmnKind.Throw))
                Issue(group.First(), $"リンク「{group.Key}」には同じ階層に捕捉イベントを1件、送出イベントを1件以上置いてください。");
        }
    }

    // BPMN 10.6.6: validate the gateway and the waiting nodes as one configuration.
    private void CheckEventGateway(BpmnNode gateway, IEnumerable<BpmnFlow> outputs,
        ILookup<string, BpmnNode> nodes, ILookup<string, BpmnFlow> incoming, ILookup<string?, BpmnNode> attached)
    {
        if (outputs.Count() < 2)
            Issue(gateway, "イベントベースゲートウェイには2本以上の出力が必要です。");
        var hasReceiveTask = false;
        var hasMessageEvent = false;
        foreach (var flow in outputs)
        {
            var target = nodes[flow.To].FirstOrDefault();
            if (target is null)
                continue;
            if (incoming[target.Id].Count() != 1)
                Issue(target, "イベントベースゲートウェイの分岐先には、ほかのシーケンスフローを接続できません。");
            if (target.Kind == BpmnKind.ReceiveTask)
            {
                hasReceiveTask = true;
                if (attached.Contains(target.Id))
                    Issue(target, "イベントベースゲートウェイの直後の受信タスクに境界イベントは取り付けられません。");
            }
            else if (target.Kind == BpmnKind.Catch &&
                target.Event is BpmnEvent.Message or BpmnEvent.Timer or BpmnEvent.Signal or BpmnEvent.Conditional)
                hasMessageEvent |= target.Event == BpmnEvent.Message;
            else
                Issue(flow, "イベントベースゲートウェイの分岐先は受信タスクか、メッセージ、タイマー、シグナル、条件の中間捕捉イベントを指定してください。");
        }
        if (hasReceiveTask && hasMessageEvent)
            Issue(gateway, "同じイベントベースゲートウェイの分岐先に受信タスクとメッセージ捕捉イベントは混在できません。");
    }
}
