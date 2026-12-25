using System.Windows;

namespace CounterApp;

/// <summary>リセットの確認ダイアログ。表示中は Current で参照できる。</summary>
public partial class ConfirmWindow : Window
{
    public static ConfirmWindow? Current { get; private set; }

    public ConfirmWindow()
    {
        InitializeComponent();
        Current = this;
        Closed += (_, _) => Current = null;
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
