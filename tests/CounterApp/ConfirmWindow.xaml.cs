using System.Windows;

namespace CounterApp;

/// <summary>
/// リセットの確認ダイアログ。表示中は Current で参照できる。
/// COUNTERAPP_DELAY にミリ秒を指定すると、読み込みに時間がかかる画面のように、中身を遅れて表示する（撮影の条件の確認に使う）。
/// </summary>
public partial class ConfirmWindow : Window
{
    public static ConfirmWindow? Current { get; private set; }

    public ConfirmWindow()
    {
        InitializeComponent();
        Current = this;
        if (int.TryParse(Environment.GetEnvironmentVariable("COUNTERAPP_DELAY"), out int delay))
        {
            Body.Visibility = Visibility.Hidden;
            Loaded += async (_, _) => { await Task.Delay(delay); Body.Visibility = Visibility.Visible; };
        }
        Closed += (_, _) => Current = null;
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
