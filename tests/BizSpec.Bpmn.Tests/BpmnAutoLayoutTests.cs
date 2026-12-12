namespace BizSpec.Bpmn.Tests;

public sealed class BpmnAutoLayoutTests
{
    private static BpmnShape Shape(BpmnDiagram diagram, string id) => Assert.Single(diagram.Shapes, s => s.Element == id);
    private static BpmnEdge Edge(BpmnDiagram diagram, string id) => Assert.Single(diagram.Edges, e => e.Element == id);

    private static void Contains(BpmnDiagram diagram, string parent, string child)
    {
        var outer = Shape(diagram, parent).Bounds;
        var inner = Shape(diagram, child).Bounds;
        Assert.True(outer.X <= inner.X && outer.Y <= inner.Y && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom,
            $"{child} {inner} lies outside {parent} {outer}");
    }

    private static void OnBoundary(BpmnPoint point, BpmnBounds bounds)
    {
        Assert.InRange(point.X, bounds.X, bounds.Right);
        Assert.InRange(point.Y, bounds.Y, bounds.Bottom);
        Assert.True(point.X == bounds.X || point.X == bounds.Right || point.Y == bounds.Y || point.Y == bounds.Bottom);
    }

    private static BpmnModel Purchase()
    {
        var sales = new BpmnProcess
        {
            Id = "sales",
            Lanes =
            [
                new() { Id = "team", Children = [new() { Id = "desk" }, new() { Id = "warehouse" }] }
            ],
            Nodes =
            [
                new() { Id = "start", Kind = BpmnKind.Start, Event = BpmnEvent.Message, Lane = "desk", Name = "注文" },
                new() { Id = "check", Kind = BpmnKind.UserTask, Lane = "desk", Name = "内容を確認する" },
                new() { Id = "ship", Kind = BpmnKind.SendTask, Lane = "warehouse", Reference = "delivery" },
                new() { Id = "done", Kind = BpmnKind.End, Lane = "warehouse" }
            ],
            Flows =
            [
                new() { Id = "review", From = "start", To = "check" },
                new() { Id = "handoff", From = "check", To = "ship" },
                new() { Id = "finish", From = "ship", To = "done" }
            ]
        };
        return new()
        {
            Id = "definitions",
            Messages = [new() { Id = "delivery", Name = "出荷通知" }],
            Processes =
            [
                sales, new() { Id = "tracking", Nodes = [new() { Id = "accept", Kind = BpmnKind.ReceiveTask }] },
                new() { Id = "separate", Nodes = [new() { Id = "archive", Kind = BpmnKind.ManualTask }] }
            ],
            Collaborations =
            [
                new()
                {
                    Id = "purchase",
                    Participants =
                    [
                        new() { Id = "buyer", Name = "購入者" },
                        new() { Id = "seller", ProcessRef = "sales" },
                        new() { Id = "carrier", ProcessRef = "tracking" }
                    ],
                    Flows =
                    [
                        new() { Id = "order", Kind = BpmnFlowKind.Message, From = "buyer", To = "start" },
                        new() { Id = "dispatch", Kind = BpmnFlowKind.Message, From = "ship", To = "accept", MessageRef = "delivery" }
                    ]
                }
            ]
        };
    }

    [Fact]
    public void CreateAllIncludesOnlyCollaborationAndUnpooledProcessAsRoots()
    {
        var document = BpmnAutoLayout.CreateAll(Purchase());
        Assert.Empty(BpmnValidator.Validate(document));
        Assert.Equal(["purchase", "separate"], document.Diagrams.Select(d => d.Root).Order());
        var diagram = document.Diagrams.Single(d => d.Root == "purchase");
        Assert.Equal(["accept", "buyer", "carrier", "check", "desk", "done", "seller", "ship", "start", "team", "warehouse"],
            diagram.Shapes.Select(s => s.Element).Order());
        Assert.Equal(["dispatch", "finish", "handoff", "order", "review"], diagram.Edges.Select(e => e.Element).Order());
        Assert.Equal("archive", Assert.Single(document.Diagrams.Single(d => d.Root == "separate").Shapes).Element);
        Contains(diagram, "seller", "team");
        Contains(diagram, "team", "desk");
        Contains(diagram, "team", "warehouse");
        Contains(diagram, "desk", "check");
        Contains(diagram, "warehouse", "ship");
        Contains(diagram, "carrier", "accept");
        Assert.True(Shape(diagram, "buyer").Bounds.Bottom < Shape(diagram, "seller").Bounds.Y);
        Assert.True(Shape(diagram, "seller").Bounds.Bottom < Shape(diagram, "carrier").Bounds.Y);
        Assert.True(Shape(diagram, "desk").Bounds.Bottom <= Shape(diagram, "warehouse").Bounds.Y);
        OnBoundary(Edge(diagram, "order").Points[0], Shape(diagram, "buyer").Bounds);
        OnBoundary(Edge(diagram, "order").Points[^1], Shape(diagram, "start").Bounds);
        Assert.NotNull(Shape(diagram, "start").Label);
        Assert.NotNull(Edge(diagram, "dispatch").Label);
    }

