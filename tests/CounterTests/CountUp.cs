using BizSpec.Testing;

namespace CounterTests;

/// <summary>C-01。DB もアカウントもないアプリでは、事前処理として画面の状態だけを整える。</summary>
public sealed class CountUp : Feature<CounterSystem, None, int>
{
    public override string Id => "C-01";
    public override string Title => "押した回数を数える";
    public override string Goal => "「1 増やす」を押した回数が表示され、確認ダイアログでリセットを確定すると 0 に戻ること。";

    protected override void Prepare(Preparations<CounterSystem> p) { }

    protected override Condition<CounterSystem, None> Given() => new("押した回数が 0 になっている。", (s, _) => [
        Expect.Equal("押した回数", 0, s.Count)]);

    protected override void Steps(Steps<CounterSystem> s)
    {
        s.Group("回数を増やす", g =>
        {
            g.Step("1回押す", "「1 増やす」を押す。")
             .Do(x => x.Increment())
             .Expect("押した回数が 1 になる。", x => [Expect.Equal("押した回数", 1, x.Count)]);
            g.Step("もう1回押す", "「1 増やす」を押す。")
             .Do(x => x.Increment())
             .Expect("押した回数が 2 になる。", x => [Expect.Equal("押した回数", 2, x.Count)]);
        });
        s.Step("リセットを始める", "「リセット」を押す。")
         .Do(x => x.Reset())
         .CaptureWhen(x => x.ConfirmationShown)
         .Expect("確認ダイアログが開き、押した回数は 2 のまま。", x => [
             Expect.True("確認ダイアログ", x.Confirming),
             Expect.Equal("押した回数", 2, x.Count)]);
        s.Step("リセットを確定する", "確認ダイアログで「リセットする」を押す。")
         .Do(x => x.ConfirmReset())
         .Expect("ダイアログが閉じ、押した回数が 0 に戻る。", x => [
             Expect.True("確認ダイアログが閉じている", !x.Confirming),
             Expect.Equal("押した回数", 0, x.Count)]);
    }

    protected override Outcome<CounterSystem, None, int> Then() => new("押した回数が 0 に戻っている。",
        (s, _) => [Expect.Equal("押した回数", 0, s.Count)],
        (s, _) => int.Parse(s.Count));
}
