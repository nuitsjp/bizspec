using System.Globalization;
using System.Text.RegularExpressions;
using BizSpec.Core.Generation;
using BizSpec.Core.Models;

namespace BizSpec.Tests;

public sealed class DiagramReviewTests
{
    [Fact]
    public void UseCaseDiagramOrdersActorsAndUseCasesWithoutAssociationCrossings()
    {
        var model = new BizSpecModel
        {
            Manifest = new Manifest { Name = "sample" },
            Actors =
            [
                new Actor { Id = "actor-a", Name = "A" },
                new Actor { Id = "actor-b", Name = "B" },
                new Actor { Id = "actor-c", Name = "C" },
            ],
            Tasks =
            [
                new BusinessTask { Id = "task-a", Name = "Task A", Actor = "actor-a" },
                new BusinessTask { Id = "task-b", Name = "Task B", Actor = "actor-b" },
                new BusinessTask { Id = "task-c", Name = "Task C", Actor = "actor-c" },
            ],
            Objects = [],
            BusinessUseCases =
            [
                UseCase("uc-1", "task-c"),
                UseCase("uc-2", "task-b"),
                UseCase("uc-3", "task-a"),
            ],
            Systems = [],
        };

        var renderer = new UseCaseDiagramSvgRenderer();
        var svg = renderer.Render(model);

        Assert.Equal(svg, renderer.Render(model));
        var associations = Regex.Matches(
                svg,
                "<line class=\"uc-assoc\" x1=\"(?<x1>[-0-9.]+)\" y1=\"(?<y1>[-0-9.]+)\" x2=\"(?<x2>[-0-9.]+)\" y2=\"(?<y2>[-0-9.]+)\"/>")
            .Select(m => (
                Y1: double.Parse(m.Groups["y1"].Value, CultureInfo.InvariantCulture),
                Y2: double.Parse(m.Groups["y2"].Value, CultureInfo.InvariantCulture)))
            .ToList();

        Assert.Equal(3, associations.Count);
        Assert.Equal(0, CountCrossings(associations));
    }

    [Fact]
    public void EmptyScenarioCoverageMarksBusinessActivityAndStateTransitionsUncovered()
    {
        var task = new BusinessTask { Id = "task", Name = "Task", Kind = "user", Actor = "actor" };
        var model = new BizSpecModel
        {
            Manifest = new Manifest { Name = "sample" },
            Actors = [new Actor { Id = "actor", Name = "Actor" }],
            Objects = [],
            Tasks = [task],
            BusinessUseCases =
            [
                new BusinessUseCase
                {
                    Id = "buc",
                    Name = "Business flow",
                    Nodes =
                    [
                        new BusinessNode { Id = "start", Kind = "start" },
                        new BusinessNode { Id = "task-node", Kind = "task", Task = task.Id },
                        new BusinessNode { Id = "end", Kind = "end", Name = "Done" },
                    ],
                    Transitions =
                    [
                        new BusinessTransition { Id = "b-start", From = "start", To = "task-node" },
                        new BusinessTransition { Id = "b-end", From = "task-node", To = "end" },
                    ],
                },
            ],
            Systems = [],
        };

        var bpmn = new BpmnSvgRenderer().Render(model, model.BusinessUseCases[0]);
        Assert.Contains("fl-uncovered", bpmn);
        Assert.Contains("data-coverage=\"uncovered\"", bpmn);

        var service = new SystemUseCase
        {
            Id = "service",
            Kind = "service",
            Refines = task.Id,
            Name = "Service flow",
            Nodes =
            [
                new ServiceNode { Id = "start", Kind = "start" },
                new ServiceNode { Id = "action", Kind = "action", Name = "Action" },
                new ServiceNode { Id = "end", Kind = "end", Outcome = "done" },
            ],
            Transitions =
            [
                new ServiceTransition { Id = "s-start", From = "start", To = "action" },
                new ServiceTransition { Id = "s-end", From = "action", To = "end" },
            ],
        };
        var activityModel = new BizSpecModel
        {
            Manifest = model.Manifest,
            Actors = model.Actors,
            Objects = [],
            Tasks = model.Tasks,
            BusinessUseCases = [],
            Systems = [new SystemDefinition { Id = "system", Name = "System", SystemUseCases = [service] }],
        };

        var activity = new ActivitySvgRenderer().Render(activityModel, service);
        Assert.Contains("fl-uncovered", activity);
        Assert.Contains("data-coverage=\"uncovered\"", activity);

        var ui = new UserInterface
        {
            Id = "ui",
            Name = "UI",
            InitialScreen = "s1",
            Screens =
            [
                new Screen { Id = "s1", Name = "One" },
                new Screen { Id = "s2", Name = "Two" },
            ],
            Transitions =
            [
                new ScreenTransition { Id = "ui-next", From = "s1", Event = "Next", To = "s2" },
                new ScreenTransition { Id = "ui-common", From = "*", Event = "Open", To = "*" },
            ],
        };
        var stateMachine = new StateMachineSvgRenderer().Render(ui, coveredTransitions: new HashSet<string>());
        Assert.Contains("fl-uncovered", stateMachine);
        Assert.Contains("stm-it-uncovered", stateMachine);
        Assert.Contains("data-coverage=\"uncovered\"", stateMachine);
    }

    private static BusinessUseCase UseCase(string id, string taskId) => new()
    {
        Id = id,
        Name = id,
        Nodes = [new BusinessNode { Id = $"node-{id}", Kind = "task", Task = taskId }],
    };

    private static int CountCrossings(IReadOnlyList<(double Y1, double Y2)> associations)
    {
        var crossings = 0;
        for (var i = 0; i < associations.Count; i++)
        {
            for (var j = i + 1; j < associations.Count; j++)
            {
                var left = associations[i];
                var right = associations[j];
                if ((left.Y1 - right.Y1) * (left.Y2 - right.Y2) < 0) crossings++;
            }
        }
        return crossings;
    }
}
