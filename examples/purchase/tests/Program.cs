using BizSpec.Testing;
using PurchaseTests;

// アプリからは connect <パイプ名> <ひな形> で起動される。
bool connected = args is ["connect", _, _];
if (args.Length < 2)
{
    Console.Error.WriteLine("PurchaseIntegration template.json [definitions definitions.json | run ID [--keep-evidence]]");
    return 2;
}
Catalog.Load(connected ? args[2] : args[0]);
return TestHost.Run(connected ? args : args[1..], new PurchaseSystemFactory(),
    new TestModel<PurchaseSystem>(Catalog.Definitions, Catalog.Identify));
