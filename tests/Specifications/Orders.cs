using BizSpec.Core.Validation;

namespace Specifications;

internal static class Orders
{
    private sealed record Order(string Customer, string Product, int Count, int Price, string Address)
    {
        public int Amount => checked(Count * Price);
        public string Line => $"{Product} を単価 {Price} 円で {Count} 個";
        public string Form => $"顧客コード {Customer}、商品コード {Product}、数量 {Count}、単価 {Price}、合計金額 {Amount}、配送先住所「{Address}」";
    }

    private static Order Values(TestTemplate test, string transition)
    {
        string Value(string item) => test.Inputs.Single(i => i.Transition == transition && i.Item == item).Value;
        var order = new Order(Value("customer-code"), Value("item-product-code"), int.Parse(Value("item-quantity")),
            int.Parse(Value("item-unit-price")), Value("shipping-address"));
        if (order.Amount != int.Parse(Value("total-amount")))
            throw new InvalidDataException($"{test.Id}: 明細と合計金額が一致しません。");
        return order;
    }

    private const string Start = "営業担当がテスト用の受注一覧を開き、件数と直近の受注番号を控える。";
    private static readonly Row Open = new("tr-open-form", "受注登録を開く", "受注一覧で「新規受注」を押す。",
        "受注登録に切り替わり、顧客コード、明細、合計金額、配送先住所を入力できる。");

    private static Row Submit(Order o) => new("tr-submit-ok", "受注を確定する",
        $"{o.Form} を入力し、「登録」を押す。一覧で発行された受注番号を控え、受注と明細を照会する。",
        $"一覧が1件増える。同じ番号に {o.Customer}、{o.Address}、{o.Line}、合計 {o.Amount} 円が保存される。", "post/pc-1");

    private static Row Cancel(string action) => new("tr-cancel-form", "登録を取りやめる",
        action + "「中止」を押し、受注一覧と与信審査の受付履歴を調べる。",
        "一覧に戻る。件数と直近の番号は変わらず、入力中の受注・明細も審査依頼も残らない。", "post/pc-1");

    private static Row Invalid(TestTemplate test)
    {
        var entries = test.Inputs.Where(i => i.Transition == "tr-submit-err").ToArray();
        var errors = entries.Where(i => i.Violation != null).ToArray();
        string Field(string id) => id switch
        {
            "customer-code" => "顧客コード", "item-product-code" => "商品コード",
            "item-quantity" => "数量", "item-unit-price" => "単価",
            "total-amount" => "合計金額", "shipping-address" => "配送先住所",
            _ => throw new InvalidDataException($"未定義の入力項目 {id}")
        };
        string values = string.Join("、", entries.Select(i => Field(i.Item) + "は" +
            (i.Value.Length == 0 ? "空欄" : i.Value))) + "とする。";
        return new("tr-submit-err", "エラーと保存の有無を調べる", values + "「登録」を押し、各項目のメッセージを読む。",
            "受注登録にとどまり、受注は増えない。" + string.Join(" ", errors.Select(e => $"「{e.Message}」")),
            string.Join(" ", errors.Select(e => $"validation/{e.Transition}/{e.Occurrence}/{e.Item}/{e.Violation}")));
    }

    private static Procedure Register(Order o, string customer, string setup = "") => new("F-register-happy",
        $"{Start}{o.Customer} は取引中の{customer}顧客。{setup}", "発行された受注番号と合計金額を記入し、次の作業に渡す。", Open, Submit(o))
        { Values = [customer, o.Form] };

    private sealed record Rule(string Id, string Case, string Customer, string Branch, string Range, string Result);
    private static readonly Rule Existing = new("r1", "existing-under-1m", "既存", "t-existing-approved", "100万円未満", "自動承認");
    private static readonly Rule Large = new("r2", "existing-over-1m", "既存", "t-existing-approval", "100万円以上", "上長承認要");
    private static readonly Rule Small = new("r3", "new-under-100k", "新規", "t-new-approved", "10万円未満", "自動承認");
    private static readonly Rule New = new("r4", "new-middle", "新規", "t-new-approval", "10万円以上100万円未満", "上長承認要");
    private static readonly Rule Reject = new("r5", "new-over-1m", "新規", "t-new-rejected", "100万円以上", "与信却下");

