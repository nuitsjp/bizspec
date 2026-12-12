using BizSpec.Yaml.Loading;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Tests;

public sealed class StructureImprovementTests : IDisposable
{
    private readonly List<string> _temporaryRoots = [];

    public void Dispose()
    {
        foreach (var root in _temporaryRoots)
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("t1.yml")]
    [InlineData("t1.YAML")]
    [InlineData("t1.Yaml")]
    public void LoaderRejectsNonCanonicalYamlExtensionInDynamicDirectory(string fileName)
    {
        var root = CreateRoot();
        Directory.CreateDirectory(Path.Combine(root, "business", "tasks"));
        File.WriteAllText(Path.Combine(root, "bizspec.yaml"), "schema_version: \"0.1\"\nname: sample\n");
        File.WriteAllText(Path.Combine(root, "business", "actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(root, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(root, "business", "tasks", fileName),
            "id: t1\nname: Task\nkind: manual\nactor: missing\noutcomes: [{ id: ok, name: OK }]\n");

        var result = YamlModelValidator.LoadAndValidate(root);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, d => d.FilePath == $"business/tasks/{fileName}"
            && d.Message.Contains("'.yaml'", StringComparison.Ordinal));
    }

    [Fact]
    public void LoaderRejectsNonCanonicalExtensionForRequiredManifest()
    {
        var root = CreateRoot();
        Directory.CreateDirectory(Path.Combine(root, "business"));
        File.WriteAllText(Path.Combine(root, "bizspec.YAML"), "schema_version: \"0.1\"\nname: sample\n");
        File.WriteAllText(Path.Combine(root, "business", "actors.yaml"), "actors: []\n");
        File.WriteAllText(Path.Combine(root, "business", "objects.yaml"), "objects: []\n");

        var result = YamlModelValidator.LoadAndValidate(root);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, d => d.FilePath == "bizspec.YAML"
            && d.Message.Contains("'.yaml'", StringComparison.Ordinal));
    }

    [Fact]
    public void DirectValidateRejectsUnsupportedSchemaVersion()
    {
        var model = new BizSpecModel
        {
            Manifest = new Manifest { SchemaVersion = "9.9", Name = "sample", SourceFile = "bizspec.yaml" },
            Actors = [],
            Objects = [],
            Tasks = [],
            BusinessUseCases = [],
            Systems = [],
        };

        var result = new ModelValidator().Validate(model);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, d => d.Element == "schema_version");
    }

    [Fact]
    public void DecisionTableRejectsDuplicateColumnsAndContradictoryExactConditions()
    {
        var model = new BizSpecModel
        {
            Manifest = new Manifest { SchemaVersion = "0.1", Name = "sample" },
            Actors = [new Actor { Id = "system", Name = "System" }],
            Objects = [],
            Tasks =
            [
                new BusinessTask
                {
                    Id = "check",
                    Name = "Check",
                    Kind = "service",
                    Actor = "system",
                    Outcomes =
                    [
                        new TaskOutcome { Id = "ok", Name = "OK" },
                        new TaskOutcome { Id = "ng", Name = "NG" },
                    ],
                    DecisionTable = new DecisionTable
                    {
                        Conditions = ["status", "status"],
                        Rules =
                        [
                            new DecisionRule { Id = "r1", When = ["new", "yes"], Outcome = "ok" },
                            new DecisionRule { Id = "r2", When = ["new", "yes"], Outcome = "ng" },
                            new DecisionRule { Id = "r3", When = ["new", "yes"], Outcome = "ok" },
                            new DecisionRule { Id = "r4", When = ["new|yes", "a"], Outcome = "ok" },
                            new DecisionRule { Id = "r5", When = ["new", "yes|a"], Outcome = "ng" },
                        ],
                    },
                },
            ],
            BusinessUseCases = [],
            Systems = [],
        };

        var result = new ModelValidator().Validate(model);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, d => d.Element == "decision_table.conditions" && d.Message.Contains("重複", StringComparison.Ordinal));
        Assert.Contains(result.Errors, d => d.Element == "decision_table.rules:r2" && d.Message.Contains("矛盾", StringComparison.Ordinal));
        Assert.Contains(result.Errors, d => d.Element == "decision_table.rules:r3" && d.Message.Contains("重複", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Errors, d => d.Element is "decision_table.rules:r4" or "decision_table.rules:r5");
    }

    [Fact]
    public void ManualProcessRejectsImplicitActionBranch()
    {
        var model = new BizSpecModel
        {
            Manifest = new Manifest { SchemaVersion = "0.1", Name = "sample" },
            Actors = [new Actor { Id = "operator", Name = "Operator" }],
            Objects = [],
            Tasks =
            [
                new BusinessTask
                {
                    Id = "review",
                    Name = "Review",
                    Kind = "manual",
                    Actor = "operator",
                    SourceFile = "business/tasks/review.yaml",
                    Outcomes =
                    [
                        new TaskOutcome { Id = "ok", Name = "OK" },
                        new TaskOutcome { Id = "ng", Name = "NG" },
                    ],
                    Process = new ManualProcess
                    {
                        Nodes =
                        [
                            new ServiceNode { Id = "start", Kind = "start" },
                            new ServiceNode { Id = "action", Kind = "action", Name = "Review", Description = "Review" },
                            new ServiceNode { Id = "end-ok", Kind = "end", Outcome = "ok" },
                            new ServiceNode { Id = "end-ng", Kind = "end", Outcome = "ng" },
                        ],
                        Transitions =
                        [
                            new ServiceTransition { Id = "to-action", From = "start", To = "action" },
                            new ServiceTransition { Id = "to-ok", From = "action", To = "end-ok" },
                            new ServiceTransition { Id = "to-ng", From = "action", To = "end-ng" },
                        ],
                    },
                },
            ],
            BusinessUseCases = [],
            Systems = [],
        };

        var result = new ModelValidator().Validate(model);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, d => d.Element == "node:action" && d.Message.Contains("ちょうど 1 本", StringComparison.Ordinal));
    }

    [Fact]
    public void ViolatedInputOnInterScreenTransitionIsWarned()
    {
        var ui = new UserInterface
        {
            Id = "ui",
            Name = "UI",
            SystemId = "system",
            SourceFile = "systems/system/ui/ui.yaml",
            InitialScreen = "from",
            Screens =
            [
                new Screen { Id = "from", Name = "From" },
                new Screen { Id = "to", Name = "To" },
            ],
            Transitions =
            [new ScreenTransition { Id = "go", From = "from", To = "to", Event = "Go" }],
            ScreenSpecs =
            [
                new ScreenSpec
                {
                    Id = "from",
                    Items =
                    [
                        new ScreenItem
                        {
                            Id = "amount",
                            Name = "Amount",
                            Kind = "input",
                            Validations = [new ItemValidation { Id = "positive", Rule = "positive" }],
                        },
                    ],
                },
            ],
        };
        var task = new BusinessTask
        {
            Id = "enter",
            Name = "Enter",
            Kind = "user",
            Actor = "operator",
            Outcomes = [new TaskOutcome { Id = "ok", Name = "OK" }],
        };
        var system = new SystemDefinition
        {
            Id = "system",
            Name = "System",
            SourceFile = "systems/system/system.yaml",
            UserInterfaces = [ui],
            SystemUseCases =
            [
                new SystemUseCase
                {
                    Id = "enter",
                    Name = "Enter",
                    Kind = "user",
                    Refines = "enter",
                    Ui = "ui",
                    SystemId = "system",
                    SourceFile = "systems/system/use-cases/enter.yaml",
                    Scope = ["go"],
                    Entry = "go",
                    Scenarios =
                    [
                        new SystemScenario
                        {
                            Id = "invalid",
                            Name = "Invalid",
                            Outcome = "ok",
                            Path = ["go"],
                            Inputs =
                            [
                                new ScenarioInput
                                {
                                    Transition = "go",
                                    Values =
                                    [new ScenarioInputValue { Item = "amount", Value = "", Violates = "positive" }],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
        var model = new BizSpecModel
        {
            Manifest = new Manifest { SchemaVersion = "0.1", Name = "sample" },
            Actors = [new Actor { Id = "operator", Name = "Operator" }],
            Objects = [],
            Tasks = [task],
            BusinessUseCases = [],
            Systems = [system],
        };

        var result = new ModelValidator().Validate(model);

        Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
        Assert.Contains(result.Warnings, d => d.Element == "scenario:invalid"
            && d.Message.Contains("violates", StringComparison.Ordinal)
            && d.Message.Contains("別画面", StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicateServiceOutcomeIsReportedAsJsonInsteadOfThrowing()
    {
        var root = CreateRoot();
        var tasks = Directory.CreateDirectory(Path.Combine(root, "business", "tasks"));
        var system = Directory.CreateDirectory(Path.Combine(root, "systems", "warehouse"));
        var useCases = Directory.CreateDirectory(Path.Combine(system.FullName, "use-cases"));
        File.WriteAllText(Path.Combine(root, "bizspec.yaml"), "schema_version: \"0.1\"\nname: Inventory\n");
        File.WriteAllText(Path.Combine(root, "business", "actors.yaml"), "actors: [{ id: staff, name: Staff }]\n");
        File.WriteAllText(Path.Combine(root, "business", "objects.yaml"), "objects: []\n");
        File.WriteAllText(Path.Combine(tasks.FullName, "reserve.yaml"), """
            id: reserve
            name: Reserve
            kind: service
            actor: staff
            outcomes:
              - { id: allocated, name: Reserved }
              - { id: allocated, name: Duplicate }
            """);
        File.WriteAllText(Path.Combine(system.FullName, "system.yaml"), "id: warehouse\nname: Warehouse\n");
        File.WriteAllText(Path.Combine(useCases.FullName, "reserve.yaml"), """
            id: reserve
            name: Reserve
            refines: reserve
            kind: service
            nodes:
              - { id: start, kind: start }
              - { id: end, kind: end, outcome: allocated }
            transitions:
              - { id: finish, from: start, to: end }
            """);

        using var output = new StringWriter();
        Assert.Equal(1, CliApp.Run(["validate", root, "--json"], output, TextWriter.Null));
        using var json = JsonDocument.Parse(output.ToString());
        Assert.False(json.RootElement.GetProperty("valid").GetBoolean());
        var error = Assert.Single(json.RootElement.GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("severity").GetString() == "Error");
        Assert.Equal("business/tasks/reserve.yaml", error.GetProperty("file").GetString());
        Assert.Equal("outcomes:allocated", error.GetProperty("element").GetString());
        Assert.Contains("重複", error.GetProperty("message").GetString());
    }

    private string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "bizspec-structure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _temporaryRoots.Add(root);
        return root;
    }
}
