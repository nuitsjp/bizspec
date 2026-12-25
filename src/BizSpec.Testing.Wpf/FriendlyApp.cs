using System.Diagnostics;
using Codeer.Friendly.Windows;

namespace BizSpec.Testing.Wpf;

/// <summary>WPF アプリを起動して Friendly で接続する。.NET 9 以降で必要なシリアライザーの設定もここで行う。</summary>
public sealed class FriendlyApp : IDisposable
{
    static FriendlyApp() => WindowsAppFriend.SetCustomSerializer<FriendlySerializer>();

    private FriendlyApp(Process process, WindowsAppFriend app)
    {
        Process = process;
        App = app;
    }

    public Process Process { get; }
    public WindowsAppFriend App { get; }
    public IntPtr MainWindow => Process.MainWindowHandle;

    public static FriendlyApp Start(string path, params string[] arguments)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var process = Process.Start(info)!;
        var watch = Stopwatch.StartNew();
        while (process.MainWindowHandle == IntPtr.Zero)
        {
            if (process.HasExited) throw new InvalidOperationException($"{path} が終了コード {process.ExitCode} で終了しました。");
            if (watch.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException($"{path} のウィンドウが30秒以内に表示されませんでした。");
            Thread.Sleep(100);
            process.Refresh();
        }
        return new(process, new WindowsAppFriend(process));
    }

    public void Dispose()
    {
        App.Dispose();
        if (!Process.HasExited)
        {
            Process.CloseMainWindow();
            if (!Process.WaitForExit(5000)) Process.Kill();
        }
        Process.Dispose();
    }
}
