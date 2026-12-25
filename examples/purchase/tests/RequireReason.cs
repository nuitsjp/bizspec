using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-06。理由が空欄なら差し戻せず、理由を入力すると差し戻せる。</summary>
public sealed class RequireReason : Feature<PurchaseSystem, RequestRef, RequestRef>
{
    public override string Id => "F-06";
    public override string Title => "差し戻し理由を必須にする";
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
        var reason = Catalog.Value(Id, "return", "reason");
        ReviewSteps.Open(s, Sample.Amount, () => Input);
        s.Step("理由を空欄にして差し戻す", "差し戻し理由を入力せずに「差し戻す」を押す。")
         .Do(x => x.Request.SendBack())
         .Confirm($"「{Catalog.Error("F-06", "missing")}」と表示され、承認待ちのまま残る。",
             new Probe("validation/missing/1/reason/reason-required", "エラー", Catalog.Error("F-06", "missing"), x => x.Request.Error),
             new Probe("response/missing/1", "状態", "承認待ち", x => x.Request.Status));
        s.Step("理由を入力して再試行する", $"差し戻し理由に「{reason}」と入力し、「差し戻す」を押す。")
         .Do(x =>
         {
             x.Request.Comment.EmulateChangeText(reason);
             x.Request.SendBack();
         })
         .Confirm("エラーが消えて「差し戻し」になり、入力した理由が残る。",
             new Probe("response/return/1", "エラー", "", x => x.Request.Error),
             new Probe("", "状態", "差し戻し", x => x.Request.Status),
             new Probe("post/returned", "差し戻し理由", reason, x => x.Request.Comment.Text))
         .VerifyTables("差し戻し後のDB照合", PurchaseDatabase.Registration,
             x => x.Db.Snapshot(Input.Number), Expected.Returned(Sample.Number, reason));
        ReviewSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, RequestRef, RequestRef> Then() => new(
        "理由を入力した後に差し戻しが成立する。",
        (s, input) => [Expect.Equal("申請の状態", "差し戻し", s.Db.Status(input.Number))],
        (_, input) => input);

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