    [Fact]
    public void EmptyCollaborationAndStandaloneProcessAreValidPlanes()
    {
        var model = new BpmnModel
        {
            Id = "definitions",
            Collaborations = [new() { Id = "empty" }],
            Processes = [new() { Id = "process" }]
        };
        var document = BpmnAutoLayout.CreateAll(model);
        Assert.Empty(BpmnValidator.Validate(document));
        Assert.Equal(2, document.Diagrams.Count);
        Assert.All(document.Diagrams, d =>
        {
            Assert.Empty(d.Shapes);
            Assert.Empty(d.Edges);
        });
    }

    private static BpmnModel Subprocess()
    {
        var body = new BpmnProcess
        {
            Lanes = [new() { Id = "operator" }],
            Nodes =
            [
                new() { Id = "scan", Kind = BpmnKind.ManualTask, Lane = "operator" },
                new() { Id = "save", Kind = BpmnKind.ServiceTask, Lane = "operator" }
            ],
            Flows = [new() { Id = "next", From = "scan", To = "save", Name = "記録" }]
        };
        return new()
        {
            Id = "definitions",
            Processes = [new() { Id = "process", Nodes = [new() { Id = "sub", Kind = BpmnKind.SubProcess, Body = body }] }],
            Collaborations = [new() { Id = "collaboration", Participants = [new() { Id = "pool", ProcessRef = "process" }] }]
        };
    }

    [Fact]
    public void ExpandedSubprocessSharesTheParentPlaneAndCollapsedSubprocessGetsItsOwnPlane()
    {
        var model = Subprocess();
        var expanded = BpmnAutoLayout.CreateAll(model);
        Assert.Empty(BpmnValidator.Validate(expanded));
        var diagram = Assert.Single(expanded.Diagrams);
        Assert.True(Shape(diagram, "sub").Expanded);
        Contains(diagram, "pool", "sub");
        Contains(diagram, "sub", "operator");
        Contains(diagram, "operator", "scan");
        Contains(diagram, "operator", "save");
        Assert.NotNull(Edge(diagram, "next").Label);

        var collapsed = BpmnAutoLayout.CreateAll(model, id => id switch
        {
            "collaboration" => new() { Nodes = { ["sub"] = new() { X = 150, Y = 80, Expanded = false } } },
            "sub" => new() { Nodes = { ["scan"] = new() { X = 90, Y = 60 } } },
            _ => null
        });
        Assert.Empty(BpmnValidator.Validate(collapsed));
        Assert.Equal(["collaboration", "sub"], collapsed.Diagrams.Select(d => d.Root).Order());
        var overview = collapsed.Diagrams.Single(d => d.Root == "collaboration");
        Assert.False(Shape(overview, "sub").Expanded);
        Assert.Equal(["pool", "sub"], overview.Shapes.Select(s => s.Element).Order());
        Assert.Empty(overview.Edges);
        var detail = collapsed.Diagrams.Single(d => d.Root == "sub");
        Assert.Equal(["operator", "save", "scan"], detail.Shapes.Select(s => s.Element).Order());
        Assert.Equal("next", Assert.Single(detail.Edges).Element);
        Assert.Equal(90, Shape(detail, "scan").Bounds.X);
        Assert.Equal(60, Shape(detail, "scan").Bounds.Y);
    }

