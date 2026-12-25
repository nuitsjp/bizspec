using System.Text.Json;
using BizSpec.Core.Validation;
using BizSpec.Testing;

namespace Specifications;

// One row is either a transition or a separate check of a postcondition.
internal sealed record Row(string? Transition, string Title, string Action, string Expected,
    string Checks = "", Func<Session, bool>? Measure = null,
    [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(Measure))] string? Expression = null);

internal sealed record Procedure(string Id, string Given, string Then, params Row[] Rows)
{
    public string[]? Values { get; init; }
    public bool Automatic => Rows.All(r => r.Measure != null);
}

internal sealed record Part(Procedure Procedure, string? Input = null, params int[] Sources);

internal sealed class Scenario(TestTemplate test, Procedure procedure, string? handoff) : Feature<Session, string?, string>
{
    public override string Id => procedure.Id;
    public override string Title => test.Name;
    public override string Goal => test.Expected;
    protected override string? StandaloneInput => null;
    protected override void Prepare(Preparations<Session> p) { }

    protected override Condition<Session, string?> Given() =>
        new(procedure.Given, (session, input) => session.Begin(procedure, handoff, input),
            procedure.Automatic ? null : (session, judgment) => session.Confirm("前提条件", judgment));

    protected override void Steps(Steps<Session> steps)
    {
        foreach (var row in procedure.Rows)
            steps.Step(row.Title, row.Action).Expect(row.Expected, session => session.Measure(row));
    }

    protected override Outcome<Session, string?, string> Then() =>
        new(procedure.Then, (s, _) => s.Finish(procedure), (s, _) => s.Output,
            procedure.Automatic ? null : (session, judgment) => session.Confirm("事後条件", judgment));
}

internal sealed class Workflow(TestTemplate test, Scenario[] features, Part[] parts) : Business<Session>
{
    public override string Id => Catalog.Key(test);
    public override string Title => test.Name;
    public override string Goal => test.Expected;
    public override string Given => parts[0].Procedure.Given;
    public override string Then => parts[^1].Procedure.Then;

    protected override void Flow(Flow<Session> flow)
    {
        var calls = new List<Call<string>>();
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var sources = part.Sources.Select(n => calls[n - 1]).ToArray();
            calls.Add(flow.Call(features[i], BizSpec.Testing.Prepare.None, false, part.Input, () =>
                sources.Length == 0 ? null : string.Join("\n", sources.SelectMany(s => s.Output.Split('\n')).Distinct())));
        }
    }
}

internal sealed record Specification(ScenarioPlan<Session> Plan, ConcreteTest Definition);

internal sealed class Catalog(IEnumerable<TestTemplate> templates)
{
    private readonly Dictionary<string, TestTemplate> cases = templates.ToDictionary(Key);
    public readonly Dictionary<string, Specification> Tests = [];

    public static string Key(TestTemplate test) =>
        (test.Task == null ? "B-" : "F-") + test.Id.Split('/')[^1];

    public TestTemplate Feature(string id) => cases["F-" + id];

    public void Add(Procedure feature) => AddTest(feature.Id, [new(feature)]);
    public void Business(string id, params Part[] parts) => AddTest("B-" + id, parts);

    private void AddTest(string id, Part[] parts)
    {
        var test = cases[id];
        bool business = test.Task == null;
        var targets = parts.Select((p, i) => business && test.Calls[i].ManualFeature == p.Procedure.Id
            ? test : cases[p.Procedure.Id]).ToArray();
        var features = parts.Select((p, i) => new Scenario(targets[i], p.Procedure, p.Input)).ToArray();
        var plan = business ? new Workflow(test, features, parts).Describe() : features.Single().Describe();
        var calls = plan.Calls.Select((call, i) =>
        {
            var part = parts[i];
            var feature = call.Feature;
            var target = targets[i];
            var rows = part.Procedure.Rows;
            if (target.Task != null && !rows.Where(r => r.Transition != null).Select(r => r.Transition).SequenceEqual(target.Path))
                throw new InvalidDataException($"{id} / {feature.Id}: テストの操作順がモデルの経路と異なります。");
            var counts = new Dictionary<string, int>();
            var steps = feature.Steps.Zip(rows, (step, row) =>
            {
                var keys = row.Checks.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (row.Transition is { } edge)
                {
                    counts[edge] = counts.GetValueOrDefault(edge) + 1;
                    keys.Add($"response/{edge}/{counts[edge]}");
                }
                return row.Measure == null
                    ? new ConcreteStep(step.Title, step.Action, step.Expected, [], [.. keys])
                    : new ConcreteStep(step.Title, step.Action, step.Expected, [new(step.Title, "はい", [.. keys], row.Expression?.ReplaceLineEndings("\n"))]);
            }).ToArray();
            return new ConcreteCall(feature.Id, target.Id, target.Fingerprint, call.Input, [new("given", feature.Given.Text)],
                steps, [], false, call.Settings.Initialize, call.Settings.Account, call.Settings.Cleanup,
                [.. part.Sources.Select(n => new ConcreteSource(n, parts[n - 1].Procedure.Id))], feature.Then.Text,
                BoundValues: part.Procedure.Values);
        }).ToArray();
        bool auto = parts.All(p => p.Procedure.Automatic);
        if (!auto && parts.Any(p => p.Procedure.Rows.Any(r => r.Measure != null)))
            throw new InvalidDataException($"{id}: 自動実行と目視判定の手順が混在しています。");
        Tests.Add(id, new(plan with { Mode = auto ? Runner.Auto : Runner.Guided, StopOnFailure = true },
            new(id, test.Id, test.Fingerprint, calls)));
    }

    public string Definitions() => JsonSerializer.Serialize(Tests.Values.Select(t => t.Definition),
        new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = Runner.Json.Encoder });

    public void Identify(RunRecord record)
    {
        var test = Tests[record.Scenario].Definition;
        (record.CaseId, record.Fingerprint, record.DefinitionFingerprint) = (test.CaseId, test.Fingerprint, test.Digest());
        foreach (var (call, definition) in record.Calls.Zip(test.Calls))
            (call.CaseId, call.Fingerprint) = (definition.CaseId, definition.Fingerprint);
    }
}
