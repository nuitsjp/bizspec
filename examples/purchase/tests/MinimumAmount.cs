using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-03。0円の下書きは提出できず、1円に直すと提出できる。</summary>
public sealed class MinimumAmount : Feature<PurchaseSystem, None, RequestRef>
{
    public override string Id => "F-03";
    public override string Title => "金額の下限を確認する";
    public override string[] Path => ["備品購入", "購入申請"];
    public override string Goal => Catalog.Goal(Id);

    private static string Item => Catalog.Value("F-03", "invalid", "item");
    private static string Amount => Catalog.Value("F-03", "invalid", "amount");
    private static string Purpose => Catalog.Value("F-03", "invalid", "purpose");
    private static string Message => Catalog.Error("F-03", "invalid");
    private static string Correction => Catalog.Value("F-03", "submit", "amount");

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
        s.Step("入力例を設定する", $"品名「{Item}」、金額「{Amount}」、購入理由「{Purpose}」を入力する。")
         .Do(x =>
         {
             x.Request.Item.EmulateChangeText(Item);
             x.Request.Amount.EmulateChangeText(Amount);
             x.Request.Purpose.EmulateChangeText(Purpose);
         })
         .Confirm("下書きに入力内容が残る。",
             new Probe("", "品名", Item, x => x.Request.Item.Text),
             new Probe("", "金額", Amount, x => x.Request.Amount.Text),
             new Probe("", "購入理由", Purpose, x => x.Request.Purpose.Text));
        s.Step("0円で提出する", "金額に「0」を入力した状態で「申請する」を押す。")
         .Do(x => x.Request.Submit())
         .Confirm($"「{Message}」と表示され、申請番号は発行されない。",
             new Probe("validation/invalid/1/amount/positive", "エラー", Message, x => x.Request.Error),
             new Probe("response/invalid/1", "状態", "下書き", x => x.Request.Status),
             new Probe("", "申請番号", "", x => x.Request.Number));
        s.Step("金額を1円に直す", "金額を「1」に置き換える。")
         .Do(x => x.Request.Amount.EmulateChangeText(Correction))
         .Confirm("エラーが消え、他の項目は変更されない。",
             new Probe("", "エラー", "", x => x.Request.Error),
             new Probe("", "金額", Correction, x => x.Request.Amount.Text),
             new Probe("", "品名", Item, x => x.Request.Item.Text),
             new Probe("", "購入理由", Purpose, x => x.Request.Purpose.Text));
        s.Step("下限額で提出する", "「申請する」を押す。")
         .Do(x => x.Request.Submit())
         .Confirm("金額1円で申請番号が発行され、承認待ちになる。",
             new Probe("post/issued", "申請番号", Sample.Number, x => x.Request.Number),
             new Probe("response/submit/1", "状態", "承認待ち", x => x.Request.Status),
             new Probe("", "金額", Correction, x => x.Request.Amount.Text))
         .VerifyTables("申請後のDB照合", PurchaseDatabase.Registration,
             x => x.Db.Snapshot(x.Request.Number), Expected.Submitted(Sample.Number, long.Parse(Correction)));
        ApplicantSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, None, RequestRef> Then() => new("1円の申請が承認待ちになる。",
        (s, _) => [Expect.Equal("申請の状態", "承認待ち", s.Db.Status(Sample.Number))],
        (_, _) => new RequestRef(Sample.Number, long.Parse(Correction)));

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
