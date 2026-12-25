using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-02。品名が空欄の下書きを提出すると止まり、品名を補うと提出できる。</summary>
public sealed class MissingItem : Feature<PurchaseSystem, None, RequestRef>
{
    public override string Id => "F-02";
    public override string Title => "品名の未入力を検出する";
    public override string[] Path => ["備品購入", "購入申請"];
    public override string Goal => Catalog.Goal(Id);

    private static string Item => Catalog.Value("F-02", "invalid", "item");
    private static string Amount => Catalog.Value("F-02", "invalid", "amount");
    private static string Purpose => Catalog.Value("F-02", "invalid", "purpose");
    private static string Message => Catalog.Error("F-02", "invalid");
    private static string Correction => Catalog.Value("F-02", "submit", "item");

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
        s.Step("品名を空欄にして提出する", "金額と購入理由が入力された状態で「申請する」を押す。")
         .Do(x => x.Request.Submit())
         .Confirm($"「{Message}」と表示され、下書きのまま残る。",
             new Probe("validation/invalid/1/item/item-required", "エラー", Message, x => x.Request.Error),
             new Probe("response/invalid/1", "状態", "下書き", x => x.Request.Status),
             new Probe("", "申請番号", "", x => x.Request.Number));
        s.Step("不足した品名を入力する", $"品名に「{Correction}」と入力する。")
         .Do(x => x.Request.Item.EmulateChangeText(Correction))
         .Confirm("エラーが消え、金額と購入理由は保持される。",
             new Probe("", "エラー", "", x => x.Request.Error),
             new Probe("", "品名", Correction, x => x.Request.Item.Text),
             new Probe("", "金額", long.Parse(Amount), x => x.Request.Amount.Text),
             new Probe("", "購入理由", Purpose, x => x.Request.Purpose.Text));
        s.Step("「申請する」を押す", "申請者　青木 遥")
         .Do(x => x.Request.Submit())
         .Confirm($"申請番号 {Sample.Number} が発行され、状態が「承認待ち」に変わる。",
             new Probe("post/issued", "申請番号", Sample.Number, x => x.Request.Number),
             new Probe("response/submit/1", "状態", "承認待ち", x => x.Request.Status))
         .VerifyTables("申請後のDB照合", PurchaseDatabase.Registration,
             x => x.Db.Snapshot(x.Request.Number), Expected.Submitted(Sample.Number, long.Parse(Amount)));
        ApplicantSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, None, RequestRef> Then() => new("品名を補って提出すると承認待ちになる。",
        (s, _) => [Expect.Equal("申請の状態", "承認待ち", s.Db.Status(Sample.Number))],
        (_, _) => new RequestRef(Sample.Number, long.Parse(Amount)));

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
