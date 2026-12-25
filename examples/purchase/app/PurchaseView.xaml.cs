using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PurchaseApp;

internal record Screen(string Role, string Status, string Item, string Amount, string Purpose, string Comment, string Error);

public partial class PurchaseView : UserControl
{
    // アプリの画面として使うときに設定する。設定しないと申請画面だけを単独で動かす。
    private readonly Database? db;
    internal event Action? MenuRequested;
    private string number = "REQ-001";

    public PurchaseView() : this(null) { }

    internal PurchaseView(Database? db)
    {
        this.db = db;
        InitializeComponent();
        StartNew(this, new RoutedEventArgs());
    }

    private void StartNew(object sender, RoutedEventArgs e) =>
        LoadScreen(new("申請者", "下書き", "", "", "", "", ""));

    internal void LoadScreen(Screen screen)
    {
        Item.Text = screen.Item;
        Amount.Text = screen.Amount;
        Purpose.Text = screen.Purpose;
        Comment.Text = screen.Comment;
        ShowState(screen.Role, screen.Status);
        Error.Text = screen.Error;
    }

    /// <summary>登録済みの申請を DB から開く。</summary>
    internal void Open(string number, bool applicant)
    {
        var detail = db!.Find(number);
        this.number = number;
        LoadScreen(new(applicant ? "申請者" : "承認者", detail.Status, detail.ItemName,
            detail.Amount.ToString(CultureInfo.InvariantCulture), detail.Purpose, detail.Reason ?? "", ""));
    }

    /// <summary>保存済みの下書きを開く。</summary>
    internal void OpenDraft(DraftRow draft) => LoadScreen(new("申請者", "下書き", draft.ItemName, draft.Amount, draft.Purpose, "", ""));

    internal Screen ReadScreen() =>
        new(Role.Text, Status.Text, Item.Text, Amount.Text.Replace(",", ""), Purpose.Text, Comment.Text, Error.Text);

    private void ShowState(string role, string status)
    {
        bool requester = role == "申請者";
        bool editable = requester && status is "下書き" or "差し戻し";
        bool canReview = !requester && status == "承認待ち";

        Role.Text = role;
        Status.Text = status;
        Person.Text = requester ? "青木 遥" : "森 健太";
        SwitchRole.Content = requester ? "承認者に切替" : "申請者に切替";
        SwitchRole.Visibility = VisibleIf(status != "下書き" && db == null);
        MenuButton.Visibility = VisibleIf(db != null);
        Heading.Text = status == "下書き" ? "新規申請" : "申請内容";
        Number.Text = status == "下書き" ? "" : "申請番号　" + number;
        var colors = status switch
        {
            "承認待ち" => ("#FFF2CE", "#854E02"),
            "承認済み" => ("#D9F6EB", "#00654D"),
            "差し戻し" => ("#FFE6DE", "#9C3020"),
            _ => ("#EAF0F4", "#405765")
        };
        Badge.Background = (Brush)new BrushConverter().ConvertFromString(colors.Item1)!;
        Status.Foreground = (Brush)new BrushConverter().ConvertFromString(colors.Item2)!;

        Item.IsReadOnly = Amount.IsReadOnly = Purpose.IsReadOnly = !editable;
        if (int.TryParse(Amount.Text.Replace(",", ""), out int amount))
            Amount.Text = amount.ToString(editable ? "D" : "N0", CultureInfo.InvariantCulture);

        CommentPanel.Visibility = VisibleIf(canReview || status == "差し戻し");
        Route.Visibility = VisibleIf(CommentPanel.Visibility == Visibility.Collapsed);
        CommentLabel.Content = canReview ? "差し戻し理由（差し戻す場合は必須）" : "差し戻し理由";
        Comment.IsReadOnly = !canReview;
        Submit.Content = status == "差し戻し" ? "再申請する" : "申請する";
        Submit.Visibility = VisibleIf(editable);
        SendBack.Visibility = Approve.Visibility = VisibleIf(canReview);
        Reset.Visibility = VisibleIf(requester && status == "承認済み");
        Error.Text = "";
        Message.Text = status switch
        {
            "承認待ち" when requester => "森 健太さんの承認を待っています。",
            "承認済み" => "森 健太さんが承認しました。",
            "差し戻し" when !requester => "青木 遥さんに修正を依頼しました。",
            _ => ""
        };
    }

    private static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void ClearError(object sender, TextChangedEventArgs e) => Error.Text = "";

    private void SubmitRequest(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Item.Text))
            Error.Text = "品名を入力してください。";
        else if (!int.TryParse(Amount.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int amount) || amount < 1)
            Error.Text = "金額は1円以上の整数で入力してください。";
        else if (string.IsNullOrWhiteSpace(Purpose.Text))
            Error.Text = "購入理由を入力してください。";
        else
        {
            // 差し戻された申請は同じ番号で再提出する。
            if (db != null && Status.Text == "差し戻し") db.Resubmit(number, Item.Text, amount, Purpose.Text);
            else if (db != null) number = db.Submit(Item.Text, amount, Purpose.Text);
            Comment.Clear();
            ShowState("申請者", "承認待ち");
        }
    }

    private void ReturnToMenu(object sender, RoutedEventArgs e) => MenuRequested?.Invoke();

    private void ChangeRole(object sender, RoutedEventArgs e) =>
        ShowState(Role.Text == "申請者" ? "承認者" : "申請者", Status.Text);

    private void ApproveRequest(object sender, RoutedEventArgs e)
    {
        Comment.Clear();
        if (db == null)
        {
            ShowState("承認者", "承認済み");
            return;
        }
        // 保存した結果を表示する。
        db.Approve(number);
        Open(number, applicant: false);
    }

    private void ReturnRequest(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Comment.Text))
            Error.Text = "差し戻し理由を入力してください。";
        else if (db == null)
            ShowState("承認者", "差し戻し");
        else
        {
            // 保存した結果を表示する。
            db.SendBack(number, Comment.Text.Trim());
            Open(number, applicant: false);
        }
    }
}
