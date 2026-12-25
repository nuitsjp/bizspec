using System.Windows;

namespace BizSpec.App;

/// <summary>初めて起動するテスト用プログラムの場所を示し、起動してよいかを確かめる。</summary>
internal sealed partial class ConsentWindow : Window
{
    /// <param name="updated">テスト用プログラムの更新日時。</param>
    /// <param name="previous">このセットで前回許可したプログラム。初めてなら null。</param>
    public ConsentWindow(SpecSet set, string updated, string? previous, string results)
    {
        InitializeComponent();
        KeyValuePair<string, string>[] items =
        [
            new("製品", set.Product), new("セットのファイル", set.File), new("仕様", set.Model),
            new("テスト用プログラム", set.Tests), new("　更新日時", updated), new("　前回の許可", previous ?? ""), new("結果の保存先", results)
        ];
        Items.ItemsSource = items.Where(item => item.Value != "");
        Loaded += (_, _) => Cancel.Focus();
    }

    private void OnAllow(object sender, RoutedEventArgs e) => DialogResult = true;
}
