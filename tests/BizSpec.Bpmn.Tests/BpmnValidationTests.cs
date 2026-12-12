namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnValidationTests
{
    private static BpmnNode Node(string id, BpmnKind kind, BpmnEvent trigger = BpmnEvent.None) =>
        new() { Id = id, Kind = kind, Event = trigger };

    private static BpmnFlow Flow(string id, string from, string to, BpmnFlowKind kind = BpmnFlowKind.Sequence) =>
        new() { Id = id, From = from, To = to, Kind = kind };

    private static BpmnModel Model(params BpmnNode[] nodes) =>
        new() { Id = "definitions", Processes = [new() { Id = "process", Nodes = [.. nodes] }] };

    private static void HasIssue(BpmnModel model, string id) =>
        Assert.Contains(BpmnValidator.Validate(model), issue => issue.Element == id && issue.Message.Length > 0);

    [Fact]
    public void ValidatesDocumentWideIdsIncludingNestedLaneSetsAndCategoryValues()
    {
        var model = Model(Node("照合_1", BpmnKind.ManualTask));
        var process = model.Processes[0];
        process.LaneSetId = "lanes";
        process.Lanes = [new() { Id = "branch", ChildLaneSetId = "branches", Children = [new() { Id = "staff" }] }];
        process.Nodes[0].Lane = "staff";
        model.Categories = [new() { Id = "category", Values = [new() { Id = "value" }] }];
        Assert.Empty(BpmnValidator.Validate(model));

        model.Categories[0].Values[0].Id = "branches";
        model.Signals = [new() { Id = "lanes" }];
        model.Errors = [new() { Id = "照合_1" }];
        var issues = BpmnValidator.Validate(model);
        Assert.Equal(["branches", "lanes", "照合_1"], issues.Select(i => i.Element).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1bad")]
    [InlineData("has space")]
    [InlineData("name:bad")]
    public void RejectsInvalidXmlIds(string id) => HasIssue(Model(Node(id, BpmnKind.Task)), id);

    [Fact]
    public void ChecksNodeSpecificFieldsAndTypedReferences()
    {
        var task = Node("task", BpmnKind.ManualTask);
        var call = Node("call", BpmnKind.CallActivity);
        var sender = Node("send", BpmnKind.SendTask);
        var group = Node("group", BpmnKind.Group);
        var store = Node("store", BpmnKind.DataStore);
        var model = Model(task, call, sender, group, store);
        model.Categories = [new() { Id = "category", Values = [new() { Id = "value" }] }];
        model.DataStores = [new() { Id = "orders" }];
        model.Messages = [new() { Id = "request" }];
        model.Processes.Add(new() { Id = "child" });
        call.CalledElement = "child";
        sender.Reference = "request";
        store.Reference = "orders";
        group.Reference = "value";
        task.Loop = BpmnLoop.Sequential;
        Assert.Empty(BpmnValidator.Validate(model));

        call.CalledElement = "task";
        sender.Reference = "orders";
        store.Reference = "request";
        group.Reference = "category";
        task.CalledElement = "child";
        var issues = BpmnValidator.Validate(model);
        Assert.Equal(["call", "group", "send", "store", "task"], issues.Select(i => i.Element).Order());
    }

    [Fact]
    public void RequiresBothStartAndEndOrNeitherOnEveryLevel()
    {
        var sub = Node("sub", BpmnKind.SubProcess);
        var model = Model(sub, Node("task", BpmnKind.Task));
        HasIssue(model, "sub");
        sub.Body = new() { Id = "task", Name = "Ignored", Nodes = [Node("inside", BpmnKind.Task)] };
        Assert.Empty(BpmnValidator.Validate(model));

        sub.Body.Nodes.Add(Node("start", BpmnKind.Start));
        sub.Body.Flows = [Flow("in", "start", "inside")];
        HasIssue(model, "sub");
        sub.Body.Nodes.Add(Node("end", BpmnKind.End));
        sub.Body.Flows.Add(Flow("out", "inside", "end"));
        Assert.Empty(BpmnValidator.Validate(model));

        sub.Body.Nodes[1].Event = BpmnEvent.Timer;
        HasIssue(model, "start");
    }

    [Fact]
    public void ResolvesFlowsBoundariesAndLanesOnlyAtTheirOwnProcessLevel()
    {
        var sub = Node("sub", BpmnKind.SubProcess);
        var task = Node("nested", BpmnKind.Task);
        var boundary = Node("boundary", BpmnKind.Boundary, BpmnEvent.Timer);
        boundary.AttachedTo = "nested";
        sub.Body = new()
        {
            Nodes = [task, boundary, Node("recover", BpmnKind.UserTask)],
            Flows = [Flow("recoverFlow", "boundary", "recover")]
        };
        var model = Model(sub, Node("main", BpmnKind.Task));
        var process = model.Processes[0];
        process.Lanes = [new() { Id = "lane" }];
        process.Flows = [Flow("forward", "main", "sub")];
        Assert.Empty(BpmnValidator.Validate(model));

        boundary.AttachedTo = "main";
        task.Lane = "lane";
        process.Flows[0].To = "nested";
        var issues = BpmnValidator.Validate(model);
        Assert.Equal(["boundary", "forward", "nested"], issues.Select(i => i.Element).Order());
    }

    [Theory]
    [InlineData(BpmnEvent.None, BpmnEvent.None)]
    [InlineData(BpmnEvent.Timer, BpmnEvent.Terminate)]
    [InlineData(BpmnEvent.Conditional, BpmnEvent.Escalation)]
    [InlineData(BpmnEvent.Signal, BpmnEvent.Error)]
    [InlineData(BpmnEvent.Message, BpmnEvent.Message)]
    public void AcceptsDescriptiveAndAnalyticStartEndCombinations(BpmnEvent start, BpmnEvent end)
    {
        var from = Node("from", BpmnKind.Start, start);
        if (start == BpmnEvent.Conditional) from.Expression = "ready";
        var model = Model(from, Node("to", BpmnKind.End, end));
        model.Processes[0].Flows = [Flow("a", "from", "to"), Flow("b", "from", "to")];
        Assert.Empty(BpmnValidator.Validate(model));

        model.Processes[0].Flows.Add(Flow("back", "to", "from"));
        Assert.Equal(["from", "to"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Theory]
    [InlineData(BpmnKind.Start, BpmnEvent.Error)]
    [InlineData(BpmnKind.End, BpmnEvent.Timer)]
    [InlineData(BpmnKind.Catch, BpmnEvent.Escalation)]
    [InlineData(BpmnKind.Throw, BpmnEvent.Timer)]
    [InlineData(BpmnKind.Throw, BpmnEvent.Error)]
    [InlineData(BpmnKind.Throw, BpmnEvent.None)]
    [InlineData(BpmnKind.Catch, BpmnEvent.None)]
    public void RejectsUnsupportedEventPositionsEvenWithCorrectConnectionCounts(BpmnKind kind, BpmnEvent trigger)
    {
        var node = Node("invalid", kind, trigger);
        var model = Model(node, Node("task", BpmnKind.Task));
        var process = model.Processes[0];
        if (kind != BpmnKind.Start) process.Flows.Add(Flow("in", "task", node.Id));
        if (kind != BpmnKind.End) process.Flows.Add(Flow("out", node.Id, "task"));
        HasIssue(model, node.Id);
    }

    [Theory]
    [InlineData(BpmnEvent.Error, true)]
    [InlineData(BpmnEvent.Escalation, false)]
    [InlineData(BpmnEvent.Escalation, true)]
    public void ErrorMustInterruptAndEscalationSupportsBothModes(BpmnEvent trigger, bool cancel)
    {
        var boundary = Node("boundary", BpmnKind.Boundary, trigger);
        boundary.AttachedTo = "task";
        boundary.CancelActivity = cancel;
        var model = Model(Node("task", BpmnKind.Task), boundary);
        model.Processes[0].Flows.Add(Flow("retry", "boundary", "task"));
        Assert.Empty(BpmnValidator.Validate(model));
        if (trigger == BpmnEvent.Error)
        {
            boundary.CancelActivity = false;
            HasIssue(model, boundary.Id);
        }
    }

    [Fact]
    public void MultipleLinkThrowsCanShareOneCatchAtTheSameLevel()
    {
        var first = Node("first", BpmnKind.Throw, BpmnEvent.Link);
        var second = Node("second", BpmnKind.Throw, BpmnEvent.Link);
        var target = Node("target", BpmnKind.Catch, BpmnEvent.Link);
        first.Expression = second.Expression = target.Expression = "retry";
        var model = Model(first, second, target, Node("task", BpmnKind.Task));
        var process = model.Processes[0];
        process.Flows = [Flow("one", "task", "first"), Flow("two", "task", "second"), Flow("back", "target", "task")];
        Assert.Empty(BpmnValidator.Validate(model));
        target.Expression = "other";
        Assert.Equal(2, BpmnValidator.Validate(model).Count);
        target.Expression = "retry";
        process.Flows.Add(Flow("invalid", "first", "target"));
        Assert.Equal(["first", "target"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Theory]
    [InlineData(BpmnKind.Exclusive)]
    [InlineData(BpmnKind.Inclusive)]
    public void ConditionsAreOptionalAndDefaultMustLeaveItsOwnGateway(BpmnKind kind)
    {
        var gateway = Node("split", kind);
        var model = Model(Node("task", BpmnKind.Task), gateway, Node("other", BpmnKind.Task));
        var process = model.Processes[0];
        process.Flows = [Flow("in", "task", "split"), Flow("a", "split", "task")];
        HasIssue(model, "split");
        process.Flows.Add(Flow("b", "split", "other"));
        Assert.Empty(BpmnValidator.Validate(model));
        process.Flows[1].Condition = "ok";
        gateway.DefaultFlow = "b";
        Assert.Empty(BpmnValidator.Validate(model));
        gateway.DefaultFlow = "in";
        HasIssue(model, "split");
        gateway.Kind = BpmnKind.Parallel;
        HasIssue(model, "a");
    }

    [Fact]
    public void ChecksEventGatewayTargetsAndInstantiationWithoutRequiringAStartEvent()
    {
        var gateway = Node("gateway", BpmnKind.EventBased);
        var receive = Node("receive", BpmnKind.ReceiveTask);
        var timer = Node("timer", BpmnKind.Catch, BpmnEvent.Timer);
        gateway.Instantiate = gateway.ParallelEvents = true;
        var model = Model(gateway, receive, timer, Node("finish", BpmnKind.Task));
        var process = model.Processes[0];
        process.Flows = [Flow("a", "gateway", "receive"), Flow("b", "gateway", "timer"), Flow("c", "timer", "finish")];
        Assert.Empty(BpmnValidator.Validate(model));
        gateway.Instantiate = false;
        HasIssue(model, "gateway");
        gateway.ParallelEvents = false;
        timer.Event = BpmnEvent.Message;
        HasIssue(model, "gateway");
        timer.Event = BpmnEvent.Signal;
        Assert.Empty(BpmnValidator.Validate(model));

        var boundary = Node("boundary", BpmnKind.Boundary, BpmnEvent.Timer);
        boundary.AttachedTo = "receive";
        process.Nodes.Add(boundary);
        process.Flows.Add(Flow("extra", "boundary", "timer"));
        Assert.Equal(["receive", "timer"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Theory]
    [InlineData(BpmnEvent.Signal, "signal")]
    [InlineData(BpmnEvent.Error, "error")]
    [InlineData(BpmnEvent.Escalation, "escalation")]
    [InlineData(BpmnEvent.Message, "message")]
    public void ResolvesOptionalEventPayloadsByKind(BpmnEvent trigger, string reference)
    {
        var end = Node("end", BpmnKind.End, trigger);
        var model = Model(Node("start", BpmnKind.Start), end);
        model.Processes[0].Flows = [Flow("next", "start", "end")];
        model.Signals = [new() { Id = "signal" }];
        model.Errors = [new() { Id = "error" }];
        model.Escalations = [new() { Id = "escalation" }];
        model.Messages = [new() { Id = "message" }];
        Assert.Empty(BpmnValidator.Validate(model));
        end.Reference = reference;
        Assert.Empty(BpmnValidator.Validate(model));
        end.Reference = trigger == BpmnEvent.Signal ? "message" : "signal";
        HasIssue(model, end.Id);
    }

    [Fact]
    public void RejectsMissingIncomingAndOutgoingFlowsAndInvalidBoundaryAttachment()
    {
        var model = Model(Node("start", BpmnKind.Start), Node("end", BpmnKind.End),
            Node("catch", BpmnKind.Catch, BpmnEvent.Timer), Node("boundary", BpmnKind.Boundary, BpmnEvent.Timer));
        Assert.Equal(["boundary", "boundary", "catch", "catch", "end", "start"],
            BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Fact]
    public void RejectsMessageDataAndAnnotationAsSequenceEndpointsWithoutRejectingCrossLaneFlows()
    {
        var task = Node("task", BpmnKind.Task);
        var next = Node("next", BpmnKind.UserTask);
        task.Lane = "sales";
        next.Lane = "finance";
        var model = Model(task, next, Node("order", BpmnKind.DataObject), Node("note", BpmnKind.Annotation));
        model.Messages = [new() { Id = "message" }];
        var process = model.Processes[0];
        process.Lanes = [new() { Id = "sales" }, new() { Id = "finance" }];
        process.Flows = [Flow("handoff", "task", "next")];
        Assert.Empty(BpmnValidator.Validate(model));
        process.Flows.AddRange([Flow("a", "order", "task"), Flow("b", "next", "note"), Flow("c", "message", "task")]);
        Assert.Equal(["a", "b", "c"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }
}
