using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-05。承認者が金額の相違を理由に差し戻す。入力は差し戻す申請の番号と申請金額。</summary>
public sealed class SendBackRequest(long amount) : Feature<PurchaseSystem, RequestRef, RequestRef>
{
    public SendBackRequest() : this(Sample.Amount) { }

    public override string Id => "F-05";
    public override string? Short => "差し戻し";
    public override string Title => "理由を添えて差し戻す";
    public override string[] Path => ["備品購入", "承認・差し戻し"];
    public override string Goal => Catalog.Goal(Id);

    protected override RequestRef StandaloneInput => new(Sample.Number, Sample.Amount);

    protected override void Prepare(Preparations<PurchaseSystem> p)
    {
        p.InitializeDatabase(s => s.Db.SeedPending(quote: Sample.Corrected));
        p.SwitchAccount(Sample.Reviewer, s => s.SwitchAccount(Sample.Reviewer));
    }

    protected override Condition<PurchaseSystem, RequestRef> Given() => new(
        $"森 健太が承認者メニューを開いており、青木 遥の {Sample.Number} が承認待ちで、申請額と見積金額が異なる。", (s, input) => [
            Expect.Equal("画面", "メニュー", s.Screen),
            Expect.Equal("利用者", Sample.Reviewer, s.UserName),
            Expect.Equal("申請の状態", "承認待ち", s.Db.Status(input.Number)),
            Expect.True("見積金額と申請額の相違", s.Db.Quote(input.Number) is long quote && quote != input.Amount)]);

    protected override void Steps(Steps<PurchaseSystem> s)
    {
        ReviewSteps.Open(s, amount, () => Input);
        s.Step("金額の相違を伝えて差し戻す", $"差し戻し理由に「{Sample.Reason}」と入力し、「差し戻す」を押す。")
         .Do(x =>
         {
             x.Request.Comment.EmulateChangeText(Sample.Reason);
             x.Request.SendBack();
         })
         .Confirm("申請が「差し戻し」になり、理由と元の金額が残る。",
             new Probe("response/return/1", "状態", "差し戻し", x => x.Request.Status),
             new Probe("post/returned", "差し戻し理由", Sample.Reason, x => x.Request.Comment.Text),
             new Probe("", "金額", $"{amount:N0}", x => x.Request.Amount.Text))
         .VerifyTables("差し戻し後のDB照合", PurchaseDatabase.Registration,
             x => x.Db.Snapshot(Input.Number), Expected.Returned(Sample.Number, Sample.Reason));
        ReviewSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, RequestRef, RequestRef> Then() => new(
        $"{Sample.Number} に差し戻し理由と元の金額が残り、承認者メニューに戻る。",
        (s, input) => [
            Expect.Equal("申請の状態", "差し戻し", s.Db.Status(input.Number)),
            Expect.Equal("画面", "メニュー", s.Screen),
            Expect.Equal("利用者", Sample.Reviewer, s.UserName)],
        (_, input) => input);

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
