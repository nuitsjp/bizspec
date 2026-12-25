using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>F-08。入力は照会する申請の番号と、決裁された金額。amount は仕様書に表示する金額。</summary>
public sealed class InquireResult(long amount) : Feature<PurchaseSystem, RequestRef, None>
{
    public InquireResult() : this(Sample.Amount) { }

    public override string Id => "F-08";
    public override string? Short => "結果照会";
    public override string Title => "申請者が承認結果を照会する";
    public override string[] Path => ["備品購入", "申請状況照会"];
    public override string Goal => Catalog.Goal(Id);

    // 単独実行では、DB 初期化で登録する承認済みの REQ-001 を照会する。
    protected override RequestRef StandaloneInput => new(Sample.Number, Sample.Amount);

    protected override void Prepare(Preparations<PurchaseSystem> p)
    {
        p.InitializeDatabase(s => s.Db.SeedApproved());
        p.SwitchAccount(Sample.Applicant, s => s.SwitchAccount(Sample.Applicant));
    }

    protected override Condition<PurchaseSystem, RequestRef> Given() => new(
        "森 健太が承認した申請を、青木 遥が自分のアカウントで照会できる。", (s, input) => [
            Expect.Equal("画面", "メニュー", s.Screen),
            Expect.Equal("利用者", Sample.Applicant, s.UserName),
            Expect.Equal("申請の状態", "承認済み", s.Db.Status(input.Number))]);

    protected override void Steps(Steps<PurchaseSystem> s)
    {
        s.Step("自分の申請を開く", "メニューで「自分の申請」を選ぶ。")
         .Do(x => x.Menu.OpenMine())
         .Confirm($"{Sample.Number} が「承認済み」で一覧に表示される。",
             new Probe("response/mine/1", "画面", "自分の申請", x => x.Screen),
             new Probe("", "状態", "承認済み", x => x.MyRequests.Row(Input.Number)?.Status));
        s.Step("承認結果の詳細を確認する", $"「自分の申請」から「{Sample.Number}」を選び、決裁結果を確認する。")
         .Do(x => x.MyRequests.Open(Input.Number))
         .Confirm($"{Sample.Number} が承認済みで、{amount:N0}円の申請内容が読み取り専用で表示される。",
             new Probe("response/inspect/1", "申請番号", Sample.Number, x => x.Request.Number),
             new Probe("", "状態", "承認済み", x => x.Request.Status),
             new Probe("post/details", "金額", $"{amount:N0}", x => x.Request.Amount.Text),
             new Probe("post/read-only", "読み取り専用", "はい", x => x.Request.ReadOnly ? "はい" : "いいえ"));
        ApplicantSteps.ReturnToMenu(s);
    }

    protected override Outcome<PurchaseSystem, RequestRef, None> Then() => new(
        "承認済みの金額を読み取り専用の詳細で確認し、申請者メニューに戻る。",
        (s, _) => [Expect.Equal("画面", "メニュー", s.Screen), Expect.Equal("利用者", Sample.Applicant, s.UserName)],
        (_, _) => None.Value);

    protected override void Cleanup(Preparations<PurchaseSystem> p) => p.Run("申請と見積書を削除する", s => s.Db.Clear());
}