    [Fact]
    public void CollapsingASubprocessKeepsMessagesVisibleAtItsBoundaryWithoutRewritingTheModel()
    {
        var model = Subprocess();
        var body = model.Processes[0].Nodes.Single().Body!;
        body.Nodes.Single(n => n.Id == "scan").Kind = BpmnKind.ReceiveTask;
        body.Nodes.Single(n => n.Id == "save").Kind = BpmnKind.SendTask;
        var collaboration = model.Collaborations.Single();
        collaboration.Participants.Add(new() { Id = "remote" });
        collaboration.Flows =
        [
            new() { Id = "request", Kind = BpmnFlowKind.Message, From = "remote", To = "scan" },
            new() { Id = "reply", Kind = BpmnFlowKind.Message, From = "save", To = "remote" }
        ];
        var expanded = Assert.Single(BpmnAutoLayout.CreateAll(model).Diagrams);
        OnBoundary(Edge(expanded, "request").Points[^1], Shape(expanded, "scan").Bounds);
        OnBoundary(Edge(expanded, "reply").Points[0], Shape(expanded, "save").Bounds);

        var document = BpmnAutoLayout.CreateAll(model, id => id == "collaboration"
            ? new() { Nodes = { ["sub"] = new() { X = 150, Y = 80, Expanded = false } } }
            : null);
        Assert.Empty(BpmnValidator.Validate(document));
        var overview = document.Diagrams.Single(d => d.Root == "collaboration");
        Assert.Equal(["reply", "request"], overview.Edges.Select(e => e.Element).Order());
        var border = Shape(overview, "sub").Bounds;
        OnBoundary(Edge(overview, "request").Points[^1], border);
        OnBoundary(Edge(overview, "reply").Points[0], border);
        Assert.Equal("scan", collaboration.Flows[0].To);
        Assert.Equal("save", collaboration.Flows[1].From);
    }

