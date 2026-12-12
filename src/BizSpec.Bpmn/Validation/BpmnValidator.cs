using System.Xml;

namespace BizSpec.Bpmn;

public sealed record BpmnIssue(string Element, string Message);

public static class BpmnValidator
{
    public static IReadOnlyList<BpmnIssue> Validate(BpmnModel model) =>
        new BpmnValidation(model).Run([]);

    public static IReadOnlyList<BpmnIssue> Validate(BpmnDocument document) =>
        new BpmnValidation(document.Model).Run(document.Diagrams);
}

internal sealed partial class BpmnValidation(BpmnModel model)
{
    private readonly List<BpmnIssue> issues = [];
    private readonly Dictionary<string, BpmnElement> elements = [];
    private readonly Dictionary<BpmnNode, BpmnProcess> rootProcesses = [];

    public IReadOnlyList<BpmnIssue> Run(IReadOnlyList<BpmnDiagram> diagrams)
    {
        var ids = new HashSet<string>();
        foreach (var element in model.Elements())
        {
            CheckId(element.Id, ids);
            if (!string.IsNullOrEmpty(element.Id))
                elements.TryAdd(element.Id, element);
        }
        if (string.IsNullOrWhiteSpace(model.TargetNamespace))
            Issue(model, "対象名前空間を指定してください。");

        foreach (var store in model.DataStores)
            if (store.ItemSubjectRef is { } item) CheckReference(store, item, model.ItemDefinitions, "データ型");
        foreach (var task in model.GlobalTasks)
        {
            if (task.Kind is not (BpmnKind.Task or BpmnKind.UserTask or BpmnKind.ManualTask))
                Issue(task, "グローバルタスクにはタスク、ユーザータスク、マニュアルタスクを指定してください。");
            if (task.Implementation is not null && task.Kind != BpmnKind.UserTask)
                Issue(task, "実装方法を指定できるのはグローバルユーザータスクだけです。");
        }
        foreach (var process in model.Processes)
            CheckProcess(process, process, process, []);
        foreach (var collaboration in model.Collaborations)
            CheckCollaboration(collaboration, diagrams);
        foreach (var diagram in diagrams)
        {
            CheckId(diagram.Id, ids);
            CheckDiagram(diagram);
        }
        return issues;
    }

