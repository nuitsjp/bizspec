using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>B-02。F-01 で申請し、F-05 で差し戻し、F-07 で再申請し、F-04 で承認し、F-08 で照会する。</summary>
public class ReturnAndResubmit : PurchaseBusiness
{
    public override string Id => "B-02";
    public override string Title => "差し戻し後の再申請";
    public override string[] Path => ["備品購入"];
    public override string Goal => Catalog.Goal(Id);
    public override string Given => $"青木 遥が申請者メニューを開いている。申請後に{Sample.Corrected:N0}円の見積書を登録する。";
    public override string Then => $"申請した番号のまま{Sample.Corrected:N0}円で承認され、申請内容は変更できない。";

    protected Reference<RequestRef> FirstRevision(Flow<PurchaseSystem> f)
    {
        var submitted = Submit(f);
        f.Prepare($"見積金額を登録する　{Sample.Corrected:N0}円", "F-01 の申請番号に見積書を紐づける。",
            s => s.Db.RegisterQuote(submitted.Output.Number, Sample.Corrected));
        var returned = Continue(f, new SendBackRequest(), submitted, Sample.Amount);
        return Continue(f, new ResubmitRequest(), returned, Sample.Corrected);
    }

    protected override void Flow(Flow<PurchaseSystem> f)
    {
        var resubmitted = FirstRevision(f);
        var approved = Continue(f, new ApproveRequest(Sample.Corrected), resubmitted, Sample.Corrected);
        Continue(f, new InquireResult(Sample.Corrected), approved, Sample.Corrected, cleanup: true);
    }
}

public sealed class ReturnAgain : ReturnAndResubmit
{
    public override string Id => "B-03";
    public override string Title => "再申請を再び差し戻す";
    public override string Goal => Catalog.Goal(Id);
    public override string Then => $"同じ番号の申請が更新後の見積金額 {Sample.Amount:N0}円で承認される。";

    protected override void Flow(Flow<PurchaseSystem> f)
    {
        var first = FirstRevision(f);
        f.Prepare($"見積金額を{Sample.Amount:N0}円に更新する", "再申請した金額と見積金額が異なる。",
            s => s.Db.RegisterQuote(first.Output.Number, Sample.Amount));
        var returned = Continue(f, new SendBackRequest(Sample.Corrected), first, Sample.Corrected);
        var second = Continue(f, new ResubmitRequest(Sample.Corrected, Sample.Amount), returned, Sample.Amount);
        var approved = Continue(f, new ApproveRequest(), second, Sample.Amount);
        Continue(f, new InquireResult(), approved, Sample.Amount, cleanup: true);
    }
}
