namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnValidationTests
{
    [Fact]
    public void RejectsOptionsOnIncompatibleNodeKinds()
    {
        BpmnNode[] invalid =
        [
            new() { Id = "unknownKind", Kind = (BpmnKind)999 },
            new() { Id = "loopOnData", Kind = BpmnKind.DataObject, Loop = BpmnLoop.Standard },
            new() { Id = "unknownLoop", Kind = BpmnKind.Task, Loop = (BpmnLoop)999 },
            new() { Id = "calledTask", Kind = BpmnKind.Task, CalledElement = "other" },
            new() { Id = "taskBody", Kind = BpmnKind.Task, Body = new() },
            new() { Id = "attachment", Kind = BpmnKind.Task, AttachedTo = "other" },
            new() { Id = "nonInterruptingTask", Kind = BpmnKind.Task, CancelActivity = false },
            new() { Id = "instantiate", Kind = BpmnKind.Task, Instantiate = true },
            new() { Id = "parallelEvents", Kind = BpmnKind.Task, ParallelEvents = true },
            new() { Id = "missingDefault", Kind = BpmnKind.Task, DefaultFlow = "missing" },
            new() { Id = "unexpectedEvent", Kind = BpmnKind.Task, Event = BpmnEvent.Message },
            new() { Id = "unexpectedTimer", Kind = BpmnKind.Task, Timer = BpmnTimer.Date },
            new() { Id = "invalidTimer", Kind = BpmnKind.Task, Timer = (BpmnTimer)999 },
            new() { Id = "unexpectedExpression", Kind = BpmnKind.Task, Expression = "unexpected" },
        ];

        var issues = BpmnValidator.Validate(Model(invalid));
        Assert.Equal(invalid.Select(node => node.Id).Order(), issues.Select(issue => issue.Element).Distinct().Order());
    }

    [Fact]
    public void OnlyCallableTaskDefinitionsCanSpecifyTheirSupportedImplementation()
    {
        var model = Model(Node("work", BpmnKind.Task));
        model.GlobalTasks =
        [
            new() { Id = "illegalKind", Kind = BpmnKind.ServiceTask },
            new() { Id = "manual", Kind = BpmnKind.ManualTask, Implementation = "##WebService" },
            new() { Id = "user", Kind = BpmnKind.UserTask, Implementation = "##WebService" },
        ];
        Assert.Equal(["illegalKind", "manual"], BpmnValidator.Validate(model).Select(i => i.Element));
    }

    [Fact]
    public void EmptyLabelBoundsRequireAnUnnamedFlowAndNonnegativeCoordinates()
    {
        var model = Model(Node("a", BpmnKind.Task), Node("b", BpmnKind.Task));
        var flow = Flow("route", "a", "b");
        model.Processes[0].Flows.Add(flow);
        var document = BpmnAutoLayout.CreateAll(model);
        var edges = Assert.Single(document.Diagrams).Edges;
        edges[0] = edges[0] with { Label = new(10, 20, 40, 0), LabelVisible = true };
        Assert.Empty(BpmnValidator.Validate(document));
        flow.Name = "次へ";
        Assert.Contains(BpmnValidator.Validate(document), i => i.Element == "route" && i.Message.Contains("ラベル"));
        flow.Name = "";
        edges[0] = edges[0] with { Label = new(-1, 20, 40, 0) };
        Assert.Contains(BpmnValidator.Validate(document), i => i.Element == "route" && i.Message.Contains("ラベル"));
    }

    [Fact]
    public void ProcessDataCannotEnterAnInputOrLeaveAnOutputAndNeedsAKnownType()
    {
        var input = Node("incoming", BpmnKind.DataInput);
        input.ItemSubjectRef = "unknown";
        var model = Model(input, Node("outgoing", BpmnKind.DataOutput), Node("activity", BpmnKind.Task));
        model.Processes[0].Flows.Add(Flow("fromOutput", "outgoing", "activity", BpmnFlowKind.DataAssociation));
        model.Processes[0].Flows.Add(Flow("toInput", "activity", "incoming", BpmnFlowKind.DataAssociation));
        var issues = BpmnValidator.Validate(model);
        Assert.Contains(issues, issue => issue.Element == "incoming" && issue.Message.Contains("unknown"));
        Assert.Contains(issues, issue => issue.Element == "fromOutput" && issue.Message.Contains("向き"));
        Assert.Contains(issues, issue => issue.Element == "toInput" && issue.Message.Contains("向き"));
    }

    [Fact]
    public void RejectsDiagramMarkersAndReferencesOnTheWrongElements()
    {
        var model = Model(Node("a", BpmnKind.Task), Node("b", BpmnKind.Task));
        model.Processes[0].Flows.Add(Flow("route", "a", "b"));
        var document = BpmnAutoLayout.CreateAll(model);
        var diagram = Assert.Single(document.Diagrams);
        diagram.Shapes[0] = diagram.Shapes[0] with { MarkerVisible = true };
        diagram.Edges[0] = diagram.Edges[0] with
        {
            MessageVisibleKind = BpmnMessageVisibleKind.Initiating,
            SourceElement = "missingSource", TargetElement = "missingTarget"
        };
        var issues = BpmnValidator.Validate(document);
        Assert.Contains(issues, issue => issue.Element == diagram.Shapes[0].Element && issue.Message.Contains("マーカー"));
        Assert.Contains(issues, issue => issue.Element == "route" && issue.Message.Contains("封筒"));
        Assert.Contains(issues, issue => issue.Element == "route" && issue.Message.Contains("missingSource"));
        Assert.Contains(issues, issue => issue.Element == "route" && issue.Message.Contains("missingTarget"));
    }
}
