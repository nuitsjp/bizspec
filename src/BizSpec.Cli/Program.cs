using System.Runtime.InteropServices;
using System.Text;
using BizSpec.Cli;

Console.OutputEncoding = Encoding.UTF8;
using var cts = new CancellationTokenSource();
var cancelRequested = 0;
var disposed = 0;

void RequestGracefulStop()
{
    if (Volatile.Read(ref disposed) != 0) return;
    try
    {
        cts.Cancel();
    }
    catch (ObjectDisposedException)
    {
    }
}

Console.CancelKeyPress += (_, e) =>
{
    if (Interlocked.Exchange(ref cancelRequested, 1) == 0)
    {
        e.Cancel = true;
        RequestGracefulStop();
    }
};

using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
{
    ctx.Cancel = true;
    RequestGracefulStop();
});

try
{
    return await CliApp.RunAsync(args, Console.Out, Console.Error, cts.Token);
}
finally
{
    Volatile.Write(ref disposed, 1);
}