    private static Procedure Credit(Order o, Rule rule, bool standalone = false)
    {
        var expected = (o.Customer, o.Amount) switch
        {
            ("C-1001", < 1000000) => Existing, ("C-1001", _) => Large,
            ("C-2001", < 100000) => Small, ("C-2001", < 1000000) => New, ("C-2001", _) => Reject,
            _ => throw new InvalidDataException($"取引中の顧客ではありません。{o.Customer}")
        };
        if (rule != expected) throw new InvalidDataException($"{o.Customer} の {o.Amount} 円は規則 {rule.Id} の対象外です。");
        string result = rule.Result switch
        {
            "自動承認" => "与信が承認済みになり、上長への依頼がない。",
            "上長承認要" => "承認者の審査待ち一覧にこの番号の依頼が1件ある。承認前の在庫引当・出荷はない。",
            "与信却下" => "与信却下が記録され、承認依頼、引当、帳票準備、出荷指示がない。",
            _ => throw new ArgumentException(rule.Id)
        };
        return new("F-" + rule.Case,
            standalone ? $"取引中の{rule.Customer}顧客 {o.Customer} の受注 O-{rule.Id}（{o.Line}）を審査前の状態で用意する。"
                : "営業担当が登録した受注番号で審査の処理履歴を開く。再登録しない。",
            $"対象の受注番号と「{rule.Result}」の判定を記入する。{result}",
            new("t-start", "審査を特定する", standalone ? $"O-{rule.Id} の自動与信審査を実行し、履歴を開く。" : "引き継いだ番号を審査要求と照合する。",
                $"対象の受注1件が審査に入り、顧客コードは {o.Customer}。"),
            new("t-to-customer", "判定に使った値を読む", "顧客マスタと受注の合計金額を、審査が読み取った値と照合する。",
                $"顧客区分は{rule.Customer}、取引状態は取引中、合計金額は {o.Amount} 円。"),
            new(rule.Customer == "既存" ? "t-existing" : "t-new", "顧客区分で分岐する", "審査履歴で適用された金額条件を読む。",
                $"{rule.Customer}顧客の「{rule.Range}」に該当する。"),
            new(rule.Branch, "結果と後続処理を照合する", "同じ受注番号で審査結果、承認者の依頼一覧、出荷準備の状態を照会する。",
                $"規則 {rule.Id} の判定は「{rule.Result}」。{result}", $"rule/credit-check/{rule.Id} post/pc-1"))
        { Values = [rule.Id, rule.Customer, o.Customer, o.Amount.ToString()] };
    }

    private static Procedure Approve(Order o, bool accept) => new(accept ? "manual-approval-approved" : "manual-approval-rejected",
        "承認者が対象番号の審査依頼を開く。", accept ? "承認した受注番号を記入する。その番号だけが出荷準備に進む。" : "却下で終了し、出荷準備は始まらない。",
        new(null, "取引履歴と回収見込みを調べる", $"対象の受注番号で顧客 {o.Customer} の注文を開き、合計 {o.Amount} 円と取引履歴、回収予定を照合する。",
            accept ? "既存顧客で過去の入金遅延がなく、今回の回収予定日を確認できる。" : "新規顧客で入金実績がなく、回収見込みを裏づける資料がない。"),
        new(null, "審査結果を記録する", accept ? "承認し、履歴と出荷準備の受付を開く。" : "回収見込みを確認できないため却下し、受注処理の履歴を開く。",
            accept ? "同じ番号に上長承認の記録がある。在庫引当と帳票準備を開始できる。" :
                "同じ番号に上長の却下が残る。引当、帳票、出荷指示は0件。", "post/pc-1"));

