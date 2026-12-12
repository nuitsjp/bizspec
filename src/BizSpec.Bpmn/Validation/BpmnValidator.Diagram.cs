namespace BizSpec.Bpmn;

internal sealed partial class BpmnValidation
{
    private void CheckDiagram(BpmnDiagram diagram)
    {
        if (Resolve(diagram.Root) is not (BpmnProcess or BpmnCollaboration or BpmnNode { Kind: BpmnKind.SubProcess }))
            issues.Add(new(diagram.Id, $"図のルート「{diagram.Root}」にはプロセス、サブプロセス、コラボレーションを指定してください。"));

        var shown = new HashSet<string>();
        foreach (var shape in diagram.Shapes)
        {
            var element = Resolve(shape.Element);
            if (element is not (BpmnParticipant or BpmnLane or BpmnNode))
                issues.Add(new(diagram.Id, $"図形が参照する要素「{shape.Element}」がないか、図形として表示できません。"));
            if (shape.MarkerVisible is not null && element is not BpmnNode { Kind: BpmnKind.Exclusive })
                issues.Add(new(shape.Element, "マーカーの有無を指定できるのは排他ゲートウェイだけです。"));
            CheckDepiction(shape.Element, shape.Label);
            if (!ValidBounds(shape.Bounds))
                issues.Add(new(shape.Element, "図形の座標または大きさが不正です。"));
        }
        foreach (var edge in diagram.Edges)
        {
            if (Resolve(edge.Element) is not BpmnFlow)
                issues.Add(new(diagram.Id, $"線が参照するフローまたは関連「{edge.Element}」がありません。"));
            else if (edge.MessageVisibleKind is not null && Resolve(edge.Element) is not BpmnFlow { Kind: BpmnFlowKind.Message })
                issues.Add(new(edge.Element, "封筒の記号はメッセージフローにだけ指定できます。"));
            CheckDepiction(edge.Element, edge.Label);
            if (edge.Points.Count < 2 || edge.Points.Any(p => !ValidPosition(p.X, p.Y)))
                issues.Add(new(edge.Element, "線の経路には原点から右下の有限な座標を2点以上指定してください。"));
        }
        foreach (var edge in diagram.Edges)
        {
            if (edge.SourceElement is { } start && !shown.Contains(start))
                issues.Add(new(edge.Element, $"線の始点「{start}」が図「{diagram.Id}」にありません。"));
            if (edge.TargetElement is { } end && !shown.Contains(end))
                issues.Add(new(edge.Element, $"線の終点「{end}」が図「{diagram.Id}」にありません。"));
        }

        void CheckDepiction(string id, BpmnBounds? label)
        {
            if (!shown.Add(id))
                issues.Add(new(id, $"図「{diagram.Id}」で同じ要素を複数回表示しています。"));
            // Editors can serialize a zero-height label for an unnamed flow.
            var empty = Resolve(id) is BpmnFlow { Name.Length: 0, MessageRef: null };
            if (label is { } bounds && !ValidBounds(bounds, empty))
                issues.Add(new(id, "ラベルの座標または大きさが不正です。"));
        }
    }

    private static bool ValidBounds(BpmnBounds bounds, bool allowEmpty = false) =>
        ValidPosition(bounds.X, bounds.Y) &&
        (allowEmpty ? bounds.Width >= 0 && bounds.Height >= 0 : bounds.Width > 0 && bounds.Height > 0) &&
        double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom);

    private static bool ValidPosition(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) && x >= 0 && y >= 0;
}
