using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PurchaseApp;

/// <summary>一覧のタブ。ShowCount のタブは件数を添える。</summary>
internal sealed record ListTab(string Label, List<RequestRow> Rows, bool ShowCount = false);

// 申請者の「自分の申請」と承認者の「承認待ち一覧」で共用する。タブで表示する申請を切り替える。
public partial class RequestListView : UserControl
{
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x00, 0x7D, 0x69));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x52, 0x70, 0x7B));

    internal event Action<string>? Opened;

    internal RequestListView(string heading, ListTab[] tabs, int selected, bool canCreate)
    {
        InitializeComponent();
        Heading.Text = heading;
        NewRequest.Visibility = canCreate ? Visibility.Visible : Visibility.Collapsed;
        var buttons = tabs.Select(tab => new Button
        {
            Content = tab.ShowCount ? $"{tab.Label}　{tab.Rows.Count}" : tab.Label,
            Style = (Style)Resources["Tab"]
        }).ToArray();
        void Select(int index)
        {
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].Foreground = i == index ? Accent : Muted;
                buttons[i].FontWeight = i == index ? FontWeights.SemiBold : FontWeights.Normal;
                buttons[i].BorderBrush = i == index ? Accent : Brushes.Transparent;
            }
            var rows = tabs[index].Rows;
            Rows.ItemsSource = rows;
            Count.Text = $"{rows.Count} 件";
            Range.Text = rows.Count == 0 ? "0 件" : $"1 – {rows.Count} / {rows.Count} 件";
            Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            buttons[i].Click += (_, _) => Select(index);
            Tabs.Children.Add(buttons[i]);
        }
        Select(selected);
    }

    private void OpenRow(object sender, RoutedEventArgs e) => Opened?.Invoke(((RequestRow)((Button)sender).DataContext).Number);
}
