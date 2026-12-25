using System.IO;
using System.Windows;

namespace PurchaseApp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();
        // 使い方: PurchaseApp [--db <SQLite ファイル>]。省略時は実行ファイルと同じフォルダーの purchase.db を使う。
        var db = new Database(args.Length == 2 && args[0] == "--db" ? args[1] : Path.Combine(AppContext.BaseDirectory, "purchase.db"));
        db.CreateTables();
        app.Resources = (ResourceDictionary)Application.LoadComponent(new Uri("/PurchaseApp;component/Styles.xaml", UriKind.Relative));
        return app.Run(new Window
        {
            Title = "備品購入申請",
            Content = new Shell(db),
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.CanMinimize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        });
    }
}
