using System.Text.Json;
using System.Windows;
using BizSpec.Cli;

namespace BizSpec.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? model = null, tests = null, data = null, results = null, settingsFile = null;
        bool valid = args.Length % 2 == 1;
        for (int i = 1; valid && i < args.Length; i += 2)
        {
            var value = Path.GetFullPath(args[i + 1]);
            switch (args[i])
            {
                case "--tests": tests = value; break;
                case "--data": data = value; break;
                case "--results": results = value; break;
                case "--settings": settingsFile = value; break;
                default: valid = false; break;
            }
        }
        if (valid) model = args[0];
        if (model == null || tests == null)
        {
            MessageBox.Show("使い方: BizSpec.App <モデル> --tests <テストの exe> [--results <結果の保存先>] [--data <作業フォルダー>] [--settings <設定ファイル>]", "bizspec");
            return 2;
        }
        var settings = new UserSettings(settingsFile);
        if (!settings.Allows(tests))
        {
            // 仕様書を開くだけでも、テスト定義を受け取るためにプログラムを起動する。
            if (MessageBox.Show($"このアプリで初めて使うテスト用プログラムです。仕様書を開くと、このプログラムを起動します。\n\n{tests}\n\n信頼できるリポジトリーから作ったものであれば「OK」を選んでください。",
                    "テスト用プログラムの確認", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return 0;
            settings.Allow(tests);
        }

        // 実行中の記録は手元に置く。リポジトリーには書き込まない。
        data ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BizSpec", "tests", Path.GetFileNameWithoutExtension(tests));
        using var test = new TestProcess(tests, data);
        var definitions = new TestDefinitions(test, Path.Combine(data, "definitions.json"));
        var store = new ResultStore(data, results, settings, definitions);
        BizSpecDevServer? server = null;

        var updating = new Lock();
        // 失敗した理由を返す。保存できなかった記録は手元に残り、次の更新で保存する。
        string? Update(bool rebuilt)
        {
            lock (updating)
            {
                if (rebuilt)
                {
                    definitions.Refresh();
                    server!.ReloadAndNotify();
                }
                try
                {
                    if (store.Update()) server!.ReloadAndNotify();
                    return null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    return error.Message;
                }
            }
        }
        var host = new AppHost(test, definitions, store, () => server!.TestLocations(), Update);
        server = new BizSpecDevServer(model, results: store.Latest, extend: host.Map, describe: definitions.Describe, testPage: "/run#");
        // UI スレッドの同期コンテキストができる前に、サーバーを起動する。
        server.StartAsync().GetAwaiter().GetResult();
        try { return new Application().Run(new MainWindow(server.Url, host.Token, test, store, Update)); }
        finally { Task.Run(async () => await server.DisposeAsync()).Wait(); }
    }
}
