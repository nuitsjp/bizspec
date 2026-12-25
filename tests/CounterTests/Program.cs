using BizSpec.Testing;
using CounterTests;

return TestHost.Run(args, new CounterSystemFactory(), ["機能"]);
