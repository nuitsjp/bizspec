using System.Text;
using System.Text.Json;
using BizSpec.Cli;
using BizSpec.Core.Validation;
using Specifications;
using BizSpec.Testing;

// アプリからは connect <パイプ名> <ひな形> で起動される。
if (args is ["connect", _, var received])
{
    var tests = Load(received);
    return TestHost.Run(args, new Session.Factory(), tests.Tests.Values.Select(t => t.Plan),
        new TestModel<Session>(_ => tests.Definitions(), (record, _) => tests.Identify(record)));
}

Console.OutputEncoding = Encoding.UTF8;
if (Console.IsInputRedirected) Console.SetIn(new StreamReader(Console.OpenStandardInput(), Encoding.UTF8));

if (args is not (["spec" or "examples/order-management"] or ["spec", "run-cli"] or
    ["spec" or "examples/order-management", "run", _]))
{
    Console.Error.WriteLine("Specifications spec|examples/order-management [run ID] | spec run-cli");
    return 2;
}

var model = args[0];
var folder = Path.GetFullPath(Path.Combine("out", Path.GetFileName(model)));
var template = Path.Combine(folder, "template.json");
var definitions = Path.Combine(folder, "definitions.json");
if (CliApp.Run(["export-template", model, "-o", template], Console.Out, Console.Error) != 0) return 1;
var catalog = Load(template);

File.WriteAllText(definitions, catalog.Definitions());
string[] input = [model, "--definitions", definitions];
if (CliApp.Run(["validate", .. input, "--strict"], Console.Out, Console.Error) != 0) return 1;
var html = Path.Combine("out", model == "spec" ? "spec.html" : "example-order-management.html");
if (CliApp.Run(["export", .. input, "-o", html], Console.Out, Console.Error) != 0) return 1;
if (args.Length == 1) return 0;

var selected = catalog.Tests.Values.Select(t => t.Plan)
    .Where(p => args[1] == "run-cli" ? p.Mode == Runner.Auto : p.Id == args[2]).ToArray();
if (selected.Length == 0)
{
    Console.Error.WriteLine("実行できるテストがありません。仕様書の具体テスト ID を指定してください。");
    return 2;
}

var batch = Path.Combine(folder, $"execution-{Guid.NewGuid():N}");
var records = new List<string>();
bool passed = true;
foreach (var plan in selected)
{
    var record = Runner.Create(plan, plan.Mode!, batch);
    catalog.Identify(record);
    Console.WriteLine($"{plan.Id}　{plan.Title}");
    Runner.Run(record, plan, new Session.Factory(), Path.Combine(batch, record.Id!), Session.Ask, CancellationToken.None);
    records.Add($"{record.Id}/record.json");
    Console.WriteLine($"{record.Status} {record.Failure}");
    passed &= record.Status == "合格";
}
var selection = Path.Combine(batch, "selection.json");
File.WriteAllText(selection, JsonSerializer.Serialize(new { records }, Runner.Json));
Console.WriteLine(selection);
int export = CliApp.Run(["export", .. input, "--results", selection, "-o", Path.Combine(batch, "report.html")],
    Console.Out, Console.Error);
return export == 0 && passed ? 0 : 1;

// ひな形に含まれるテストケースから、bizspec と受注管理のどちらのモデルかを決める。
static Catalog Load(string template)
{
    var tests = JsonSerializer.Deserialize<TestTemplate[]>(File.ReadAllBytes(template))!;
    var catalog = new Catalog(tests);
    if (tests.Any(t => t.Id.StartsWith("systems/order-sys/", StringComparison.Ordinal))) Orders.Define(catalog);
    else
    {
        CliCases.Define(catalog);
        Viewer.Define(catalog);
    }
    return catalog;
}
