using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-04。入力は承認する申請の番号と、承認者が確認する金額。amount は仕様書に表示する金額。</summary>
public sealed class ApproveRequest(long amount) : Feature<PurchaseSystem, RequestRef, RequestRef>
{
    public ApproveRequest() : this(Sample.Amount) { }

    public override string Id => "F-04";
    public override string? Short => "承認";
    public override string Title => "申請を承認する";
    public override string[] Path => ["備品購入", "承認・差し戻し"];
    public override string Goal => Catalog.Goal(Id);

    // 単独実行では、DB 初期化で登録する承認待ちの REQ-001 を承認する。
    protected override RequestRef StandaloneInput => new(Sample.Number, Sample.Amount);

    protected override void Prepare(Preparations<PurchaseSystem> p)
    {
        p.InitializeDatabase(s => s.Db.SeedPending(quote: Sample.Amount));
        p.SwitchAccount(Sample.Reviewer, s => s.SwitchAccount(Sample.Reviewer));
    }

    // 見積金額は、前の機能から受け取った金額で登録されている必要がある。DB 初期化で単独用の金額に戻ると、ここで止まる。
    protected override Condition<PurchaseSystem, RequestRef> Given() => new(
        $"森 健太が承認者メニューを開いており、青木 遥の {Sample.Number} が承認待ちになっている。", (s, input) => [
            Expect.Equal("画面", "メニュー", s.Screen),
            Expect.Equal("利用者", Sample.Reviewer, s.UserName),
            Expect.Equal("申請の状態", "承認待ち", s.Db.Status(input.Number)),
            Expect.Equal("見積金額", input.Amount, s.Db.Quote(input.Number))]);

    protected override void Steps(Steps<PurchaseSystem> s)
    {
        ReviewSteps.Open(s, amount, () => Input);
        s.Step("申請を承認する", "森 健太が「承認する」を押す。")
         .Do(x => x.Request.Approve())
         .Confirm($"{amount:N0}円で承認済みになり、決裁ボタンが消える。",
             new Probe("post/approved", "状態", "承認済み", x => x.Request.Status),
             new Probe("response/approve/1", "金額", $"{amount:N0}", x => x.Request.Amount.Text),
             new Probe("post/no-repeat", "承認するボタン", "いいえ", x => x.Request.CanApprove ? "はい" : "いいえ"),
             new Probe("", "差し戻すボタン", "いいえ", x => x.Request.CanSendBack ? "はい" : "いいえ"))
         .VerifyTables("承認後のDB照合", PurchaseDatabase.Registration,
             x => x.Db.Snapshot(Input.Number), Expected.Approved(Sample.Number));
        ReviewSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, RequestRef, RequestRef> Then() => new(
        "承認済みになり、決裁用のボタンが消える。",
        (s, input) => [Expect.Equal("申請の状態", "承認済み", s.Db.Status(input.Number))],
        (_, input) => input);

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
