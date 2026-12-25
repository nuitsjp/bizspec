using System.IO;
using Codeer.Friendly;
using Codeer.Friendly.Dynamic;
using RM.Friendly.WPFStandardControls;
using BizSpec.Testing;
using BizSpec.Testing.Capture;
using BizSpec.Testing.Wpf;

namespace CounterTests;

/// <summary>カウンターの画面操作をまとめたシステムクラス。シナリオはこの型だけを使う。</summary>
public sealed class CounterSystem(FriendlyApp app)
{
    internal FriendlyApp App => app;
    private dynamic Window => app.App.Type("System.Windows.Application").Current.MainWindow;

    private dynamic Dialog => app.App.Type("CounterApp.ConfirmWindow").Current;

    public string Count => (string)Window.Count.Text;
    public void Increment() => new WPFButtonBase(Window.Increment).EmulateClick();

    /// <summary>確認ダイアログが開いているか。</summary>
    public bool Confirming => !((AppVar)Dialog).IsNull;

    /// <summary>確認ダイアログの中身が表示されているか。</summary>
    public bool ConfirmationShown => (bool)Dialog.Ok.IsVisible;

    /// <summary>「リセット」を押し、確認ダイアログが開くまで待つ。ダイアログはモーダルのため、押す操作は非同期にする。</summary>
    public void Reset()
    {
        new WPFButtonBase(Window.Reset).EmulateClick(new Async());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!Confirming)
        {
            if (watch.ElapsedMilliseconds > 5000) throw new InvalidOperationException("確認ダイアログが開きませんでした。");
            Thread.Sleep(50);
        }
    }

    public void ConfirmReset() => new WPFButtonBase(Dialog.Ok).EmulateClick();
}

public sealed class CounterSystemFactory : ISystemFactory<CounterSystem>
{
    public CounterSystem Start() => new(FriendlyApp.Start(Path.Combine(AppContext.BaseDirectory, "CounterApp.exe")));

    public IEvidenceRecorder Record(CounterSystem system, string directory) => new WindowRecorder(system.App.MainWindow, directory);

    public void Stop(CounterSystem system) => system.App.Dispose();
}
