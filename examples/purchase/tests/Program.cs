using System.Reflection;
using System.Text.Json;
using PurchaseTests;
using BizSpec.Testing;

if (args.Length < 1)
{
    Console.Error.WriteLine("PurchaseIntegration template.json [project definitions.json | run ID [--keep-evidence]]");
    return 2;
}
// アプリからは connect <パイプ名> <ひな形> で起動される。
bool connected = args is ["connect", _, _];
Catalog.Load(connected ? args[2] : args[0]);
string[] levels = ["業務", "機能"];

var assembly = Assembly.GetExecutingAssembly();
var settings = new RunSettings(assembly, levels);
var plans = assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IScenario<PurchaseSystem>).IsAssignableFrom(t))
    .Select(t => (IScenario<PurchaseSystem>)Activator.CreateInstance(t)!)
    .Select(s => (s.Id, Plan: settings.Apply(s.Describe()), Business: s as PurchaseBusiness))
    .OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
Catalog.ConfigureRecords(record =>
{
    var (_, plan, business) = plans.Single(p => p.Id == record.Scenario);
    return Catalog.Describe(plan.With(record.Calls.Select(c => c.Settings).ToArray()), business).Digest();
});
string Definitions() => JsonSerializer.Serialize(plans.Select(p => Catalog.Describe(p.Plan, p.Business)),
    new JsonSerializerOptions { WriteIndented = true, Encoder = Runner.Json.Encoder });
if (connected || args.Length == 1)
{
    foreach (var p in plans) Catalog.Describe(p.Plan, p.Business);
    return TestHost.Run(connected ? args : [], new PurchaseSystemFactory(), levels, Definitions);
}
if (args is [_, "project", var output])
{
    File.WriteAllText(output, Definitions());
    return 0;
}
if (args is [_, "run", var id, ..])
{
    var (_, plan, business) = plans.Single(p => p.Id == id);
    Catalog.Describe(plan, business);
    var record = Runner.Create(plan, Runner.Auto, "runs");
    var directory = Path.Combine("runs", record.Id!);
    Runner.Run(record, plan, new PurchaseSystemFactory(), directory, null, CancellationToken.None,
        keepEvidence: args.Contains("--keep-evidence"));
    var file = Path.Combine(directory, "record.json");
    Console.WriteLine($"{record.Status} {record.Failure} {file}");
    return record.Status == "合格" ? 0 : 1;
}
return 2;