    [Fact]
    public void ExplicitBoundsRoutesAndLabelPositionsAreAbsoluteInsideNestedContainers()
    {
        var model = Subprocess();
        var positions = new BpmnPositions
        {
            Nodes =
            {
                ["pool"] = new() { X = 60, Y = 80, W = 1000, H = 500 },
                ["sub"] = new() { X = 150, Y = 150, W = 800, H = 350, Expanded = true },
                ["operator"] = new() { X = 170, Y = 200, W = 750, H = 260 },
                ["scan"] = new() { X = 220, Y = 240, W = 150, H = 64 },
                ["save"] = new() { X = 635, Y = 340, W = 174, H = 80 }
            },
            Edges = { ["next"] = new() { Points = [[370, 272], [490, 272], [490, 380], [635, 380]], LabelPos = [548, 347] } }
        };
        var diagram = BpmnAutoLayout.Create(model, "collaboration", positions);
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [diagram])));
        foreach (var (id, pin) in positions.Nodes)
            Assert.Equal(new BpmnBounds(pin.X!.Value, pin.Y!.Value, pin.W!.Value, pin.H!.Value), Shape(diagram, id).Bounds);
        var edge = Edge(diagram, "next");
        Assert.Equal([new(370, 272), new(490, 272), new(490, 380), new(635, 380)], edge.Points);
        var label = Assert.IsType<BpmnBounds>(edge.Label);
        Assert.Equal(548, label.Cx);
        Assert.Equal(347, label.Cy);
    }

    [Fact]
    public void AnAssociationMayReferToAnAssociationDeclaredLater()
    {
        var process = new BpmnProcess
        {
            Id = "process",
            Nodes =
            [
                new() { Id = "task", Kind = BpmnKind.Task },
                new() { Id = "note", Kind = BpmnKind.Annotation, Name = "Note" },
                new() { Id = "detail", Kind = BpmnKind.Annotation, Name = "Detail" }
            ],
            Flows =
            [
                new() { Id = "second", Kind = BpmnFlowKind.Association, From = "detail", To = "first" },
                new() { Id = "first", Kind = BpmnFlowKind.Association, From = "note", To = "task" }
            ]
        };
        var model = new BpmnModel { Id = "definitions", Processes = [process] };
        Assert.Empty(BpmnValidator.Validate(model));
        var diagram = BpmnAutoLayout.Create(model, "process");
        process.Flows.Reverse();
        var reversed = BpmnAutoLayout.Create(model, "process");
        Assert.Equal(Edge(reversed, "second").Points, Edge(diagram, "second").Points);
        Assert.Contains("data-bpmn-id=\"second\"", new BpmnRenderer(model, diagram).Render());
    }

    [Fact]
    public void DataObjectsStoresAndAnnotationsConnectToTheIntendedShapesAndFlows()
    {
        var process = new BpmnProcess
        {
            Id = "process",
            Nodes =
            [
                new() { Id = "order", Kind = BpmnKind.DataObject, Name = "受注" },
                new() { Id = "copy", Kind = BpmnKind.DataObjectReference, Reference = "order" },
                new() { Id = "database", Kind = BpmnKind.DataStore, Reference = "orders" },
                new() { Id = "review", Kind = BpmnKind.Task },
                new() { Id = "save", Kind = BpmnKind.ServiceTask },
                new() { Id = "note", Kind = BpmnKind.Annotation, Name = "確認済み" },
                new() { Id = "group", Kind = BpmnKind.Group, Reference = "stage" }
            ],
            Flows =
            [
                new() { Id = "input", Kind = BpmnFlowKind.DataAssociation, From = "copy", To = "review" },
                new() { Id = "next", From = "review", To = "save" },
                new() { Id = "output", Kind = BpmnFlowKind.DataAssociation, From = "save", To = "database" },
                new() { Id = "explain", Kind = BpmnFlowKind.Association, From = "note", To = "next" }
            ]
        };
        var model = new BpmnModel
        {
            Id = "definitions", Processes = [process],
            DataStores = [new() { Id = "orders", Name = "受注台帳" }],
            Categories = [new() { Id = "category", Values = [new() { Id = "stage", Name = "受付" }] }]
        };
        var document = BpmnAutoLayout.CreateAll(model);
        Assert.Empty(BpmnValidator.Validate(document));
        var diagram = Assert.Single(document.Diagrams);
        Assert.Equal(process.Nodes.Select(n => n.Id).Order(), diagram.Shapes.Select(s => s.Element).Order());
        Assert.Equal(process.Flows.Select(f => f.Id).Order(), diagram.Edges.Select(e => e.Element).Order());
        Assert.NotNull(Shape(diagram, "copy").Label);
        Assert.NotNull(Shape(diagram, "database").Label);
        Contains(diagram, "group", "save");
        OnBoundary(Edge(diagram, "input").Points[0], Shape(diagram, "copy").Bounds);
        OnBoundary(Edge(diagram, "input").Points[^1], Shape(diagram, "review").Bounds);
        OnBoundary(Edge(diagram, "output").Points[0], Shape(diagram, "save").Bounds);
        OnBoundary(Edge(diagram, "output").Points[^1], Shape(diagram, "database").Bounds);
        var path = Edge(diagram, "next").Points;
        var end = Edge(diagram, "explain").Points[^1];
        Assert.Contains(path.Zip(path.Skip(1)), pair =>
            end.X >= Math.Min(pair.First.X, pair.Second.X) && end.X <= Math.Max(pair.First.X, pair.Second.X) &&
            end.Y >= Math.Min(pair.First.Y, pair.Second.Y) && end.Y <= Math.Max(pair.First.Y, pair.Second.Y));
    }

    [Fact]
    public void BoundaryEventsShareAnActivityBorderAndHaveTheirOwnOutgoingEdges()
    {
        var process = new BpmnProcess
        {
            Id = "process",
            Nodes =
            [
                new() { Id = "task", Kind = BpmnKind.Task },
                new() { Id = "timeout", Kind = BpmnKind.Boundary, Event = BpmnEvent.Timer, AttachedTo = "task", Name = "期限" },
                new() { Id = "notify", Kind = BpmnKind.Boundary, Event = BpmnEvent.Signal, AttachedTo = "task", CancelActivity = false },
                new() { Id = "retry", Kind = BpmnKind.UserTask },
                new() { Id = "record", Kind = BpmnKind.ServiceTask }
            ],
            Flows =
            [
                new() { Id = "late", From = "timeout", To = "retry" },
                new() { Id = "signal", From = "notify", To = "record" }
            ]
        };
        var model = new BpmnModel { Id = "definitions", Processes = [process] };
        var diagram = BpmnAutoLayout.Create(model, "process");
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [diagram])));
        var host = Shape(diagram, "task").Bounds;
        var timeout = Shape(diagram, "timeout").Bounds;
        var notify = Shape(diagram, "notify").Bounds;
        OnBoundary(new(timeout.Cx, timeout.Cy), host);
        OnBoundary(new(notify.Cx, notify.Cy), host);
        Assert.True(timeout.Right <= notify.X || notify.Right <= timeout.X);
        Assert.NotNull(Shape(diagram, "timeout").Label);
        OnBoundary(Edge(diagram, "late").Points[0], timeout);
        OnBoundary(Edge(diagram, "signal").Points[0], notify);
    }

    [Fact]
    public void SelfLoopLeavesTheTaskAndReturnsAtAnotherPoint()
    {
        var model = new BpmnModel
        {
            Id = "definitions",
            Processes =
            [
                new()
                {
                    Id = "process",
                    Nodes = [new() { Id = "task", Kind = BpmnKind.Task }],
                    Flows = [new() { Id = "retry", From = "task", To = "task", Name = "再試行" }]
                }
            ]
        };
        var diagram = BpmnAutoLayout.Create(model, "process");
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [diagram])));
        var bounds = Shape(diagram, "task").Bounds;
        var loop = Edge(diagram, "retry");
        Assert.True(loop.IsLoop);
        Assert.NotNull(loop.Label);
        Assert.NotEqual(loop.Points[0], loop.Points[^1]);
        OnBoundary(loop.Points[0], bounds);
        Assert.Contains(loop.Points, p => p.X > bounds.Right || p.X < bounds.X || p.Y > bounds.Bottom || p.Y < bounds.Y);
        Assert.All(loop.Points.Zip(loop.Points.Skip(1)), pair =>
            Assert.True(pair.First.X == pair.Second.X || pair.First.Y == pair.Second.Y));
    }

    [Fact]
    public void ExplicitMessageFlowKeepsItsRouteAndLabelBetweenPools()
    {
        var model = Purchase();
        var positions = new BpmnPositions
        {
            Nodes =
            {
                ["buyer"] = new() { X = 50, Y = 30, W = 610, H = 100 },
                ["seller"] = new() { X = 50, Y = 230, W = 780, H = 480 },
                ["start"] = new() { X = 222, Y = 290, W = 36, H = 36 }
            },
            Edges = { ["order"] = new() { Points = [[160, 130], [160, 170], [240, 170], [240, 290]], LabelPos = [200, 152] } }
        };
        model.Collaborations[0].Flows[0].Name = "注文書";
        var diagram = BpmnAutoLayout.Create(model, "purchase", positions);
        var order = Edge(diagram, "order");
        Assert.Equal([new(160, 130), new(160, 170), new(240, 170), new(240, 290)], order.Points);
        var label = Assert.IsType<BpmnBounds>(order.Label);
        Assert.Equal(200, label.Cx);
        Assert.Equal(152, label.Cy);
        OnBoundary(order.Points[0], Shape(diagram, "buyer").Bounds);
        OnBoundary(order.Points[^1], Shape(diagram, "start").Bounds);
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [diagram])));
    }

    [Fact]
    public void PinningOnlyAChildExpandsTheAutomaticSubprocessAndItsPool()
    {
        var model = Subprocess();
        var positions = new BpmnPositions
        {
            Nodes = { ["save"] = new() { X = 810, Y = 420, W = 156, H = 64 } }
        };
        var diagram = BpmnAutoLayout.Create(model, "collaboration", positions);
        Assert.Equal(new BpmnBounds(810, 420, 156, 64), Shape(diagram, "save").Bounds);
        Contains(diagram, "operator", "save");
        Contains(diagram, "sub", "operator");
        Contains(diagram, "pool", "sub");
        Assert.Empty(BpmnValidator.Validate(new BpmnDocument(model, [diagram])));
    }

    [Fact]
    public void ReferencedDataStoreNameStaysOnThePlaneWhenTheShapeHasNoLocalLabel()
    {
        var model = new BpmnModel
        {
            Id = "definitions",
            DataStores = [new() { Id = "orders", Name = "すべての支店から届いた受注を保管する台帳" }],
            Processes = [new() { Id = "process", Nodes = [new() { Id = "store", Kind = BpmnKind.DataStore, Reference = "orders" }] }]
        };
        var document = BpmnAutoLayout.CreateAll(model);
        var store = Shape(Assert.Single(document.Diagrams), "store");
        var label = Assert.IsType<BpmnBounds>(store.Label);
        Assert.True(label.X >= 0, $"Label starts at X = {label.X}");
        Assert.Empty(BpmnValidator.Validate(document));
    }
}