    private static Procedure Allocate(Order o, int available, bool standalone = false)
    {
        bool shortage = available < o.Count;
        string start = standalone ? $"承認済みの未引当受注 O-101（{o.Line}）を用意し、有効在庫を {available} 個にする。" :
            "在庫管理システムの処理履歴で、承認を受けた受注番号を開く。";
        string stock = $"{o.Product} の有効在庫 {available} 個、注文 {o.Count} 個。";
        return new Procedure(shortage ? "F-allocate-shortage" : "F-allocate-happy", start,
            shortage ? "受注は在庫不足で終了し、営業担当に欠品内容が届く。" : "引当数と指示数が一致する。受注番号と出荷番号を記入する。",
            new("t-start", "引当対象を確認する", standalone ? "O-101 を指定して在庫引当サービスを実行する。" : "承認した受注番号で在庫引当の依頼を開く。",
                $"対象の明細は {o.Line}。別の受注が含まれない。"),
            new("t-to-check", "注文数と在庫数を比べる", "引当前の倉庫の有効在庫と、サービスが照会した数量を比べる。", stock),
            shortage
                ? new("t-shortage", "欠品を確認する", "引当結果の欠品明細を開く。", $"{o.Product} が {o.Count - available} 個不足。部分引当はない。")
                : new("t-enough", "引当可能数を確認する", "全明細について引当結果を開く。", $"欠品は0件。{o.Count} 個すべてが引当対象になる。"),
            shortage
                ? new("t-done-shortage", "通知を受け取る", "営業担当の通知を開き、受注番号と欠品記録を突き合わせる。",
                    $"同じ番号、商品 {o.Product}、不足 {o.Count - available} 個の通知が届く。", "post/pc-2")
                : new("t-done-allocated", "出荷指示を照合する", "在庫台帳と出荷指示を受注番号で検索する。",
                    $"有効在庫は {available - o.Count} 個。引当数と出荷指示は {o.Count} 個。出荷指示は1件。", "post/pc-1"),
            shortage
                ? new(null, "欠品時の状態を確かめる", "処理履歴、倉庫台帳、出荷指示を開く。",
                    $"受注は在庫不足。引当と出荷指示は0件、有効在庫は {available} 個のまま。", "post/pc-1")
                : new(null, "出荷前の状態を読む", "出荷指示の発送履歴を見る。", "まだ出荷日は記録されていない。"))
            { Values = [o.Product, o.Count.ToString(), available.ToString()] };
    }

    private static Procedure Invoice(Order o) => new("prepare-invoice-prepared", "営業担当が承認後に作成を始めた帳票を開く。",
        "倉庫担当が納品書と請求書を参照できる。受注番号と両帳票の番号を記入する。",
        new(null, "合流前の出荷を調べる", "引当の完了後、帳票を確定する前に出荷の状態を読む。", "出荷指示はあるが、商品は未発送。出荷日は空欄。"),
        new(null, "納品書と請求書をそろえる", "同じ番号の納品書と請求書を確定し、宛先と明細を照合する。",
            $"2種類とも宛先は {o.Customer}。明細は {o.Line}。請求額は {o.Amount} 円。", "post/pc-1"));

    private static Procedure Ship(Order o) => new("ship-order-shipped", "倉庫担当が引当済みの出荷指示と確定済みの帳票を受注番号で突き合わせる。",
        "発送履歴と出荷日が同じ出荷指示に残る。",
        new(null, "梱包する", "出荷指示の明細と納品書を照合し、検証用の商品を梱包する。",
            $"指示と納品書はともに {o.Product} が {o.Count} 個。配送先は {o.Address}。"),
        new(null, "発送を記録する", "配送業者役にテスト用の荷物を渡す。引渡日を出荷指示に記録して開き直す。",
            "引当と両帳票の確定後に1件だけ発送され、出荷日は引渡日と同じ。", "post/pc-1"));

    private static Procedure Release() => new("F-release-happy",
        "取消依頼のある未発送受注 O-201 を用意する。商品 P-1001 は有効在庫7個、引当済み5個、出荷指示 S-201 が1件。",
        "引当解除と出荷指示の取消が同じ受注に反映される。",
        new("t-start", "取消対象を特定する", "O-201 の在庫引当解除を実行し、処理履歴を開く。", "対象は未発送の S-201 と P-1001 の5個。"),
        new("t-done", "戻した数量を確認する", "在庫台帳の増減と O-201 の有効な出荷指示を照会する。",
            "有効在庫が7個から12個に戻る。O-201 の引当は0個、S-201 は取り消され、発送対象に残らない。", "post/pc-1"));

