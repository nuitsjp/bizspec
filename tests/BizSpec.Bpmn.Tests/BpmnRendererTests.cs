using System.Globalization;
using System.Xml.Linq;

namespace BizSpec.Bpmn.Tests;

public sealed class BpmnRendererTests
{
    [Fact]
    public void RenderProducesValidXmlAndRendersNodesEventsGatewaysTasksArtifactsLanesAndLinks()
    {
        var fixture = CreateFixture();
        var svg = new BpmnRenderer(fixture.Model, fixture.Diagram,
            new Dictionary<string, BpmnLink>
            {
                ["linked"] = new("process/view?node=1&mode=full", "Open <linked> task"),
            }).Render();
        var document = XDocument.Parse(svg, LoadOptions.PreserveWhitespace);
        var root = document.Root!;

        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("http://www.w3.org/2000/svg", root.Name.NamespaceName);
        Assert.Equal("img", (string?)root.Attribute("role"));
        Assert.Equal("Diagram <&>", (string?)root.Attribute("aria-label"));
        Assert.Equal("diagram:1", (string?)root.Attribute("data-bpmn"));

        Assert.Equal("Process documentation <&>", Group(document, "process").Desc("title").Value);
        Assert.Equal("Message documentation", Group(document, "msgStart").Desc("title").Value);

        AssertEvent(document, "start", hasIcon: false, rectangles: 0, minimumCircles: 1);
        AssertEvent(document, "msgStart", hasIcon: true, rectangles: 1, minimumCircles: 1);
        AssertEvent(document, "timer", hasIcon: true, rectangles: 0, minimumCircles: 3);
        AssertEvent(document, "signal", hasIcon: true, rectangles: 0, minimumCircles: 2);
        AssertEvent(document, "error", hasIcon: true, rectangles: 0, minimumCircles: 2);
        AssertEvent(document, "escalation", hasIcon: true, rectangles: 0, minimumCircles: 2);
        AssertEvent(document, "conditional", hasIcon: true, rectangles: 1, minimumCircles: 2);
        AssertEvent(document, "link", hasIcon: true, rectangles: 0, minimumCircles: 2);
        Assert.Contains(Paths(Group(document, "signal")), p => ((string?)p.Attribute("d"))?.Contains("M0 -9 L9 7 H-9 Z", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "error")), p => ((string?)p.Attribute("d"))?.Contains("M-9 8 L-4 -9", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "escalation")), p => ((string?)p.Attribute("d"))?.Contains("M0 -10 L8 9", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "link")), p => ((string?)p.Attribute("d"))?.Contains("M-9 -4 H1", StringComparison.Ordinal) == true);
        Assert.Contains(Circles(Group(document, "terminate")), c => (string?)c.Attribute("class") == "fk");
        Assert.Contains(Rectangles(Group(document, "throwMessage")), r => (string?)r.Attribute("width") == "16");
        Assert.Contains(Paths(Group(document, "throwMessage")), p => (string?)p.Attribute("fill") == "none");
        Assert.Equal("4 3", (string?)Group(document, "boundary").Descendants()
            .Single(e => e.Name.LocalName == "circle" && (string?)e.Attribute("class") == "fb")
            .Attribute("stroke-dasharray"));

        AssertGateway(document, "exclusive", hasIcon: true, circleCount: 0);
        AssertGateway(document, "parallel", hasIcon: true, circleCount: 0);
        AssertGateway(document, "inclusive", hasIcon: false, circleCount: 1);
        AssertGateway(document, "eventBased", hasIcon: true, circleCount: 2);
        AssertGateway(document, "eventBasedParallel", hasIcon: true, circleCount: 1);
        Assert.Empty(Paths(Group(document, "exclusiveHidden")));
        Assert.Empty(Texts(Group(document, "exclusiveHidden")));
        Assert.DoesNotContain(document.Descendants().Where(e => e.Name.LocalName == "text"), t => t.Value == "Uncovered");

        foreach (var id in new[] { "task", "user", "service", "manual", "send", "receive", "receiveInstantiate", "call", "subCollapsed", "subExpanded", "linked" })
        {
            Assert.Contains(Rectangles(Group(document, id)), r => ((string?)r.Attribute("class"))?.Contains("fb", StringComparison.Ordinal) == true);
        }
        Assert.Contains(Paths(Group(document, "user")), p => ((string?)p.Attribute("d"))?.Contains("M-7 7", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "service")), p => ((string?)p.Attribute("d"))?.Contains("M-3 -9", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "manual")), p => ((string?)p.Attribute("d"))?.Contains("M-8 -4", StringComparison.Ordinal) == true);
        Assert.Contains(Rectangles(Group(document, "send")), r => (string?)r.Attribute("width") == "16");
        Assert.Contains(Rectangles(Group(document, "receive")), r => (string?)r.Attribute("width") == "16");
        Assert.Contains(Rectangles(Group(document, "receiveInstantiate")), r => (string?)r.Attribute("width") == "16");
        Assert.Contains(Rectangles(Group(document, "subCollapsed")), r => (string?)r.Attribute("width") == "12");
        Assert.DoesNotContain(Paths(Group(document, "subExpanded")), p => ((string?)p.Attribute("d"))?.Contains("M-4 0 H4", StringComparison.Ordinal) == true);
        Assert.Contains(Group(document, "call").Descendants().Where(e => e.Name.LocalName == "rect"), r =>
            ((string?)r.Attribute("class"))?.Contains("call-activity", StringComparison.Ordinal) == true);

        Assert.Contains(Paths(Group(document, "standardLoop")), p => ((string?)p.Attribute("d"))?.Contains("M-5 -3", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "sequentialLoop")), p => ((string?)p.Attribute("d"))?.Contains("M-6 -4", StringComparison.Ordinal) == true);
        Assert.Contains(Paths(Group(document, "parallelLoop")), p => ((string?)p.Attribute("d"))?.Contains("M-4 -6", StringComparison.Ordinal) == true);
        var collapsedLoop = Group(document, "subLoopCollapsed");
        Assert.Contains(collapsedLoop.Descendants().Where(e => e.Name.LocalName == "g"), g =>
            (string?)g.Attribute("transform") == "translate(1055 690)");
        Assert.Contains(collapsedLoop.Descendants().Where(e => e.Name.LocalName == "path"), p =>
            (string?)p.Attribute("transform") == "translate(1035 690)");

        Assert.Contains(Texts(Group(document, "dataRef")), t => t.Value == "Order data");
        Assert.Contains(Texts(Group(document, "store")), t => t.Value == "Orders store");
        Assert.Contains(Texts(Group(document, "annotation")), t => t.Value == "A note <&>");
        Assert.Contains(Group(document, "group").Descendants().Where(e => e.Name.LocalName == "rect"), r =>
            (string?)r.Attribute("stroke-dasharray") == "10 4 2 4");

        var horizontalPool = Group(document, "pool");
        Assert.Contains(Paths(horizontalPool), p => ((string?)p.Attribute("d"))?.Contains("V", StringComparison.Ordinal) == true);
        var verticalLane = Group(document, "verticalLane");
        Assert.Empty(Paths(verticalLane));
        Assert.Contains(Paths(Group(document, "verticalPool")), p => ((string?)p.Attribute("d"))?.Contains(" H", StringComparison.Ordinal) == true);
        Assert.Empty(Paths(Group(document, "outside")));
        Assert.Contains(Texts(Group(document, "pool")), t => t.Value == "Pool <&>");
        Assert.Contains(Texts(Group(document, "explicitLabel")), t => t.Value == "Explicit label");

        var linked = Group(document, "linked").Descendants().Single(e => e.Name.LocalName == "g" && (string?)e.Attribute("class") == "task-link");
        Assert.Equal("process/view?node=1&mode=full", (string?)linked.Attribute("data-nav"));
        Assert.Equal("link", (string?)linked.Attribute("role"));
        Assert.Equal("Open <linked> task", linked.Desc("title").Value);
    }

    [Fact]
    public void AReferenceShowsTheDataStateOnceAndTheCollectionMarkerOfItsDataObject()
    {
        var process = new BpmnProcess
        {
            Id = "process",
            Nodes =
            [
                new() { Id = "orders", Kind = BpmnKind.DataObject, Name = "Orders", IsCollection = true },
                new() { Id = "newOrders", Kind = BpmnKind.DataObjectReference, Reference = "orders", DataState = "new" },
                new() { Id = "sent", Kind = BpmnKind.DataObjectReference, Reference = "orders", Name = "Orders [sent]", DataState = "sent" }
            ]
        };
        var model = new BpmnModel { Id = "definitions", Processes = [process] };
        var diagram = BpmnAutoLayout.Create(model, "process");
        var svg = XDocument.Parse(new BpmnRenderer(model, diagram).Render());
        Assert.Equal("Orders [new]", Group(svg, "newOrders").Desc("text").Value);
        Assert.Equal("Orders [sent]", Group(svg, "sent").Desc("text").Value);
        Assert.Contains(Paths(Group(svg, "newOrders")), p => (string?)p.Attribute("d") == "M16 36 V45 M20 36 V45 M24 36 V45");
        Assert.True(diagram.Shapes.Single(s => s.Element == "newOrders").Label!.Value.Width >
            diagram.Shapes.Single(s => s.Element == "orders").Label!.Value.Width);
    }

    [Fact]
    public void AnInnerLabelKeepsItsCenterBetweenTheTaskIconAndTheLoopMarker()
    {
        var task = new BpmnNode { Id = "review", Kind = BpmnKind.UserTask, Name = "User Task 7 Standard Loop", Loop = BpmnLoop.Standard };
        var model = new BpmnModel { Id = "definitions", Processes = [new() { Id = "process", Nodes = [task] }] };
        var diagram = new BpmnDiagram { Id = "diagram", Root = "process" };
        diagram.Shapes.Add(new("review", new(0, 0, 83, 68)) { Label = new(5, 15, 73, 38) });
        var svg = XDocument.Parse(new BpmnRenderer(model, diagram).Render());
        var lines = Texts(Group(svg, "review")).ToList();
        Assert.True(lines.Count > 1);
        Assert.All(lines, line =>
        {
            Assert.Equal(41.5, (double)line.Attribute("x")!);
            Assert.InRange((double)line.Attribute("y")!, 17d, 51d);
        });
    }

    [Fact]
    public void RenderUsesSuppliedDiagramCoordinatesLabelsAndConnectorKinds()
    {
        var fixture = CreateFixture();
        var document = XDocument.Parse(new BpmnRenderer(fixture.Model, fixture.Diagram).Render());

        var startTransform = ShapeGroup(document, "start").Descendants()
            .Single(e => e.Name.LocalName == "g" && ((string?)e.Attribute("transform"))?.StartsWith("translate(", StringComparison.Ordinal) == true)
            .Attribute("transform")?.Value;
        Assert.Equal("translate(22.25 20.5)", startTransform);
        Assert.Equal("120.75", (string?)ShapeGroup(document, "task").Desc("rect").Attribute("x"));
        Assert.Equal("210.25", (string?)ShapeGroup(document, "task").Desc("rect").Attribute("y"));
        Assert.Equal("145.5", (string?)ShapeGroup(document, "task").Desc("rect").Attribute("width"));
        Assert.Equal("64.25", (string?)ShapeGroup(document, "task").Desc("rect").Attribute("height"));
        var explicitText = ShapeGroup(document, "explicitLabel").Desc("text");
        Assert.Equal("Explicit label", explicitText.Value);
        Assert.Equal("875", (string?)explicitText.Attribute("x"));
        Assert.Equal("513.5", (string?)explicitText.Attribute("y"));

        var defaultFlow = FlowGroup(document, "seq-default");
        Assert.Contains(DescendantPaths(defaultFlow), p => (string?)p.Attribute("marker-end") == "url(#fa-diagram_1)");
        Assert.Contains(DescendantPaths(defaultFlow), p => (string?)p.Attribute("class") == "fg");

        var route = Assert.Single(DescendantPaths(FlowGroup(document, "seq-main")), p => ((string?)p.Attribute("class"))?.Contains("fl", StringComparison.Ordinal) == true);
        Assert.Equal("M584 108 L584 242.38 L320.5 242.38 L320.5 300.5", (string?)route.Attribute("d"));
        Assert.Null(route.Attribute("data-tid"));
        var routeLabel = Label(document, "Route <&>").Desc("text");
        Assert.Equal("Route <&>", routeLabel.Value);
        Assert.Equal("337", (string?)routeLabel.Attribute("x"));
        Assert.Equal("251", (string?)routeLabel.Attribute("y"));

        var loop = Assert.Single(DescendantPaths(FlowGroup(document, "seq-loop")), p => (string?)p.Attribute("class") == "fl fl-loop");
        Assert.Equal("M610 242 L640 242 L610 242", (string?)loop.Attribute("d"));
        Assert.Equal("Loop", Label(document, "Loop").Desc("text").Value);

        var message = FlowGroup(document, "message");
        Assert.Contains(DescendantPaths(message), p => (string?)p.Attribute("stroke-dasharray") == "9 6");
        var messageCircle = message.Descendants().Single(e => e.Name.LocalName == "circle" && (string?)e.Attribute("class") == "fb");
        Assert.Equal("translate(110 40) rotate(-90)", (string?)messageCircle.Attribute("transform"));
        Assert.Contains(message.Descendants().Where(e => e.Name.LocalName == "path"), p => (string?)p.Attribute("class") == "fb");
        Assert.Contains(Rectangles(message), r => (string?)r.Attribute("width") == "16");
        Assert.DoesNotContain(Rectangles(message), r => (string?)r.Attribute("fill") == "#1e293b");
        Assert.Equal("Message label", Label(document, "Message label").Desc("text").Value);

        var nonInitiatingMessage = FlowGroup(document, "messageNonInitiating");
        Assert.Contains(Rectangles(nonInitiatingMessage), r =>
            (string?)r.Attribute("width") == "16" && (string?)r.Attribute("fill") == "#1e293b");

        var association = FlowGroup(document, "association");
        Assert.Contains(DescendantPaths(association), p => (string?)p.Attribute("stroke-dasharray") == "1 5");
        Assert.Equal(2, association.Descendants().Count(e => e.Name.LocalName == "path" && (string?)e.Attribute("class") == "fg"));

        var dataAssociation = FlowGroup(document, "dataAssociation");
        Assert.Contains(dataAssociation.Descendants().Where(e => e.Name.LocalName == "path"), p => (string?)p.Attribute("class") == "fg");

        var viewBox = document.Root!.Attribute("viewBox")!.Value.Split(' ');
        Assert.True(double.Parse(viewBox[0], CultureInfo.InvariantCulture) < 0);
        Assert.True(double.Parse(viewBox[1], CultureInfo.InvariantCulture) < 0);
        Assert.True(double.Parse(viewBox[2], CultureInfo.InvariantCulture) > 600);
        Assert.True(double.Parse(viewBox[3], CultureInfo.InvariantCulture) > 700);
    }

    [Fact]
    public void RenderAppliesScenarioHighlightCompositeRelationsCoverageAndMarkers()
    {
        var fixture = CreateFixture();
        var styles = new Dictionary<string, BpmnEdgeStyle>
        {
            ["seq-main"] = new("scenario-main", false, ["composite-member"]),
            ["seq-uncovered"] = new("scenario-uncovered", true),
        };
        var document = XDocument.Parse(new BpmnRenderer(fixture.Model, fixture.Diagram, styles: styles)
            .Render(new HashSet<string> { "composite-member" }));

        var highlighted = Assert.Single(DescendantPaths(FlowGroup(document, "seq-main")));
        Assert.Contains("is-highlighted", (string?)highlighted.Attribute("class"));
        Assert.Equal("scenario-main", (string?)highlighted.Attribute("data-tid"));
        Assert.Equal("covered", (string?)highlighted.Attribute("data-coverage"));
        Assert.Contains(document.Descendants().Where(e => e.Name.LocalName == "text"), t =>
            t.Value == "Route <&>" && ((string?)t.Attribute("class"))?.Contains("ft-hi", StringComparison.Ordinal) == true);

        var uncovered = Assert.Single(DescendantPaths(FlowGroup(document, "seq-uncovered")));
        Assert.Contains("is-dimmed", (string?)uncovered.Attribute("class"));
        Assert.Contains("fl-uncovered", (string?)uncovered.Attribute("class"));
        Assert.Equal("url(#fa-diagram_1-unc)", (string?)uncovered.Attribute("marker-end"));
        Assert.Equal("uncovered", (string?)uncovered.Attribute("data-coverage"));
        Assert.Contains(document.Descendants(), e =>
            (string?)e.Attribute("data-coverage") == "uncovered" && e.Name.LocalName == "g");

        var dimmed = Assert.Single(DescendantPaths(FlowGroup(document, "seq-default")), p => (string?)p.Attribute("marker-end") is not null);
        Assert.Contains("is-dimmed", (string?)dimmed.Attribute("class"));
        Assert.DoesNotContain("is-highlighted", (string?)dimmed.Attribute("class"));
    }

    [Fact]
    public void RenderInlineCanUseSharedMarkersAndStandaloneUsesSanitizedMarkerIds()
    {
        var fixture = CreateFixture();
        var renderer = new BpmnRenderer(fixture.Model, fixture.Diagram);

        var standalone = renderer.Render();
        var standaloneDocument = XDocument.Parse(standalone);
        Assert.NotNull(standaloneDocument.Root!.Descendants().SingleOrDefault(e => e.Name.LocalName == "marker" && (string?)e.Attribute("id") == "fa-diagram_1"));
        Assert.Contains("url(#fa-diagram_1)", standalone);

        var inline = renderer.RenderInline("Inline", markerSuffix: "scenario 1", useSharedMarkers: false);
        Assert.DoesNotContain("xmlns=\"http://www.w3.org/2000/svg\"", inline);
        Assert.Contains("url(#fa-diagram_1__scenario_1)", inline);
        Assert.Contains("id=\"fa-diagram_1__scenario_1-hi\"", inline);

        var shared = renderer.RenderInline("Shared", useSharedMarkers: true);
        Assert.DoesNotContain("<defs>", shared);
        Assert.Contains("url(#m-bpmn)", shared);
        Assert.DoesNotContain("id=\"fa-diagram_1\"", shared);
        Assert.Equal("Shared", XDocument.Parse(shared).Root!.Attribute("aria-label")!.Value);
    }

    [Fact]
    public void RenderFormatsCoordinatesInvariantlyAcrossCultures()
    {
        var fixture = CreateFixture();
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var cultureName in new[] { "fr-FR", "de-DE", "ja-JP" })
            {
                var culture = CultureInfo.GetCultureInfo(cultureName);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;

                var document = XDocument.Parse(new BpmnRenderer(fixture.Model, fixture.Diagram).Render());
                var shape = ShapeGroup(document, "task").Desc("rect");
                Assert.Equal("120.75", (string?)shape.Attribute("x"));
                Assert.Equal("64.25", (string?)shape.Attribute("height"));
                Assert.DoesNotContain(',', document.Root!.Attribute("viewBox")!.Value);
                Assert.Contains("M584 108 L584 242.38", document.ToString(SaveOptions.DisableFormatting));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static void AssertEvent(XDocument document, string id, bool hasIcon, int rectangles, int minimumCircles)
    {
        var group = Group(document, id);
        Assert.Equal(hasIcon, Paths(group).Any());
        Assert.Equal(rectangles, Rectangles(group).Count());
        Assert.True(Circles(group).Count() >= minimumCircles);
    }

    private static void AssertGateway(XDocument document, string id, bool hasIcon, int circleCount)
    {
        var group = Group(document, id);
        Assert.Contains(group.Descendants().Where(e => e.Name.LocalName == "polygon"), p =>
            (string?)p.Attribute("class") == "fb");
        Assert.Equal(hasIcon, Paths(group).Any());
        Assert.Equal(circleCount, Circles(group).Count());
    }

    private static XElement Group(XDocument document, string id) =>
        document.Descendants().Single(e => e.Name.LocalName == "g" && (string?)e.Attribute("data-bpmn-id") == id);

    private static XElement ShapeGroup(XDocument document, string id) => Group(document, id);

    private static XElement FlowGroup(XDocument document, string id) => Group(document, id);

    private static XElement Label(XDocument document, string value) =>
        document.Descendants().Single(e => e.Name.LocalName == "text" && e.Value == value).Parent!;

    private static IEnumerable<XElement> Paths(XElement element) =>
        element.Descendants().Where(e => e.Name.LocalName == "path");

    private static IEnumerable<XElement> DescendantPaths(XElement element) => Paths(element);

    private static IEnumerable<XElement> Rectangles(XElement element) =>
        element.Descendants().Where(e => e.Name.LocalName == "rect");

    private static IEnumerable<XElement> Circles(XElement element) =>
        element.Descendants().Where(e => e.Name.LocalName == "circle");

    private static IEnumerable<XElement> Texts(XElement element) =>
        element.Descendants().Where(e => e.Name.LocalName == "text");

    private static BpmnShape Shape(string id, double x, double y, double width, double height,
        BpmnBounds? label = null, bool? expanded = null, bool? horizontal = null, bool? markerVisible = null,
        bool labelVisible = true) =>
        new(id, new(x, y, width, height))
        {
            LabelVisible = labelVisible,
            Label = label,
            Expanded = expanded,
            Horizontal = horizontal,
            MarkerVisible = markerVisible,
        };

    private static BpmnEdge Edge(string id, params BpmnPoint[] points) => new(id, points);

    private static BpmnEdge Edge(string id, BpmnBounds label, params BpmnPoint[] points) => new(id, points) { Label = label };

    private static Fixture CreateFixture()
    {
        var collapsedBody = new BpmnProcess
        {
            Id = "sub-body-collapsed",
            Nodes = [new() { Id = "subCollapsedChild", Kind = BpmnKind.Task, Name = "Collapsed child" }],
        };
        var expandedBody = new BpmnProcess
        {
            Id = "sub-body-expanded",
            Nodes = [new() { Id = "subChild", Kind = BpmnKind.Task, Name = "Child" }],
        };
        var process = new BpmnProcess
        {
            Id = "process",
            Name = "Process",
            Documentation = "Process documentation <&>",
            Lanes =
            [
                new()
                {
                    Id = "laneOuter", Name = "Outer lane",
                    Children = [new() { Id = "laneInner", Name = "Inner lane" }],
                },
                new() { Id = "verticalLane", Name = "Vertical lane" },
            ],
            Nodes =
            [
                new() { Id = "start", Kind = BpmnKind.Start, Name = "Start" },
                new() { Id = "msgStart", Kind = BpmnKind.Start, Event = BpmnEvent.Message, Name = "Message start", Documentation = "Message documentation" },
                new() { Id = "timer", Kind = BpmnKind.Catch, Event = BpmnEvent.Timer, Name = "Timer", Timer = BpmnTimer.Duration },
                new() { Id = "signal", Kind = BpmnKind.Catch, Event = BpmnEvent.Signal, Name = "Signal" },
                new() { Id = "error", Kind = BpmnKind.Catch, Event = BpmnEvent.Error, Name = "Error" },
                new() { Id = "escalation", Kind = BpmnKind.Catch, Event = BpmnEvent.Escalation, Name = "Escalation" },
                new() { Id = "conditional", Kind = BpmnKind.Catch, Event = BpmnEvent.Conditional, Expression = "ready", Name = "Conditional" },
                new() { Id = "link", Kind = BpmnKind.Catch, Event = BpmnEvent.Link, Expression = "next", Name = "Link" },
                new() { Id = "throwMessage", Kind = BpmnKind.Throw, Event = BpmnEvent.Message, Name = "Throw message" },
                new() { Id = "terminate", Kind = BpmnKind.End, Event = BpmnEvent.Terminate, Name = "Terminate" },
                new() { Id = "boundary", Kind = BpmnKind.Boundary, Event = BpmnEvent.Timer, Timer = BpmnTimer.Cycle, AttachedTo = "task", CancelActivity = false, Name = "Boundary" },
                new() { Id = "exclusive", Kind = BpmnKind.Exclusive, Name = "Exclusive", DefaultFlow = "seq-default" },
                new() { Id = "exclusiveHidden", Kind = BpmnKind.Exclusive, Name = "Hidden marker" },
                new() { Id = "parallel", Kind = BpmnKind.Parallel, Name = "Parallel" },
                new() { Id = "inclusive", Kind = BpmnKind.Inclusive, Name = "Inclusive" },
                new() { Id = "eventBased", Kind = BpmnKind.EventBased, Name = "Event based" },
                new() { Id = "eventBasedParallel", Kind = BpmnKind.EventBased, Instantiate = true, ParallelEvents = true, Name = "Parallel events" },
                new() { Id = "task", Kind = BpmnKind.Task, Name = "Task" },
                new() { Id = "user", Kind = BpmnKind.UserTask, Name = "User task" },
                new() { Id = "service", Kind = BpmnKind.ServiceTask, Name = "Service task" },
                new() { Id = "manual", Kind = BpmnKind.ManualTask, Name = "Manual task" },
                new() { Id = "send", Kind = BpmnKind.SendTask, Name = "Send task", Reference = "message" },
                new() { Id = "receive", Kind = BpmnKind.ReceiveTask, Name = "Receive task", Reference = "message" },
                new() { Id = "receiveInstantiate", Kind = BpmnKind.ReceiveTask, Instantiate = true, Name = "Instantiate receive" },
                new() { Id = "call", Kind = BpmnKind.CallActivity, Name = "Call activity", CalledElement = "process" },
                new() { Id = "subCollapsed", Kind = BpmnKind.SubProcess, Name = "Collapsed subprocess", Body = collapsedBody },
                new() { Id = "subLoopCollapsed", Kind = BpmnKind.SubProcess, Loop = BpmnLoop.Standard, Name = "Collapsed loop" },
                new() { Id = "subExpanded", Kind = BpmnKind.SubProcess, Name = "Expanded subprocess", Body = expandedBody },
                new() { Id = "standardLoop", Kind = BpmnKind.Task, Loop = BpmnLoop.Standard, Name = "Standard loop" },
                new() { Id = "sequentialLoop", Kind = BpmnKind.Task, Loop = BpmnLoop.Sequential, Name = "Sequential loop" },
                new() { Id = "parallelLoop", Kind = BpmnKind.Task, Loop = BpmnLoop.Parallel, Name = "Parallel loop" },
                new() { Id = "linked", Kind = BpmnKind.Task, Name = "Linked task" },
                new() { Id = "explicitLabel", Kind = BpmnKind.Task, Name = "Explicit label" },
                new() { Id = "data", Kind = BpmnKind.DataObject, Name = "Data" },
                new() { Id = "dataRef", Kind = BpmnKind.DataObjectReference, Reference = "dataResource" },
                new() { Id = "store", Kind = BpmnKind.DataStore, Reference = "storeResource" },
                new() { Id = "annotation", Kind = BpmnKind.Annotation, Name = "A note <&>" },
                new() { Id = "group", Kind = BpmnKind.Group, Reference = "categoryValue" },
            ],
            Flows =
            [
                new() { Id = "seq-default", Kind = BpmnFlowKind.Sequence, From = "exclusive", To = "parallel", Name = "Default" },
                new() { Id = "seq-main", Kind = BpmnFlowKind.Sequence, From = "exclusive", To = "user", Name = "Route <&>" },
                new() { Id = "seq-uncovered", Kind = BpmnFlowKind.Sequence, From = "task", To = "service", Name = "Uncovered" },
                new() { Id = "seq-loop", Kind = BpmnFlowKind.Sequence, From = "service", To = "service", Name = "Loop" },
                new() { Id = "dataAssociation", Kind = BpmnFlowKind.DataAssociation, From = "dataRef", To = "task", Direction = BpmnDirection.One },
            ],
        };
        var collaboration = new BpmnCollaboration
        {
            Id = "collab",
            Name = "Collaboration",
            Participants =
            [
                new() { Id = "outside", Name = "Outside <&>" },
                new() { Id = "pool", Name = "Pool <&>", ProcessRef = process.Id },
                new() { Id = "verticalPool", Name = "Vertical pool", ProcessRef = process.Id },
            ],
            Flows =
            [
                new() { Id = "message", Kind = BpmnFlowKind.Message, From = "outside", To = "msgStart", MessageRef = "messageResource" },
                new() { Id = "messageNonInitiating", Kind = BpmnFlowKind.Message, From = "outside", To = "start" },
                new() { Id = "association", Kind = BpmnFlowKind.Association, From = "annotation", To = "seq-main", Direction = BpmnDirection.Both },
            ],
        };
        var model = new BpmnModel
        {
            Id = "definitions",
            Name = "Definitions",
            Messages = [new() { Id = "messageResource", Name = "Message label" }],
            DataStores =
            [
                new() { Id = "dataResource", Name = "Order data" },
                new() { Id = "storeResource", Name = "Orders store" },
            ],
            Categories = [new() { Id = "category", Values = [new() { Id = "categoryValue", Name = "Grouped work" }] }],
            Processes = [process],
            Collaborations = [collaboration],
        };
        var diagram = new BpmnDiagram { Id = "diagram:1", Root = "collab", Name = "Diagram <&>" };
        diagram.Shapes.AddRange(
        [
            Shape("outside", 10, 10, 100, 60),
            Shape("pool", 150, 10, 1000, 1000, horizontal: true),
            Shape("verticalPool", 10, 800, 120, 200, horizontal: false),
            Shape("laneOuter", 177, 80, 973, 500, horizontal: true),
            Shape("laneInner", 204, 100, 946, 220, horizontal: true),
            Shape("verticalLane", 177, 580, 973, 180, horizontal: false),
            Shape("process", 200, 780, 300, 100),
            Shape("start", 10.25, 2.5, 24, 36),
            Shape("msgStart", 50, 60, 36, 36, new(48, 104, 72, 18)),
            Shape("timer", 100, 60, 36, 36),
            Shape("signal", 150, 60, 36, 36),
            Shape("error", 200, 60, 36, 36),
            Shape("escalation", 250, 60, 36, 36),
            Shape("conditional", 300, 60, 36, 36),
            Shape("link", 350, 60, 36, 36),
            Shape("throwMessage", 400, 60, 36, 36),
            Shape("terminate", 450, 60, 36, 36),
            Shape("boundary", 510, 180, 30, 30),
            Shape("exclusive", 560, 60, 48, 48, markerVisible: true),
            Shape("exclusiveHidden", 620, 60, 48, 48, markerVisible: false, labelVisible: false),
            Shape("parallel", 680, 60, 48, 48),
            Shape("inclusive", 740, 60, 48, 48),
            Shape("eventBased", 800, 60, 48, 48),
            Shape("eventBasedParallel", 860, 60, 48, 48),
            Shape("task", 120.75, 210.25, 145.5, 64.25),
            Shape("user", 290, 210, 150, 64),
            Shape("service", 460, 210, 150, 64),
            Shape("manual", 630, 210, 150, 64),
            Shape("send", 800, 210, 150, 64),
            Shape("receive", 970, 210, 150, 64),
            Shape("receiveInstantiate", 290, 300, 150, 64),
            Shape("call", 460, 300, 150, 64),
            Shape("subCollapsed", 630, 300, 150, 80, expanded: false),
            Shape("subExpanded", 800, 300, 150, 80, expanded: true),
            Shape("subChild", 820, 330, 100, 40),
            Shape("standardLoop", 970, 300, 150, 80),
            Shape("sequentialLoop", 290, 410, 150, 80),
            Shape("parallelLoop", 460, 410, 150, 80),
            Shape("linked", 630, 410, 150, 64),
            Shape("explicitLabel", 800, 410, 150, 64, new(820, 500, 110, 18)),
            Shape("subLoopCollapsed", 970, 620, 150, 80, expanded: false),
            Shape("data", 970, 410, 40, 48, new(946, 474, 88, 18)),
            Shape("dataRef", 1030, 410, 40, 48, new(1004, 474, 92, 18)),
            Shape("store", 1090, 410, 50, 48, new(1060, 474, 110, 18)),
            Shape("annotation", 630, 520, 180, 60),
            Shape("group", 820, 520, 300, 220, new(950, 534, 120, 18)),
        ]);
        diagram.Edges.AddRange(
        [
            Edge("seq-default", [new(584, 108), new(584, 150), new(704, 150)]),
            Edge("seq-main", new(292, 238, 90, 18), [new(584, 108), new(584, 242.375), new(320.5, 242.375), new(320.5, 300.5)]),
            new BpmnEdge("seq-uncovered", [new(266.25, 242), new(360, 242), new(460, 242)]) { LabelVisible = false },
            new BpmnEdge("seq-loop", [new(610, 242), new(640, 242), new(610, 242)]) { IsLoop = true },
            Edge("dataAssociation", [new(1050, 458), new(1050, 480), new(266, 242)]),
            new BpmnEdge("message", [new(110, 40), new(110, 78), new(68, 78)])
            {
                Label = new(65, 140, 110, 18),
                MessageVisibleKind = BpmnMessageVisibleKind.Initiating,
            },
            new BpmnEdge("messageNonInitiating", [new(110, 40), new(110, 90), new(68, 90)])
            {
                MessageVisibleKind = BpmnMessageVisibleKind.NonInitiating,
            },
            Edge("association", [new(720, 520), new(700, 450), new(584, 242)]),
        ]);
        return new(model, diagram);
    }

    private sealed record Fixture(BpmnModel Model, BpmnDiagram Diagram);
}

internal static class BpmnRendererTestExtensions
{
    public static XElement Desc(this XElement element, string localName) =>
        element.Descendants().Single(e => e.Name.LocalName == localName);
}
