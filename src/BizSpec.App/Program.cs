using System.Windows;

namespace BizSpec.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? file = null, data = null;
        switch (args)
        {
            case []: break;
            case [var set] when set != "--data": file = set; break;
            case ["--data", var folder]: data = folder; break;
            case [var set, "--data", var folder]: (file, data) = (set, folder); break;
            default:
                MessageBox.Show("使い方: BizSpec.App [セットのファイル] [--data <設定と作業中のデータを置くフォルダー>]", "bizspec");
                return 2;
        }
        var user = new UserData(Path.GetFullPath(data
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BizSpec")));
        var start = new StartWindow(user, file == null ? null : Path.GetFullPath(file));
        // 起動画面からセットのウィンドウに替わり、それを閉じると終わる。
        try { return new Application().Run(start); }
        finally { if (start.Opened is { } opened) Task.Run(async () => await opened.DisposeAsync()).Wait(); }
    }
}
