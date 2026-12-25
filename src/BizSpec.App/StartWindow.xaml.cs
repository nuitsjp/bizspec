using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace BizSpec.App;

/// <summary>起動画面。最近使ったセット、セットのファイル、新しいセットのどれかを開き、セットのウィンドウに替わる。</summary>
internal sealed partial class StartWindow : Window
{
    private readonly UserData user;
    private bool busy;

    /// <summary>開いたセット。何も開かずに閉じたら null。</summary>
    public OpenedSet? Opened { get; private set; }

    /// <param name="file">起動時に指定されたセットのファイル。</param>
    public StartWindow(UserData user, string? file)
    {
        this.user = user;
        InitializeComponent();
        ShowSets(null);
        // 開いている途中で閉じると、起動中のテスト用プログラムが残る。
        Closing += (_, e) => e.Cancel = busy;
        Loaded += (_, _) =>
        {
            Sets.Focus();
            if (file != null) _ = Open(file);
        };
    }

    private void ShowSets(string? selected)
    {
        var sets = user.Recent();
        Sets.ItemsSource = sets;
        Sets.SelectedIndex = Math.Max(0, Array.FindIndex(sets, set => set.File == selected));
        Empty.Visibility = sets.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenFile.Style = (Style)FindResource(sets.Length == 0 ? "AccentButtonStyle" : typeof(Button));
        OnSelected(this, null);
    }

    private void OnSelected(object sender, SelectionChangedEventArgs? e) =>
        OpenSelected.IsEnabled = Remove.IsEnabled = Sets.SelectedItem != null;

    private void OnOpenSelected(object sender, RoutedEventArgs e)
    {
        if (Sets.SelectedItem is RecentSet set) _ = Open(set.File);
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (((DependencyObject)e.OriginalSource) is FrameworkElement { DataContext: RecentSet set }) _ = Open(set.File);
    }

    private void OnOpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "セットのファイルを開く", Filter = "セットのファイル (*.bizspec)|*.bizspec" };
        if (dialog.ShowDialog(this) == true) _ = Open(dialog.FileName);
    }

    private Task Open(string file) => Run(async () =>
    {
        SetProgress(user.Find(file)?.Product ?? Path.GetFileName(file));
        await Open(await Task.Run(() => SpecSet.Read(file)), created: false);
    });

    private void OnCreate(object sender, RoutedEventArgs e)
    {
        var model = new OpenFileDialog { Title = "仕様の bizspec.yaml を選択", Filter = "仕様 (bizspec.yaml)|bizspec.yaml" };
        if (model.ShowDialog(this) != true) return;
        var folder = Path.GetDirectoryName(model.FileName)!;
        _ = Run(async () =>
        {
            var product = await Task.Run(() => SpecSet.ProductOf(folder));
            var tests = new OpenFileDialog
            {
                Title = "テスト用プログラムを選択", Filter = "テスト用プログラム (*.exe)|*.exe", InitialDirectory = Path.GetDirectoryName(folder) ?? folder
            };
            if (tests.ShowDialog(this) != true) return;
            var file = new SaveFileDialog
            {
                Title = "セットのファイルの保存場所", Filter = "セットのファイル (*.bizspec)|*.bizspec",
                InitialDirectory = CommonParent(folder, tests.FileName), FileName = UserData.NameOf(product) + ".bizspec"
            };
            if (file.ShowDialog(this) != true) return;
            SetProgress(product);
            await Open(SpecSet.Create(file.FileName, folder, tests.FileName), created: true);
        });
    }

    // 仕様とテスト用プログラムの両方を含む、最も深いフォルダー。ドライブが違えば仕様の親フォルダー。
    private static string CommonParent(string model, string tests)
    {
        var parent = Path.GetDirectoryName(model);
        while (parent != null && !tests.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            parent = Path.GetDirectoryName(parent);
        return parent ?? Path.GetDirectoryName(model) ?? model;
    }

    private async Task Open(SpecSet set, bool created)
    {
        if (user.Lock(set.File) is not { } held)
        {
            if (!Activate(user.Owner(set.File))) throw new InvalidDataException($"このセットは開いている途中か、終了処理中です。\n{set.File}");
            busy = false;
            Close();
            return;
        }
        OpenedSet? opened = null;
        try
        {
            // サーバーを作ると、テスト定義を受け取るためにプログラムが動く。その前に許可を得る。
            var allowed = user.Find(set.File)?.Tests;
            if (!string.Equals(allowed, set.Tests, StringComparison.OrdinalIgnoreCase))
            {
                var updated = await Task.Run(() => File.Exists(set.Tests) ? File.GetLastWriteTime(set.Tests).ToString("yyyy-MM-dd HH:mm") : "ファイルがありません");
                if (new ConsentWindow(set, updated, allowed, user.ResultsOf(set.Product)) { Owner = this }.ShowDialog() != true) return;
            }
            opened = await Task.Run(() => new OpenedSet(set, user, held));
            if (created)
            {
                if (opened.Failure is { } reason) throw new InvalidDataException($"セットを作成できませんでした。\n{reason}");
                set.Write();
            }
            user.Remember(set);
            Opened = opened;
        }
        finally
        {
            if (Opened == null)
            {
                if (opened != null) await Task.Run(async () => await opened.DisposeAsync());
                held.Dispose();
            }
        }
        new MainWindow(opened, user).Show();
        busy = false;
        Close();
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Sets.SelectedItem is not RecentSet set) return;
        _ = Run(async () =>
        {
            using var held = user.Lock(set.File)
                ?? throw new InvalidDataException($"開いているセットは一覧から外せません。ウィンドウを閉じてから外してください。\n{set.File}");
            var data = user.FolderOf(set.File);
            if (ResultStore.Unsaved(data).Length > 0)
            {
                try { await Task.Run(() => ResultStore.Save(data, user, set.Product)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (MessageBox.Show(this, $"保存先（{user.ResultsOf(set.Product)}）へ移せない実行記録が {ResultStore.Unsaved(data).Length} 件あります。削除して一覧から外しますか？\n\n{error.Message}",
                            "bizspec", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                }
            }
            await Task.Run(() => user.Forget(set.File));
            ShowSets(null);
        });
    }

    // 処理中は二重に操作できないようにし、失敗したら理由を表示して一覧に戻す。
    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        Choose.IsEnabled = Sets.IsEnabled = OpenSelected.IsEnabled = Remove.IsEnabled = false;
        Problem.Visibility = Visibility.Collapsed;
        try { await action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ProblemText.Text = error.Message;
            Problem.Visibility = Visibility.Visible;
        }
        finally
        {
            busy = false;
            Progress.Visibility = Visibility.Hidden;
            Choose.IsEnabled = Sets.IsEnabled = true;
            OnSelected(this, null);
        }
    }

    private void SetProgress(string name)
    {
        ProgressText.Text = name + "を開いています";
        Progress.Visibility = Visibility.Visible;
    }

    // 既に開いているウィンドウを前面に出す。
    private static bool Activate(int? owner)
    {
        if (owner is not { } id) return false;
        IntPtr window;
        try
        {
            using var process = Process.GetProcessById(id);
            window = process.MainWindowHandle;
        }
        catch (ArgumentException) { return false; }
        if (window == IntPtr.Zero) return false;
        if (IsIconic(window)) ShowWindow(window, 9);
        SetForegroundWindow(window);
        return true;
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
}
