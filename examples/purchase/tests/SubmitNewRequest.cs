using BizSpec.Testing;

namespace PurchaseTests;

public sealed class SubmitNewRequest : Feature<PurchaseSystem, None, RequestRef>
{
    public override string Id => "F-01";
    public override string? Short => "新規申請";
    public override string Title => "新規申請を提出する";
    public override string[] Path => ["備品購入", "購入申請"];
    public override string Goal => Catalog.Goal(Id);

    protected override void Prepare(Preparations<PurchaseSystem> p)
    {
        p.InitializeDatabase(s => s.Db.Clear());
        p.SwitchAccount(Sample.Applicant, s => s.SwitchAccount(Sample.Applicant));
    }

    protected override Condition<PurchaseSystem, None> Given() => new("青木 遥が申請者メニューを開いている。", (s, _) => [
        Expect.Equal("画面", "メニュー", s.Screen),
        Expect.Equal("利用者", Sample.Applicant, s.UserName)]);

    protected override void Steps(Steps<PurchaseSystem> s)
    {
        ApplicantSteps.Start(s);
        s.Group("申請内容を入力する", g =>
        {
            g.Step("品名を入力する", Sample.Item)
             .Do(x => x.Request.Item.EmulateChangeText(Sample.Item))
             .Confirm($"品名に「{Sample.Item}」と表示される。",
             new Probe("", "品名", Sample.Item, x => x.Request.Item.Text));
            g.Step("金額を入力する", Sample.Amount.ToString())
             .Do(x => x.Request.Amount.EmulateChangeText(Sample.Amount.ToString()))
             .Confirm($"金額に「{Sample.Amount}」と表示され、品名が残る。",
             new Probe("", "金額", Sample.Amount, x => x.Request.Amount.Text),
             new Probe("", "品名", Sample.Item, x => x.Request.Item.Text));
            g.Step("購入理由を入力する", Sample.Purpose)
             .Do(x => x.Request.Purpose.EmulateChangeText(Sample.Purpose))
             .Confirm("購入理由が表示され、下書きのまま「申請する」を押せる。",
             new Probe("", "購入理由", Sample.Purpose, x => x.Request.Purpose.Text),
             new Probe("", "状態", "下書き", x => x.Request.Status),
             new Probe("", "申請するボタン", "はい", x => x.Request.CanSubmit ? "はい" : "いいえ"));
        });

        s.Group("申請を提出する", g =>
            g.Step("「申請する」を押す", "申請者　青木 遥")
             .Do(x => x.Request.Submit())
             .Confirm($"申請番号 {Sample.Number} が発行され、状態が「承認待ち」に変わる。",
             new Probe("post/issued", "申請番号", Sample.Number, x => x.Request.Number),
             new Probe("response/submit/1", "状態", "承認待ち", x => x.Request.Status))
             .VerifyTables("申請後のDB照合", PurchaseDatabase.Registration,
                 x => x.Db.Snapshot(x.Request.Number), Expected.Submitted(Sample.Number, Sample.Amount)));

        ApplicantSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, None, RequestRef> Then() => new(
        $"申請番号 {Sample.Number} が発行される。",
        (s, _) => [Expect.Equal("最新の申請番号", Sample.Number, s.Db.LatestNumber())],
        (s, _) => new RequestRef(s.Db.LatestNumber()!, Sample.Amount));

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
