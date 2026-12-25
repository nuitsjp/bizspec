using BizSpec.Core.Validation;
using BizSpec.Testing;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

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
        Sources.Clear();
        var feature = new SubmitNewRequest();
        return new(flow.Call(feature, Prepare.All, cleanup: false), feature.Id, 1);
    }

    internal List<(Reference<RequestRef> From, long Amount)> Sources { get; } = [];

    protected Reference<T> Continue<T>(Flow<PurchaseSystem> flow, Feature<PurchaseSystem, RequestRef, T> feature,
        Reference<RequestRef> previous, long amount, bool cleanup = false)
    {
        var call = flow.Call(feature, Prepare.AccountOnly, cleanup,
            $"{previous.Feature}（呼び出し{previous.Index}）の申請番号を引き継ぐ。期待金額 {amount:N0}円。", () => new RequestRef(previous.Output.Number, amount));

        Sources.Add((previous, amount));
        return new(call, feature.Id, Sources.Count + 1);
    }
}

internal static class Catalog
{
    private static Dictionary<string, TestTemplate> cases = [];

    public static void Load(string file) =>
        cases = JsonSerializer.Deserialize<TestTemplate[]>(File.ReadAllBytes(file))!
            .ToDictionary(t => t.Id.Split('/')[^1], StringComparer.OrdinalIgnoreCase);

    // Both Studio and the command line save RunRecord through Runner.Json.
    public static void ConfigureRecords(Func<RunRecord, string> fingerprint)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            void Add(string name, Func<object, string> value)
            {
                var property = info.CreateJsonPropertyInfo(typeof(string), name);
                property.Get = value;
                info.Properties.Add(property);
            }

            if (info.Type == typeof(RunRecord))
            {
                Add("caseId", obj => cases[((RunRecord)obj).Scenario].Id);
                Add("fingerprint", obj => cases[((RunRecord)obj).Scenario].Fingerprint);
                Add("definitionFingerprint", obj => fingerprint((RunRecord)obj));
            }
            if (info.Type == typeof(CallRecord))
            {
                Add("caseId", obj => cases[((CallRecord)obj).Scenario].Id);
                Add("fingerprint", obj => cases[((CallRecord)obj).Scenario].Fingerprint);
            }
        });
        Runner.Json.TypeInfoResolver = resolver;
        Runner.Json.Converters.Add(new StudioSettings());
    }

    private static bool InvalidSettings(CallSettings? settings, int index, int count) =>
        settings == null || (index > 0 && settings.Initialize) || (index < count - 1 && settings.Cleanup);

    // Studio can override the saved settings when starting or repeating a run.
    private sealed class StudioSettings : JsonConverter<CallSettings[]>
    {
        public override CallSettings[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var calls = JsonSerializer.Deserialize<CallSettings[]>(ref reader, JsonSerializerOptions.Web)!;
            if (calls.Where((call, index) => InvalidSettings(call, index, calls.Length)).Any())
                throw new JsonException("業務の途中でデータを初期化または削除できません。");
            return calls;
        }

        public override void Write(Utf8JsonWriter writer, CallSettings[] value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, JsonSerializerOptions.Web);
    }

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

    public static ConcreteTest Describe(ScenarioPlan<PurchaseSystem> plan, PurchaseBusiness? business)
    {
        var test = cases[plan.Id];
        return new(plan.Id, test.Id, test.Fingerprint, plan.Calls.Select((call, index) =>
        {
            var feature = call.Feature;
            var target = cases[feature.Id];
            var input = index == 0 ? null : business!.Sources[index - 1].From;
            JsonElement? values = input != null
                ? JsonSerializer.SerializeToElement(new { amount = business!.Sources[index - 1].Amount })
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