    public static void Define(Catalog c)
    {
        var normal = new Order("C-1001", "P-1001", 5, 100000, "東京都千代田区丸の内1-1-1");
        var recovery = c.Feature("register-validation-recovery");
        var fixedOrder = Values(recovery, "tr-submit-ok");
        var stopped = c.Feature("register-stopped-customer");
        var blocked = Values(stopped, "tr-submit-err");
        var cancel = new Procedure("F-register-cancel", Start, "受注を登録せず一覧に戻る。", Open,
            Cancel($"顧客コードに {normal.Customer}、商品コードに {normal.Product} を入力し、数量は空欄のままにする。"));
        c.Add(Register(Values(c.Feature("register-happy"), "tr-submit-ok"), "既存"));
        c.Add(cancel);
        c.Add(new("F-register-validation-recovery", Start + $"{fixedOrder.Customer} は取引中。", "訂正後の受注だけが1件残る。", Open,
            Invalid(recovery),
            Submit(fixedOrder)));
        c.Add(new("F-register-stopped-customer", Start + $"{blocked.Customer} は取引停止中。", "登録を拒否した顧客の受注は残らない。", Open,
            Invalid(stopped), Cancel("エラーを確認して値を直さずに")));
        var large = normal with { Count = 15 };
        var small = normal with { Customer = "C-2001", Count = 1, Price = 50000 };
        var medium = small with { Count = 6 };
        var high = small with { Count = 24 };
        var lowStock = normal with { Product = "P-9001", Count = 10, Price = 50000 };
        var highShort = lowStock with { Count = 20 };
        foreach (var (order, rule) in new[] { (normal, Existing), (large, Large), (small, Small), (medium, New), (high, Reject) })
            c.Add(Credit(order, rule, standalone: true));
        c.Add(Allocate(normal, 20, standalone: true));
        c.Add(Allocate(lowStock, 2, standalone: true));
        c.Add(Release());

        c.Business("cancel-before-shipment", new Part(Release()));
        c.Business("register-cancelled", new Part(cancel));
        c.Business("auto-credit-rejected", new(Register(high, "新規")), new(Credit(high, Reject), "新規顧客の120万円の受注番号を使う。", 1));
        c.Business("manual-approval-rejected",
            new(Register(medium, "新規", "回収見込みの資料は用意しない。")),
            new(Credit(medium, New), "新規顧客の30万円の受注番号を使う。", 1),
            new(Approve(medium, false), "審査依頼の受注番号と金額を引き継ぐ。", 2));

        Fulfill("happy-auto-approved", normal, Existing, 20);
        Fulfill("happy-manual-approved", large, Large, 20);
        Fulfill("stock-shortage-terminate", lowStock, Existing, 2);
        Fulfill("shortage-after-approval", highShort, Large, 2);

        void Fulfill(string id, Order order, Rule rule, int stock)
        {
            var setup = $"{order.Product} の有効在庫は {stock} 個。" +
                (rule == Large ? "過去の入金遅延はなく、今回の回収予定日が決まっている。" : "");
            List<Part> parts = [new(Register(order, "既存", setup)), new(Credit(order, rule), "登録した番号と金額を引き継ぐ。", 1)];
            if (rule == Large) parts.Add(new(Approve(order, true), "審査依頼の受注番号を使う。", 2));
            int approval = parts.Count;
            var allocation = Allocate(order, stock);
            if (stock < order.Count)
                allocation = allocation with { Rows = [.. allocation.Rows,
                    new(null, "全体終了を確認する", "不足を記録した時点の業務履歴を開く。",
                        "帳票準備の完了を待たずに在庫不足で全体が終了する。", "end/pc-1"),
                    new(null, "帳票準備の中止を確認する", "営業担当が納品書と請求書の処理状態を、倉庫担当が発送履歴を照会する。",
                        "準備中だった両帳票は中止。確定済み帳票と商品の発送は0件。", "end/pc-3")] };
            parts.Add(new(allocation, "承認後、営業担当が同じ番号で納品書・請求書の作成を開始して確定前で待つ。並行して在庫を引き当てる。", approval));
            if (stock >= order.Count)
            {
                parts.Add(new(Invoice(order), "引当と同じ承認済み受注の番号を使う。", approval));
                parts.Add(new(Ship(order), "出荷指示と両帳票の受注番号が同じときだけ出荷する。", parts.Count - 1, parts.Count));
            }
            c.Business(id, [.. parts]);
        }
    }
}
