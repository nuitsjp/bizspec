using BizSpec.Core.Validation;
using BizSpec.Testing;
using System.Text.Json;

namespace PurchaseTests;

public sealed record Reference<T>(Call<T> Call, string Feature, int Index)
{
    public T Output => Call.Output;
}

internal sealed class Probe(string key, string name, object expected, Func<PurchaseSystem, object?> read,
    [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(read))] string expression = "")
{
    public ConcreteAssertion Definition { get; } = new(name, Expect.Format(expected), key == "" ? [] : [key], expression);
    public Observation Read(PurchaseSystem app) => new(Definition.Name, Definition.Expected, Expect.Format(read(app)));
}

public abstract class PurchaseBusiness : Business<PurchaseSystem>
{
    protected Reference<RequestRef> Submit(Flow<PurchaseSystem> flow)
    {
        Sources[Id] = [];
        var feature = new SubmitNewRequest();
        return new(flow.Call(feature, Prepare.All, cleanup: false), feature.Id, 1);
    }

    /// <summary>業務の ID ごとの、2件目以降の呼び出しが引き継ぐ値。</summary>
    internal static Dictionary<string, List<(Reference<RequestRef> From, long Amount)>> Sources { get; } = [];

    protected Reference<T> Continue<T>(Flow<PurchaseSystem> flow, Feature<PurchaseSystem, RequestRef, T> feature,
        Reference<RequestRef> previous, long amount, bool cleanup = false)
    {
        var call = flow.Call(feature, Prepare.AccountOnly, cleanup,
            $"{previous.Feature}（呼び出し{previous.Index}）の申請番号を引き継ぐ。期待金額 {amount:N0}円。", () => new RequestRef(previous.Output.Number, amount));

        Sources[Id].Add((previous, amount));
        return new(call, feature.Id, Sources[Id].Count + 1);
    }
}

internal static class Catalog
{
    private static Dictionary<string, TestTemplate> cases = [];

    public static void Load(string file) =>
        cases = JsonSerializer.Deserialize<TestTemplate[]>(File.ReadAllBytes(file))!
            .ToDictionary(t => t.Id.Split('/')[^1], StringComparer.OrdinalIgnoreCase);

    public static string Definitions(IReadOnlyList<ScenarioPlan<PurchaseSystem>> plans) =>
        JsonSerializer.Serialize(plans.Select(Describe), new JsonSerializerOptions { WriteIndented = true, Encoder = Runner.Json.Encoder });

    public static void Identify(RunRecord record, ScenarioPlan<PurchaseSystem> plan)
    {
        var test = Describe(plan);
        (record.CaseId, record.Fingerprint, record.DefinitionFingerprint) = (test.CaseId, test.Fingerprint, test.Digest());
        foreach (var (call, definition) in record.Calls.Zip(test.Calls))
            (call.CaseId, call.Fingerprint) = (definition.CaseId, definition.Fingerprint);
    }

    private static bool InvalidSettings(CallSettings settings, int index, int count) =>
        (index > 0 && settings.Initialize) || (index < count - 1 && settings.Cleanup);

    public static string Goal(string id) => $"{cases[id].Expected}　対応する仕様　{cases[id].Id}";

    public static string Value(string id, string transition, string item) =>
        cases[id].Inputs.Single(i => i.Transition == transition && i.Item == item).Value;

    public static string Error(string id, string transition) =>
        cases[id].Inputs.Single(i => i.Transition == transition && i.Violation != null).Message!;

    private sealed class ExpectedRows(TableSet rows)
    {
        public TableSet Rows => rows;
        public TableSet Read(PurchaseSystem _) => rows;
    }

    public static StepBuilder<PurchaseSystem> VerifyTables(this StepBuilder<PurchaseSystem> step,
        string title, IReadOnlyList<TableSchema> tables, Func<PurchaseSystem, TableSet> actual, TableSet expected) =>
        step.VerifyDatabase(title, tables, actual, new ExpectedRows(expected).Read);

    private static string[] Bindings(string feature, bool initialize)
    {
        string[] sources = feature switch
        {
            "F-05" or "F-06" when initialize => ["F-01", "F-07"],
            "F-04" or "F-05" or "F-06" or "F-08" => ["F-01"],
            "F-07" => ["F-01", "F-05"],
            _ => []
        };
        return [Sample.Number, Sample.Applicant, Sample.Reviewer,
            .. sources.Select(id => $"{cases[id].Id}/{cases[id].Fingerprint}")];
    }

    private sealed class Checks(Probe[] checks)
    {
        public ConcreteAssertion[] Assertions => checks.Select(c => c.Definition).ToArray();
        public Observation[] Run(PurchaseSystem app) => checks.Select(c => c.Read(app)).ToArray();
    }

    public static StepBuilder<PurchaseSystem> Confirm(this StepBuilder<PurchaseSystem> builder, string expected,
        params Probe[] checks) =>
        builder.Expect(expected, new Checks(checks).Run);

    private static ConcreteTest Describe(ScenarioPlan<PurchaseSystem> plan)
    {
        var test = cases[plan.Id];
        return new(plan.Id, test.Id, test.Fingerprint, plan.Calls.Select((call, index) =>
        {
            var feature = call.Feature;
            var target = cases[feature.Id];
            var input = index == 0 ? null : PurchaseBusiness.Sources[plan.Id][index - 1].From;
            JsonElement? values = input != null
                ? JsonSerializer.SerializeToElement(new { amount = PurchaseBusiness.Sources[plan.Id][index - 1].Amount })
                : call.Value() is RequestRef request ? JsonSerializer.SerializeToElement(new { number = request.Number, amount = request.Amount }) : null;
            ConcreteDatabase? database = null;
            if (call.VerifyDatabase && feature.Steps.FirstOrDefault(s => s.Database != null) is { } verified)
            {
                var db = verified.Database!;
                var rows = ((ExpectedRows)db.Expected.Target!).Rows;
                var comparison = DatabaseComparison.Compare(db.Tables, rows, rows);
                database = new(db.Title, verified.Number, JsonSerializer.SerializeToElement(comparison, JsonSerializerOptions.Web));
            }
            if (InvalidSettings(call.Settings, index, plan.Calls.Count))
                throw new InvalidOperationException($"{plan.Id}: 業務の途中での初期化・削除はできません。");
            return new ConcreteCall(feature.Id, target.Id, target.Fingerprint, call.Input,
                [.. call.Setups.Select(s => new ConcretePreparation("prepare", s.Title, s.Expected)),
                 .. feature.Preparations.Where(call.Enabled).Select(p => new ConcretePreparation(p.Kind, p.Title, Person: p.Person)),
                 new("given", feature.Given.Text)],
                feature.Steps.Select(step => new ConcreteStep(step.Title, step.Action, step.Expected,
                    ((Checks)step.Check.Target!).Assertions)).ToArray(),
                [.. feature.Cleanups.Where(_ => call.Settings.Cleanup).Select(p => p.Title)],
                database != null, call.Settings.Initialize, call.Settings.Account, call.Settings.Cleanup,
                input is null ? [] : [new(input.Index, input.Feature, "number")], feature.Then.Text, database, Bindings(feature.Id, call.Settings.Initialize), values);
        }).ToArray());
    }
}
