using System.Windows;
using BizSpec.Cli;

namespace BizSpec.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ([_, "--tests", _] or [_, "--tests", _, "--data", _]))
        {
            MessageBox.Show("使い方: BizSpec.App <モデル> --tests <テストの exe> [--data <記録の保存先>]", "bizspec");
            return 2;
        }
        var (model, tests) = (args[0], args[2]);
        var data = Path.GetFullPath(args.Length == 5 ? args[4] : ".");
        Directory.CreateDirectory(data);

        var template = Path.Combine(Path.GetTempPath(), $"bizspec-{Guid.NewGuid():N}.json");
        var error = new StringWriter();
        if (CliApp.Run(["export-template", model, "-o", template], TextWriter.Null, error) != 0)
        {
            MessageBox.Show(error.ToString(), "bizspec");
            return 1;
        }

        using var test = new TestProcess(Path.GetFullPath(tests), template, data);
        var host = new AppHost(test, Path.Combine(data, "runs"));
        var server = new BizSpecDevServer(model, extend: host.Map);
        // UI スレッドの同期コンテキストができる前に、サーバーを起動する。
        server.StartAsync().GetAwaiter().GetResult();
        try { return new Application().Run(new MainWindow(server.Url, host.Token, test)); }
        finally
        {
            Task.Run(async () => await server.DisposeAsync()).Wait();
            // テスト用 exe は起動時にひな形を読み終えている。
            File.Delete(template);
        }
    }
}
