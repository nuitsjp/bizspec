using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Cli;
using BizSpec.Core.Validation;
using Specifications;
using BizSpec.Testing;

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
var catalog = new Catalog(JsonSerializer.Deserialize<TestTemplate[]>(File.ReadAllBytes(template))!);
if (model == "spec")
{
    CliCases.Define(catalog);
    Viewer.Define(catalog);
}
else Orders.Define(catalog);

var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = Runner.Json.Encoder };
File.WriteAllBytes(definitions, JsonSerializer.SerializeToUtf8Bytes(catalog.Tests.Values.Select(t => t.Definition), options));
string[] input = [model, "--definitions", definitions];
if (CliApp.Run(["validate", .. input, "--strict"], Console.Out, Console.Error) != 0) return 1;
var html = Path.Combine("out", model == "spec" ? "spec.html" : "example-order-management.html");
if (CliApp.Run(["export", .. input, "-o", html], Console.Out, Console.Error) != 0) return 1;
if (args.Length == 1) return 0;

var selected = args[1] == "run-cli"
    ? catalog.Tests.Values.Where(t => t.Automatic).ToArray()
    : catalog.Tests.Values.Where(t => t.Plan.Id == args[2]).ToArray();
if (selected.Length == 0)
{
    Console.Error.WriteLine("実行できるテストがありません。仕様書の具体テスト ID を指定してください。");
    return 2;
}

var batch = Path.Combine(folder, $"execution-{Guid.NewGuid():N}");
var records = new List<string>();
bool passed = true;
foreach (var test in selected)
{
    var plan = test.Plan;
    var record = Runner.Create(plan, test.Automatic ? Runner.Auto : Runner.Guided, batch);
    var directory = Path.Combine(batch, record.Id!);
    using var stop = new CancellationTokenSource();
    var session = new Session(directory, stop);
    Console.WriteLine($"{plan.Id}　{plan.Title}");
    Runner.Run(record, plan, session, directory, session.Judge, stop.Token);
    if (session.Aborted || session.Failure != null)
    {
        record.Status = session.Aborted ? "中断" : "不合格";
        record.Failure = session.Failure ?? "操作者が中断しました。";
    }
    foreach (var step in record.Calls.SelectMany(c => c.Steps))
        step.Before = step.After = null;
    var json = JsonSerializer.SerializeToNode(record, Runner.Json)!;
    json["caseId"] = test.Definition.CaseId;
    json["fingerprint"] = test.Definition.Fingerprint;
    json["definitionFingerprint"] = test.Definition.Digest();
    for (int i = 0; i < test.Definition.Calls.Length; i++)
    {
        var call = json["calls"]![i]!;
        call["caseId"] = test.Definition.Calls[i].CaseId;
        call["fingerprint"] = test.Definition.Calls[i].Fingerprint;
    }
    File.WriteAllText(Path.Combine(directory, "record.json"), json.ToJsonString(Runner.Json));
    records.Add($"{record.Id}/record.json");
    Console.WriteLine($"{record.Status} {record.Failure}");
    passed &= record.Status == "合格";
}
var selection = Path.Combine(batch, "selection.json");
File.WriteAllBytes(selection, JsonSerializer.SerializeToUtf8Bytes(new { records }, options));
Console.WriteLine(selection);
int export = CliApp.Run(["export", .. input, "--results", selection, "-o", Path.Combine(batch, "report.html")],
    Console.Out, Console.Error);
return export == 0 && passed ? 0 : 1;
