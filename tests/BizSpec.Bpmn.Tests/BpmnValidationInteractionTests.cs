namespace BizSpec.Bpmn.Tests;

public sealed partial class BpmnValidationTests
{
    [Fact]
    public void ResolvesMessageEndpointsInNestedProcessesAndBlackBoxPools()
    {
        var sub = Node("sub", BpmnKind.SubProcess);
        sub.Body = new() { Nodes = [Node("send", BpmnKind.SendTask)] };
        var model = Model(sub, Node("receive", BpmnKind.ReceiveTask));
        var message = Flow("request", "send", "outside", BpmnFlowKind.Message);
        var reply = Flow("reply", "outside", "receive", BpmnFlowKind.Message);
        var collaboration = new BpmnCollaboration
        {
            Id = "exchange",
            Participants = [new() { Id = "local", ProcessRef = "process" }, new() { Id = "outside" }],
            Flows = [message, reply]
        };
        model.Collaborations = [collaboration, new() { Id = "other", Participants = [new() { Id = "stranger" }] }];
        model.Messages = [new() { Id = "order" }];
        message.MessageRef = "order";
        Assert.Empty(BpmnValidator.Validate(model));

        message.To = "receive";
        HasIssue(model, "request");
        message.To = "local";
        HasIssue(model, "request");
        message.To = "stranger";
        HasIssue(model, "request");
        message.To = "outside";
        message.MessageRef = "process";
        HasIssue(model, "request");
        message.MessageRef = null;
        collaboration.Participants[0].ProcessRef = "unknown";
        Assert.Equal(["local", "reply", "request"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Fact]
    public void StartCanReceiveMultipleMessagesButIntermediateAndEndEventsHaveALimit()
    {
        var start = Node("start", BpmnKind.Start, BpmnEvent.Message);
        var middle = Node("middle", BpmnKind.Catch, BpmnEvent.Message);
        var end = Node("end", BpmnKind.End, BpmnEvent.Message);
        var model = Model(start, middle, end);
        model.Processes[0].Flows = [Flow("in", "start", "middle"), Flow("out", "middle", "end")];
        var collaboration = new BpmnCollaboration
        {
            Id = "exchange",
            Participants = [new() { Id = "local", ProcessRef = "process" }, new() { Id = "remote" }],
            Flows =
            [
                Flow("first", "remote", "start", BpmnFlowKind.Message),
                Flow("second", "remote", "start", BpmnFlowKind.Message),
                Flow("third", "remote", "middle", BpmnFlowKind.Message),
                Flow("reply", "end", "remote", BpmnFlowKind.Message)
            ]
        };
        model.Collaborations = [collaboration];
        Assert.Empty(BpmnValidator.Validate(model));

        collaboration.Flows.Add(Flow("extraIn", "remote", "middle", BpmnFlowKind.Message));
        collaboration.Flows.Add(Flow("extraOut", "end", "remote", BpmnFlowKind.Message));
        Assert.Equal(["end", "middle"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
        start.Event = BpmnEvent.Timer;
        HasIssue(model, "first");
        middle.Kind = BpmnKind.Throw;
        HasIssue(model, "third");
        end.Event = BpmnEvent.Signal;
        HasIssue(model, "reply");
    }

    [Fact]
    public void ComparesOnlyExplicitMessageReferencesOnEndpointsAndFlow()
    {
        var sender = Node("send", BpmnKind.SendTask);
        var receiver = Node("receive", BpmnKind.ReceiveTask);
        var model = Model(sender);
        model.Processes.Add(new() { Id = "other", Nodes = [receiver] });
        model.Messages = [new() { Id = "request" }, new() { Id = "response" }];
        var flow = Flow("message", "send", "receive", BpmnFlowKind.Message);
        model.Collaborations =
        [
            new()
            {
                Id = "exchange",
                Participants = [new() { Id = "buyer", ProcessRef = "process" }, new() { Id = "seller", ProcessRef = "other" }],
                Flows = [flow]
            }
        ];
        sender.Reference = "request";
        Assert.Empty(BpmnValidator.Validate(model));
        receiver.Reference = "response";
        HasIssue(model, flow.Id);
        receiver.Reference = "request";
        flow.MessageRef = "response";
        HasIssue(model, flow.Id);
        flow.MessageRef = "request";
        Assert.Empty(BpmnValidator.Validate(model));
    }

    [Fact]
    public void InterruptingBoundaryEventExcludesOtherHandlersForTheSameDeclaration()
    {
        var first = Node("first", BpmnKind.Boundary, BpmnEvent.Signal);
        var second = Node("second", BpmnKind.Boundary, BpmnEvent.Signal);
        first.AttachedTo = second.AttachedTo = "task";
        first.Reference = second.Reference = "signal";
        first.CancelActivity = second.CancelActivity = false;
        var model = Model(Node("task", BpmnKind.Task), first, second);
        model.Signals = [new() { Id = "signal" }, new() { Id = "another" }];
        model.Processes[0].Flows = [Flow("a", "first", "task"), Flow("b", "second", "task")];
        Assert.Empty(BpmnValidator.Validate(model));
        first.CancelActivity = true;
        HasIssue(model, first.Id);
        second.Reference = "another";
        Assert.Empty(BpmnValidator.Validate(model));
    }

    [Fact]
    public void EnforcesFlowContainerAndAttributeTypes()
    {
        var model = Model(Node("task", BpmnKind.Task), Node("note", BpmnKind.Annotation));
        var sequence = Flow("sequence", "task", "task");
        var note = Flow("noteFlow", "note", "sequence", BpmnFlowKind.Association);
        note.Direction = BpmnDirection.Both;
        var collaboration = new BpmnCollaboration
        {
            Id = "exchange",
            Participants = [new() { Id = "pool", ProcessRef = "process" }],
            Artifacts = [Node("comment", BpmnKind.Annotation)],
            Flows = [Flow("commentFlow", "pool", "comment", BpmnFlowKind.Association)]
        };
        model.Collaborations.Add(collaboration);
        model.Processes[0].Flows = [sequence, note];
        Assert.Empty(BpmnValidator.Validate(model));

        note.Condition = "when";
        sequence.Direction = BpmnDirection.One;
        collaboration.Flows[0].Kind = BpmnFlowKind.Sequence;
        model.Processes[0].Flows.Add(Flow("wrong", "note", "task", BpmnFlowKind.Message));
        Assert.Equal(["commentFlow", "noteFlow", "sequence", "wrong"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Fact]
    public void ChecksDataAssociationsInTheScopeOfTheActivityOrEvent()
    {
        var sub = Node("sub", BpmnKind.SubProcess);
        var reference = Node("copy", BpmnKind.DataObjectReference);
        reference.Reference = "order";
        sub.Body = new()
        {
            Nodes = [Node("start", BpmnKind.Start), Node("end", BpmnKind.End), Node("read", BpmnKind.Task), reference],
            Flows =
            [
                Flow("a", "start", "read"),
                Flow("b", "read", "end"),
                Flow("c", "start", "copy", BpmnFlowKind.DataAssociation),
                Flow("d", "copy", "end", BpmnFlowKind.DataAssociation),
                Flow("e", "order", "read", BpmnFlowKind.DataAssociation),
                Flow("f", "read", "order", BpmnFlowKind.DataAssociation)
            ]
        };
        var model = Model(Node("order", BpmnKind.DataObject), sub);
        Assert.Empty(BpmnValidator.Validate(model));

        sub.Body.Flows.Add(Flow("bad1", "copy", "start", BpmnFlowKind.DataAssociation));
        sub.Body.Flows.Add(Flow("bad2", "end", "copy", BpmnFlowKind.DataAssociation));
        sub.Body.Flows.Add(Flow("bad3", "order", "copy", BpmnFlowKind.DataAssociation));
        model.Processes[0].Flows.Add(Flow("bad4", "copy", "sub", BpmnFlowKind.DataAssociation));
        reference.Reference = "read";
        Assert.Equal(["bad1", "bad2", "bad3", "bad4", "copy"], BpmnValidator.Validate(model).Select(i => i.Element).Order());
    }

    [Fact]
    public void OptionalPartialDiagramsCanShowASharedElementOnceInEachPlane()
    {
        var model = Model(Node("task", BpmnKind.Task), Node("other", BpmnKind.Task));
        model.Processes[0].Flows = [Flow("sequence", "task", "other")];
        var first = new BpmnDiagram { Id = "first", Root = "process" };
        var second = new BpmnDiagram { Id = "second", Root = "process" };
        var shape = new BpmnShape("task", new(0, 0, 80, 40));
        first.Shapes.Add(shape);
        second.Shapes.Add(shape);
        second.Edges.Add(new("sequence", [new(80, 20), new(100, 20)]));
        var document = new BpmnDocument(model, [first, second]);
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [])));
        Assert.Empty(BpmnValidator.Validate(document));

        first.Shapes.Add(shape);
        second.Edges.Add(second.Edges[0]);
        Assert.Equal(["sequence", "task"], BpmnValidator.Validate(document).Select(i => i.Element).Order());
    }

    [Fact]
    public void ChecksDiagramRootReferencesAndIdsAlongWithModelIssues()
    {
        var model = Model(Node("task", BpmnKind.Task), Node("other", BpmnKind.Task));
        model.Processes[0].Flows = [Flow("sequence", "task", "other")];
        model.Processes[0].Nodes[0].Lane = "unresolved";
        var diagram = new BpmnDiagram { Id = "process", Root = "task" };
        diagram.Shapes.Add(new("sequence", new(0, 0, 12, 12)));
        diagram.Edges.Add(new("missing", [new(0, 0), new(20, 20)]));
        var document = new BpmnDocument(model, [diagram]);
        var issues = BpmnValidator.Validate(document);
        Assert.Equal(5, issues.Count);
        Assert.Contains(Assert.Single(BpmnValidator.Validate(model)), issues);
        Assert.Contains(issues, issue => issue.Message.Contains("missing"));
        Assert.Contains(issues, issue => issue.Message.Contains("sequence"));
    }

    [Fact]
    public void ValidatesBoundsLabelsAndWaypointsIndependently()
    {
        var model = Model(Node("task", BpmnKind.Task), Node("other", BpmnKind.Task));
        model.Processes[0].Flows = [Flow("a", "task", "other"), Flow("b", "other", "task")];
        var diagram = new BpmnDiagram { Id = "diagram", Root = "process" };
        diagram.Shapes.Add(new("task", new(0, 0, 0, 12)));
        diagram.Shapes.Add(new("other", new(0, 0, 12, 12)) { Label = new(0, double.NaN, 12, 12) });
        diagram.Edges.Add(new("a", [new(0, 0)]));
        diagram.Edges.Add(new("b", [new(-1, 0), new(20, 20)]) { Label = new(0, 0, double.PositiveInfinity, 1) });
        var issues = BpmnValidator.Validate(new BpmnDocument(model, [diagram]));
        Assert.Equal(["a", "b", "b", "other", "task"], issues.Select(i => i.Element).Order());
    }
}
