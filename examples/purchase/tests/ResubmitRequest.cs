using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-07。差し戻された申請の金額を直し、同じ番号で再申請する。入力は申請番号と修正後の金額。</summary>
public sealed class ResubmitRequest(long previous, long amount) : Feature<PurchaseSystem, RequestRef, RequestRef>
{
    public ResubmitRequest() : this(Sample.Amount, Sample.Corrected) { }

    public override string Id => "F-07";
    public override string? Short => "再申請";
    public override string Title => "金額を修正して再申請する";
    public override string[] Path => ["備品購入", "再申請"];
    public override string Goal => Catalog.Goal(Id);

    // 単独実行では、DB 初期化で登録する差し戻し済みの REQ-001 を、見積書の金額に直す。
    protected override RequestRef StandaloneInput => new(Sample.Number, Sample.Corrected);

    protected override void Prepare(Preparations<PurchaseSystem> p)
    {
        p.InitializeDatabase(s => s.Db.SeedReturned());
        p.SwitchAccount(Sample.Applicant, s => s.SwitchAccount(Sample.Applicant));
    }

    protected override Condition<PurchaseSystem, RequestRef> Given() => new(
        $"青木 遥が申請者メニューを開いており、{Sample.Number} が金額の相違で差し戻されている。", (s, input) => [
            Expect.Equal("画面", "メニュー", s.Screen),
            Expect.Equal("利用者", Sample.Applicant, s.UserName),
            Expect.Equal("申請の状態", "差し戻し", s.Db.Status(input.Number))]);

    protected override void Steps(Steps<PurchaseSystem> s)
    {
        s.Step("差し戻された申請を探す", "メニューで「自分の申請」を選ぶ。")
         .Do(x => x.Menu.OpenMine())
         .Confirm($"{Sample.Number} の状態が「差し戻し」と表示される。",
             new Probe("response/mine/1", "画面", "自分の申請", x => x.Screen),
             new Probe("", "状態", "差し戻し", x => x.MyRequests.Row(Input.Number)?.Status));
        s.Step("差し戻し理由を読む", $"一覧で「{Sample.Number}」を選び、森 健太の差し戻し理由を読む。")
         .Do(x => x.MyRequests.Open(Input.Number))
         .Confirm("見積書に合わせるよう求める指示が表示され、金額は編集できる。差し戻し理由は編集できない。",
             new Probe("response/correct/1", "差し戻し理由", Sample.Reason, x => x.Request.Comment.Text),
             new Probe("", "金額を編集できる", "はい", x => x.Request.AmountEditable ? "はい" : "いいえ"),
             new Probe("", "差し戻し理由を編集できる", "いいえ", x => x.Request.CommentEditable ? "はい" : "いいえ"));
        s.Step("金額を修正する", $"見積書に合わせて、金額を「{previous}」から「{amount}」に書き換える。")
         .Do(x => x.Request.Amount.EmulateChangeText(Input.Amount.ToString()))
         .Confirm($"品名と購入理由は維持され、金額だけが{amount:N0}円に変わる。",
             new Probe("", "金額", amount, x => x.Request.Amount.Text),
             new Probe("", "品名", Sample.Item, x => x.Request.Item.Text),
             new Probe("", "購入理由", Sample.Purpose, x => x.Request.Purpose.Text));
        s.Step("同じ番号で再申請する", "申請者が「再申請する」を押す。")
         .Do(x => x.Request.Submit())
         .Confirm($"申請番号は {Sample.Number} のまま、状態が「承認待ち」に戻る。",
             new Probe("post/resubmitted", "申請番号", Sample.Number, x => x.Request.Number),
             new Probe("response/resubmit/1", "状態", "承認待ち", x => x.Request.Status))
         .VerifyTables("再申請後のDB照合", PurchaseDatabase.Registration,
             x => x.Db.Snapshot(Input.Number), Expected.Resubmitted(Sample.Number, Sample.Corrected));
        ApplicantSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, RequestRef, RequestRef> Then() => new(
        "同じ申請番号が修正後の金額で承認待ちになり、申請者メニューに戻る。",
        (s, input) => [
            Expect.Equal("申請の状態", "承認待ち", s.Db.Status(input.Number)),
            Expect.Equal("画面", "メニュー", s.Screen)],
        (_, input) => input);

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
