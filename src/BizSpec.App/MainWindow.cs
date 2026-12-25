using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace BizSpec.App;

/// <summary>仕様書とテストの画面を WebView2 で表示する。テストの実行中は、録画に映らないように画面の取り込みから外れる。</summary>
internal sealed class MainWindow : Window
{
    private const uint IncludeInCapture = 0x00, ExcludeFromCapture = 0x11;
    private readonly WebView2 view = new();
    private bool closing;

    public MainWindow(OpenedSet opened, UserData user)
    {
        var (set, test, store, url) = (opened.Set, opened.Test, opened.Store, opened.Url);
        // 同じ製品の別の作業ツリーを、タスクバーでも見分けられるようにする。
        var folder = Path.GetFileName(Path.GetDirectoryName(set.File));
        Title = $"{set.Product}{(string.IsNullOrEmpty(folder) ? "" : $"（{folder}）")} — {set.File}";
        Width = Math.Min(1480, SystemParameters.WorkArea.Width * 0.9);
        Height = Math.Min(940, SystemParameters.WorkArea.Height * 0.9);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var menu = new Menu();
        MenuItem Add(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        var notice = new TextBlock
        {
            Padding = new(12, 6, 12, 6), TextWrapping = TextWrapping.Wrap, Background = Brushes.LightYellow, Visibility = Visibility.Collapsed
        };
        // 保存先への接続を待つ間も操作できるように、画面とは別のスレッドで更新する。
        async Task Refresh(bool rebuilt)
        {
            var error = await Task.Run(() => opened.Update(rebuilt));
            notice.Text = $"結果の保存先（{store.Folder}）を利用できません。{error}\n実行結果はこの PC に残っています。接続できるようになったら「結果を更新」を選んでください。";
            notice.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
        }
        // 別のセットは別のウィンドウで開く。このウィンドウのテストの実行は続く。
        Add("セットを開く…", () => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--data", user.Root])));
        Add("仕様書", () => view.CoreWebView2?.Navigate(url + "/"));
        Add("テスト", () => view.CoreWebView2?.Navigate(url + "/run"));
        Add("実行履歴", () => view.CoreWebView2?.Navigate(url + "/run#history"));
        Add("結果を更新", async () =>
        {
            await Refresh(true);
            // テストの画面は、読み込んだときの定義と履歴を表示し続ける。
            if (!test.IsRunning && view.Source?.AbsolutePath == "/run") view.Reload();
        });
        var location = Add("結果の保存先…", () =>
        {
            var dialog = new OpenFolderDialog { Title = "結果の保存先", InitialDirectory = store.Folder };
            if (dialog.ShowDialog(this) != true) return;
            store.Choose(dialog.FolderName);
            _ = Refresh(false);
        });
        location.ToolTipOpening += (_, _) => location.ToolTip = store.Folder;
        location.ToolTip = store.Folder;
        var panel = new DockPanel();
        DockPanel.SetDock(menu, Dock.Top);
        DockPanel.SetDock(notice, Dock.Top);
        panel.Children.Add(menu);
        panel.Children.Add(notice);
        panel.Children.Add(view);
        Content = panel;

        test.Running += running => Dispatcher.Invoke(async () =>
        {
            SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, running ? ExcludeFromCapture : IncludeInCapture);
            if (running) return;
            await Refresh(true);
            if (closing) Close();
        });
        // 実行中に閉じるときは中断し、事後処理と結果の保存を終えてから閉じる。
        Closing += (_, e) =>
        {
            if (!test.IsRunning) return;
            e.Cancel = true;
            if (closing || MessageBox.Show(this, "テストを実行中です。中断して閉じますか？\n事後処理を終えてから閉じます。", "bizspec",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            closing = true;
            if (test.IsRunning) _ = test.Send("POST", "runs/current/stop", "{}");
            else e.Cancel = false;
        };
        Loaded += async (_, _) =>
        {
            _ = Refresh(false);
            try { await Open(url, opened.Token, user.WebView); }
            catch (Exception error)
            {
                MessageBox.Show(this, "画面を表示できませんでした。WebView2 ランタイムを確認してください。\n\n" + error.Message, "bizspec");
                Close();
            }
        };
    }

    private async Task Open(string url, string token, string folder)
    {
        await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(userDataFolder: folder));
        var web = view.CoreWebView2;
        var cookie = web.CookieManager.CreateCookie(AppHost.CookieOf(new Uri(url).Port), token, new Uri(url).Host, "/");
        cookie.IsHttpOnly = true;
        cookie.SameSite = CoreWebView2CookieSameSiteKind.Strict;
        web.CookieManager.AddOrUpdateCookie(cookie);
        // 外部のページは既定のブラウザーで開き、このウィンドウには表示しない。
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };
        web.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && target.Authority == new Uri(url).Authority) return;
            e.Cancel = true;
            OpenExternal(e.Uri);
        };
        web.Navigate(url);
    }

    private static void OpenExternal(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}