    private void CheckId(string id, HashSet<string> ids)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            issues.Add(new(id, "要素の ID を指定してください。"));
            return;
        }
        try
        {
            XmlConvert.VerifyNCName(id);
        }
        catch (XmlException)
        {
            issues.Add(new(id, $"ID「{id}」は XML の NCName として使用できません。"));
        }
        if (!ids.Add(id))
            issues.Add(new(id, $"ID「{id}」が文書内で重複しています。"));
    }

    private void Issue(BpmnElement element, string message) => issues.Add(new(element.Id, message));

    private BpmnElement? Resolve(string? id) => id is null ? null : elements.GetValueOrDefault(id);

    private void CheckReference(BpmnElement source, string? reference, IEnumerable<BpmnElement> candidates, string kind)
    {
        if (reference is null || !candidates.Any(element => element.Id == reference))
            Issue(source, $"参照先「{reference}」に該当する{kind}がありません。");
    }

    private static bool IsFlowNode(BpmnNode node) => node.IsActivity || node.IsEvent || node.IsGateway;

    private void CheckNode(BpmnNode node)
    {
        if (!Enum.IsDefined(node.Kind))
            Issue(node, "ノードの種類が不正です。");
        if (!node.IsData && (node.DataState is not null || node.ItemSubjectRef is not null))
            Issue(node, "データ型と状態を指定できるのはデータ要素だけです。");
        if (node.ItemSubjectRef is { } item) CheckReference(node, item, model.ItemDefinitions, "データ型");
        if (node.IsCollection && !node.IsProcessPort && node.Kind != BpmnKind.DataObject)
            Issue(node, "コレクションを指定できるのはデータオブジェクト、データ入力、データ出力です。");
        if (!Enum.IsDefined(node.Loop) || node.Loop != BpmnLoop.None && !node.IsActivity)
            Issue(node, "ループはアクティビティにだけ指定できます。");
        if (node.Kind == BpmnKind.CallActivity && node.CalledElement is not null)
            CheckReference(node, node.CalledElement, model.Processes.Cast<BpmnElement>().Concat(model.GlobalTasks),
                "呼び出し先のプロセスまたはグローバルタスク");
        else if (node.CalledElement is not null)
            Issue(node, "呼び出し先を指定できるのはコールアクティビティだけです。");
        if (node.Kind == BpmnKind.SubProcess && node.Body is null)
            Issue(node, "サブプロセスの内容を指定してください。");
        if (node.Kind != BpmnKind.SubProcess && node.Body is not null)
            Issue(node, "サブプロセス以外には内部プロセスを指定できません。");
        if (node.Kind != BpmnKind.Boundary && (node.AttachedTo is not null || !node.CancelActivity))
            Issue(node, "取り付け先や中断の有無を指定できるのは境界イベントだけです。");
        if (node.Instantiate && node.Kind is not (BpmnKind.ReceiveTask or BpmnKind.EventBased))
            Issue(node, "プロセスを開始できるのは受信タスクとイベントベースゲートウェイです。");
        if (node.ParallelEvents && (node.Kind != BpmnKind.EventBased || !node.Instantiate))
            Issue(node, "並列イベントを指定するには、イベントベースゲートウェイでプロセスの開始を有効にしてください。");
        if (node.DefaultFlow is not null && !node.IsActivity && node.Kind is not (BpmnKind.Exclusive or BpmnKind.Inclusive))
            Issue(node, "既定フローを指定できるのはアクティビティ、排他ゲートウェイ、包括ゲートウェイです。");
        if (!node.IsEvent && node.Event != BpmnEvent.None)
            Issue(node, "イベント以外にイベントの種類は指定できません。");
        if (!Enum.IsDefined(node.Timer) || node.Timer != BpmnTimer.Duration && node.Event != BpmnEvent.Timer)
            Issue(node, "タイマーの種類はタイマーイベントにだけ指定できます。");
        if (node.Event == BpmnEvent.Link && string.IsNullOrWhiteSpace(node.Expression))
            Issue(node, "リンク名を指定してください。");
        // A descriptive model may contain an empty <condition/> before its expression is defined.
        if (node.Event == BpmnEvent.Conditional && node.Expression is null)
            Issue(node, "条件イベントの条件式を指定してください。");
        if (node.Expression is not null && node.Event is not (BpmnEvent.Timer or BpmnEvent.Conditional or BpmnEvent.Link))
            Issue(node, "式を指定できるのはタイマー、条件、リンクイベントです。");

        switch (node.Kind)
        {
            case BpmnKind.Group:
                CheckReference(node, node.Reference, model.Categories.SelectMany(c => c.Values), "カテゴリ値");
                break;
            case BpmnKind.DataStore:
                CheckReference(node, node.Reference, model.DataStores, "データストア");
                break;
            case BpmnKind.DataObjectReference:
                // Data objects are resolved in the process in which they are visible.
                break;
            case BpmnKind.SendTask or BpmnKind.ReceiveTask when node.Reference is not null:
                CheckReference(node, node.Reference, model.Messages, "メッセージ");
                break;
            default:
                if (node.Reference is not null)
                    CheckEventReference(node);
                break;
        }
    }

    private void CheckEventReference(BpmnNode node)
    {
        switch (node.Event)
        {
            case BpmnEvent.Message:
                CheckReference(node, node.Reference, model.Messages, "メッセージ");
                break;
            case BpmnEvent.Signal:
                CheckReference(node, node.Reference, model.Signals, "シグナル");
                break;
            case BpmnEvent.Error:
                CheckReference(node, node.Reference, model.Errors, "エラー");
                break;
            case BpmnEvent.Escalation:
                CheckReference(node, node.Reference, model.Escalations, "エスカレーション");
                break;
            default:
                Issue(node, "この種類のノードには参照先を指定できません。");
                break;
        }
    }

    private void CheckFlow(BpmnFlow flow)
    {
        if (flow.Condition is not null && flow.Kind != BpmnFlowKind.Sequence)
            Issue(flow, "条件式はシーケンスフローにだけ指定できます。");
        if (flow.MessageRef is not null)
        {
            if (flow.Kind == BpmnFlowKind.Message)
                CheckReference(flow, flow.MessageRef, model.Messages, "メッセージ");
            else
                Issue(flow, "メッセージを指定できるのはメッセージフローだけです。");
        }
        if (!Enum.IsDefined(flow.Direction) || flow.Direction != BpmnDirection.None && flow.Kind != BpmnFlowKind.Association)
            Issue(flow, "関連の向きは通常の関連にだけ指定できます。");
        if (flow.Kind == BpmnFlowKind.Association)
        {
            // Associations can also point to connectors, e.g. an annotation on a sequence flow.
            if (Resolve(flow.From) is null or BpmnModel)
                Issue(flow, $"関連の始点「{flow.From}」が見つかりません。");
            if (Resolve(flow.To) is null or BpmnModel)
                Issue(flow, $"関連の終点「{flow.To}」が見つかりません。");
        }
    }
}
