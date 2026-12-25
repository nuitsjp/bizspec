using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>B-01。F-01 で申請し、見積金額を登録して、F-04 で承認し、F-08 で申請者が結果を照会する。</summary>
public sealed class ApplyToApproval : PurchaseBusiness
{
    public override string Id => "B-01";
    public override string Title => "申請から承認まで";
    public override string[] Path => ["備品購入"];
    public override string Goal => Catalog.Goal(Id);
    public override string Given => $"青木 遥が申請者メニューを開いている。申請後に{Sample.Amount:N0}円の見積書を登録する。";
    public override string Then => $"申請した番号のまま{Sample.Amount:N0}円で承認され、申請内容は変更できない。";

    protected override void Flow(Flow<PurchaseSystem> f)
    {
        var submitted = Submit(f);
        f.Prepare($"見積金額を登録する　{Sample.Amount:N0}円", "F-01 の申請番号に見積書を紐づける。",
            s => s.Db.RegisterQuote(submitted.Output.Number, Sample.Amount));
        var approved = Continue(f, new ApproveRequest(Sample.Amount), submitted, Sample.Amount);
        Continue(f, new InquireResult(Sample.Amount), approved, Sample.Amount, cleanup: true);
    }
}
