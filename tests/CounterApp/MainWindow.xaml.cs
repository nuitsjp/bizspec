using System.Windows;

namespace CounterApp;

public partial class MainWindow : Window
{
    private int count;

    public MainWindow() => InitializeComponent();

    private void Add(object sender, RoutedEventArgs e) => Count.Text = (++count).ToString();

    // 確認ダイアログで「リセットする」を選んだときだけ 0 に戻す。
    // COUNTERAPP_DEFECT=reset のときは、確定しても 0 に戻らない不具合を再現する（不合格の例と証跡の確認に使う）。
    private void Clear(object sender, RoutedEventArgs e)
    {
        if (new ConfirmWindow { Owner = this }.ShowDialog() != true) return;
        if (Environment.GetEnvironmentVariable("COUNTERAPP_DEFECT") == "reset") return;
        Count.Text = (count = 0).ToString();
    }
}
