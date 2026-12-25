using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BizSpec.App;

/// <summary>仕様書とテストの画面を WebView2 で表示する。テストの実行中は、録画に映らないように画面の取り込みから外れる。</summary>
internal sealed class MainWindow : Window
{
    private const uint IncludeInCapture = 0x00, ExcludeFromCapture = 0x11;
    private readonly WebView2 view = new();

    public MainWindow(string url, string token, TestProcess test)
    {
        Title = "bizspec";
        Width = Math.Min(1480, SystemParameters.WorkArea.Width * 0.9);
        Height = Math.Min(940, SystemParameters.WorkArea.Height * 0.9);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var menu = new Menu();
        void Add(string header, string path)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => view.CoreWebView2?.Navigate(url + path);
            menu.Items.Add(item);
        }
        Add("仕様書", "/");
        Add("テストの実行", "/run");
        var panel = new DockPanel();
        DockPanel.SetDock(menu, Dock.Top);
        panel.Children.Add(menu);
        panel.Children.Add(view);
        Content = panel;

        test.Running += running => Dispatcher.Invoke(() =>
            SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, running ? ExcludeFromCapture : IncludeInCapture));
        Loaded += async (_, _) =>
        {
            try { await Open(url, token); }
            catch (Exception error)
            {
                MessageBox.Show(this, "画面を表示できませんでした。WebView2 ランタイムを確認してください。\n\n" + error.Message, Title);
                Close();
            }
        };
    }

    private async Task Open(string url, string token)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BizSpec", "WebView2");
        await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(userDataFolder: folder));
        var web = view.CoreWebView2;
        var cookie = web.CookieManager.CreateCookie(AppHost.Cookie, token, new Uri(url).Host, "/");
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
