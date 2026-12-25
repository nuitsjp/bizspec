using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BizSpec.Testing;

/// <summary>
/// Studio のウィンドウ。WebView2 で wwwroot の画面を表示する。HTTP サーバーは使わず、
/// 画面の要求（https://studio.bizspec/）は DLL に埋め込んだファイルと Studio の応答で返し、
/// 実行記録の画像と動画（https://runs.bizspec/）は runs フォルダーから直接読む。
/// </summary>
internal sealed class StudioWindow : Window
{
    private const string Origin = "https://studio.bizspec/";
    public const string RunsOrigin = "https://runs.bizspec/";
    private const uint IncludeInCapture = 0x00, ExcludeFromCapture = 0x11;

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html", [".js"] = "text/javascript", [".css"] = "text/css", [".svg"] = "image/svg+xml"
    };

    private readonly WebView2 view = new();
    private readonly IStudio studio;
    private readonly string runs;
    private bool closing;

    public StudioWindow(string title, string runs, IStudio studio)
    {
        this.runs = runs;
        this.studio = studio;
        Title = title + " - bizspec Studio";
        Width = Math.Min(1480, SystemParameters.WorkArea.Width * 0.9);
        Height = Math.Min(940, SystemParameters.WorkArea.Height * 0.9);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = view;
        Loaded += async (_, _) =>
        {
            try { await Open(); }
            catch (Exception error)
            {
                MessageBox.Show(this, "Studio の画面を表示できませんでした。WebView2 ランタイムを確認してください。\n\n" + error.Message,
                    Title, MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
            }
        };
        studio.Running += running => Dispatcher.Invoke(() =>
        {
            Exclude(running);
            if (!running && closing) Close();
        });
        Closing += (_, e) =>
        {
            // 実行中に閉じるときは中断し、事後処理を終えてから閉じる。
            if (!studio.IsRunning) return;
            e.Cancel = true;
            if (closing) return;
            if (MessageBox.Show(this, "テストを実行中です。中断して閉じますか？\n事後処理を終えてから閉じます。", Title,
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            closing = true;
            studio.Stop();
        };
    }

    // 実行中はウィンドウを画面の取り込みから外す。対象アプリに重なっても、モニターの録画から切り出す画面に Studio が映らない。
    private void Exclude(bool exclude) =>
        SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, exclude ? ExcludeFromCapture : IncludeInCapture);

    private async Task Open()
    {
        await view.EnsureCoreWebView2Async();
        var web = view.CoreWebView2;
        web.Settings.IsStatusBarEnabled = false;
        web.SetVirtualHostNameToFolderMapping(new Uri(RunsOrigin).Host, runs, CoreWebView2HostResourceAccessKind.Allow);
        web.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += Respond;
        // 画面の外へのリンクは既定のブラウザーで開く。
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
        };
        web.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith(Origin, StringComparison.Ordinal)) return;
            e.Cancel = true;
            Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
        };
        web.Navigate(Origin);
    }

    private async void Respond(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var web = view.CoreWebView2;
        string path = new Uri(e.Request.Uri).AbsolutePath;
        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            string name = path == "/" ? "index.html" : path.TrimStart('/');
            var file = typeof(StudioWindow).Assembly.GetManifestResourceStream("BizSpec.Testing.Studio.wwwroot." + name);
            e.Response = file == null
                ? web.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : web.Environment.CreateWebResourceResponse(file, 200, "OK",
                    "Content-Type: " + ContentTypes.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream") + "; charset=utf-8");
            return;
        }

        string method = e.Request.Method;
        string? body = e.Request.Content == null ? null : new StreamReader(e.Request.Content, Encoding.UTF8).ReadToEnd();
        var deferral = e.GetDeferral();
        Reply reply;
        try { reply = await Task.Run(() => studio.Handle(method, path["/api/".Length..], body)); }
        catch (Exception error) { reply = new(500, error.Message); }
        var content = reply.Text == null ? null : new MemoryStream(Encoding.UTF8.GetBytes(reply.Text));
        string type = reply.Status == 200 ? "application/json" : "text/plain";
        e.Response = web.Environment.CreateWebResourceResponse(content, reply.Status, Reason(reply.Status),
            "Content-Type: " + type + "; charset=utf-8\r\nCache-Control: no-store");
        deferral.Complete();
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 204 => "No Content", 400 => "Bad Request", 404 => "Not Found", 409 => "Conflict", _ => "Internal Server Error"
    };

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}
