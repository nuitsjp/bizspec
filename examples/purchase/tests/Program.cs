using System.Reflection;
using System.Text.Json;
using PurchaseTests;
using SpecRipresa;

if (args.Length < 1)
{
    Console.Error.WriteLine("PurchaseIntegration template.json [project definitions.json | run ID [--keep-evidence]]");
    return 2;
}
Catalog.Load(args[0]);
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
if (args.Length == 1)
{
    foreach (var p in plans) Catalog.Describe(p.Plan, p.Business);
    return SpecRipresaHost.Run([], new PurchaseSystemFactory(), levels);
}
if (args is [_, "project", var output])
{
    File.WriteAllBytes(output, JsonSerializer.SerializeToUtf8Bytes(plans.Select(p => Catalog.Describe(p.Plan, p.Business)),
        new JsonSerializerOptions { WriteIndented = true, Encoder = Runner.Json.Encoder }));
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
