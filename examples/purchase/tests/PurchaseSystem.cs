using System.IO;
using Codeer.Friendly;
using Codeer.Friendly.Dynamic;
using RM.Friendly.WPFStandardControls;
using BizSpec.Testing;
using BizSpec.Testing.Capture;
using BizSpec.Testing.Wpf;

namespace PurchaseTests;

/// <summary>備品購入申請の画面操作と DB 操作をまとめたシステムクラス。シナリオはこの型だけを使う。</summary>
public sealed class PurchaseSystem(FriendlyApp app, PurchaseDatabase db)
{
    internal FriendlyApp App => app;
    internal dynamic Shell => app.App.Type("System.Windows.Application").Current.MainWindow.Content;
    internal dynamic Page => Shell.Page.Content;

    public MenuPage Menu => new(this);
    public RequestListPage MyRequests => new(this);
    public RequestListPage Inbox => new(this);
    public RequestPage Request => new(this);
    public PurchaseDatabase Db => db;

    /// <summary>画面の見出し。</summary>
    public string Screen => (string)Page.Heading.Text;
    public string UserName => (string)Shell.Person.Text;

    /// <summary>
    /// メニューで利用者を切り替える。すでにその利用者なら一度切り替えて戻し、
    /// 事前処理で登録した下書きなどをメニューに反映させる。
    /// </summary>
    public void SwitchAccount(string person)
    {
        if (Screen != "メニュー") throw new InvalidOperationException("利用者はメニューでだけ切り替えられます。");
        if (UserName == person) new WPFButtonBase(Shell.SwitchRole).EmulateClick();
        new WPFButtonBase(Shell.SwitchRole).EmulateClick();
        if (UserName != person) throw new InvalidOperationException($"{person} に切り替えられませんでした。");
    }

    internal static bool Visible(dynamic element) => (string)element.Visibility.ToString() == "Visible" && (bool)element.IsEnabled;
}

public sealed class MenuPage(PurchaseSystem system)
{
    public bool CanOpenMine => PurchaseSystem.Visible(system.Page.Mine);
    public bool CanOpenInbox => PurchaseSystem.Visible(system.Page.Inbox);
    public bool CanOpenDraft => PurchaseSystem.Visible(system.Page.Draft);
    public void OpenDraft() => new WPFButtonBase(system.Page.Draft).EmulateClick();
    public void OpenMine() => new WPFButtonBase(system.Page.Mine).EmulateClick();
    public void OpenInbox() => new WPFButtonBase(system.Page.Inbox).EmulateClick();
}

/// <summary>一覧の1行。</summary>
public sealed record ListRow(string Number, string ItemName, string Applicant, long Amount, string Status);

/// <summary>「自分の申請」と「承認待ち一覧」。</summary>
public sealed class RequestListPage(PurchaseSystem system)
{
    public bool CanCreate => PurchaseSystem.Visible(system.Page.NewRequest);
    public void Create() => new WPFButtonBase(system.Page.NewRequest).EmulateClick();

    /// <summary>申請番号の行。一覧になければ null。</summary>
    public ListRow? Row(string number)
    {
        dynamic rows = system.Page.Rows.ItemsSource;
        for (int i = 0; i < (int)rows.Count; i++)
        {
            dynamic row = rows[i];
            if ((string)row.Number == number)
                return new(number, (string)row.ItemName, (string)row.Applicant, (long)row.Amount, (string)row.Status);
        }
        return null;
    }

    /// <summary>行の申請番号を押して詳細を開く。</summary>
    public void Open(string number)
    {
        AppVar rows = system.Page.Rows;
        new WPFButtonBase(rows.VisualTree().ByType<System.Windows.Controls.Button>().ByContentText(number).Single()).EmulateClick();
    }
}

public sealed class RequestPage(PurchaseSystem system)
{
    private dynamic View => system.Page;

    public WPFTextBox Item => new(View.Item);
    public WPFTextBox Amount => new(View.Amount);
    public WPFTextBox Purpose => new(View.Purpose);
    public WPFTextBox Comment => new(View.Comment);

    /// <summary>入力の誤りを示す文。誤りがなければ空。</summary>
    public string Error => (string)View.Error.Text;
    public bool AmountEditable => !(bool)View.Amount.IsReadOnly;
    public bool CommentEditable => !(bool)View.Comment.IsReadOnly;
    public string Status => (string)View.Status.Text;
    public string Message => (string)View.Message.Text;
    public bool CanSubmit => PurchaseSystem.Visible(View.Submit);
    public bool CanApprove => PurchaseSystem.Visible(View.Approve);
    public bool CanSendBack => PurchaseSystem.Visible(View.SendBack);

    /// <summary>品名・金額・購入理由がすべて編集できない。</summary>
    public bool ReadOnly => (bool)View.Item.IsReadOnly && (bool)View.Amount.IsReadOnly && (bool)View.Purpose.IsReadOnly;

    /// <summary>画面の「申請番号　REQ-001」から番号だけを返す。下書きでは空。</summary>
    public string Number => ((string)View.Number.Text).Replace("申請番号　", "");

    public void Submit() => new WPFButtonBase(View.Submit).EmulateClick();
    public void Approve() => new WPFButtonBase(View.Approve).EmulateClick();
    public void SendBack() => new WPFButtonBase(View.SendBack).EmulateClick();
    public void ReturnToMenu() => new WPFButtonBase(View.MenuButton).EmulateClick();
}

public sealed class PurchaseSystemFactory : ISystemFactory<PurchaseSystem>
{
    private static readonly string Folder = AppContext.BaseDirectory;
    private static readonly string DatabasePath = Path.Combine(Folder, "purchase.db");

    public PurchaseSystem Start() =>
        new(FriendlyApp.Start(Path.Combine(Folder, "PurchaseApp.exe"), "--db", DatabasePath), new PurchaseDatabase(DatabasePath));

    public IEvidenceRecorder Record(PurchaseSystem system, string directory) => new WindowRecorder(system.App.MainWindow, directory);

    public void Stop(PurchaseSystem system) => system.App.Dispose();
}
