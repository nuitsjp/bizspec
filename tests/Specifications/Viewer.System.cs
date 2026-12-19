namespace Specifications;

internal static partial class Viewer
{
    private static readonly Row Systems = new("tr-nav-systems", "システムの一覧を開く", "目次の「システム」を選ぶ。",
        "受注管理システムと在庫管理システムが表示される。");
    private static readonly Row Detail = new("tr-open-sys-detail", "受注管理を選ぶ", "一覧から「受注管理システム」を開く。",
        "受注ポータル、受注登録、自動与信審査を確認できる。");
    private static readonly Row DetailLink = Detail with { Transition = "tr-nav-sys-detail", Action = "目次から「受注管理システム」を選ぶ。" };
    private static readonly Row Ui = new("tr-open-ui", "受注ポータルを開く", "受注ポータルの画面遷移を選ぶ。",
        "受注一覧と受注登録を結ぶ線と、入力不備で受注登録にとどまる線がある。");
    private static readonly Row UiLink = Ui with { Transition = "tr-nav-ui", Action = "目次から受注ポータルの画面遷移を開く。" };
    private static readonly Row DetailBack = Detail with { Transition = "tr-back-sys-detail", Action = "パンくずの「受注管理システム」を選ぶ。" };
    private static readonly Row Registration = new("tr-open-suc", "受注登録の仕様を読む", "一覧の「受注を登録する」を開く。",
        "受注ポータルの受注一覧から登録を始め、登録完了か中止で一覧に戻る。");
    private static readonly Row SystemLink = Registration with { Transition = "tr-nav-suc", Action = "目次から「受注を登録する」を開く。" };
    private static readonly Row GoodCase = new("tr-open-ssc", "正常登録の操作を読む", $"「{Good}」を開く。",
        "顧客 C-1001、商品 P-1001、数量5、単価100000、合計金額500000で登録する。");
    private static readonly Row RetryCase = new("tr-open-ssc", "訂正の操作を読む", $"「{Correct}」を開く。",
        "合計金額0でエラーになる。顧客 C-1002、商品 P-1002、数量2、単価60000、合計金額120000と配送先住所を記入して登録する。");
    private static readonly Row CaseBack = new("tr-back-suc", "受注登録の仕様に戻る", "戻るリンクで「受注を登録する」を開く。",
        "同じユースケースの登録完了と中止を確認できる。");
    private static readonly Row OpenScreen = new("tr-open-screen-spec", "受注登録の画面仕様を読む", "画面一覧の「受注登録」を開く。",
        $"合計金額の行に「数値入力」「1円以上であること」と「{Message}」が表示される。");
    private static readonly Row FromScreen = new("tr-open-ssc-from-spec", "金額の違反例を読む",
        "合計金額の入力チェックから確認シナリオを選ぶ。", $"「{Correct}」で0円のときに「{Message}」と表示される。");
    private static readonly Row FromDiagram = RetryCase with { Transition = "tr-open-ssc-from-ui",
        Action = "画面遷移の「入力チェックの確認状況」を展開し、合計金額の確認シナリオを選ぶ。" };
    private static readonly Row FromCase = OpenScreen with { Transition = "tr-open-spec-from-ssc",
        Action = "「画面と操作」で合計金額の入力値を控え、同じ行の「受注登録」を開いて項目名と入力チェックを照合する。" };
    private static readonly Row FromSpec = Registration with { Transition = "tr-open-suc-from-spec",
        Action = "この画面を使うユースケースから「受注を登録する」を選ぶ。" };
    private static readonly Row UiBack = Ui with { Transition = "tr-back-ui-from-spec", Action = "パンくずから受注ポータルの画面遷移に戻る。" };
    private static readonly Row SystemCheck = new(null, "図と網羅状況を確認する",
        "bizspec validate model を実行する。受注ポータルの画面遷移図で登録・入力エラー・中止の線を確認する。",
        "構造エラーは0件。システムの遷移21本と連続2遷移16組が確認済み。入力不備では受注登録にとどまる。", "post/pc-1");

    private static Procedure Refine(string id, string given, params Row[] rows) =>
        new("F-" + id, given, "画面の仕様と遷移に矛盾がなく、確認範囲を記録した。", [Systems, .. rows, SystemCheck]);

    private static Procedure HappyRefine(string given, string note) => Refine("refine-system-happy", given,
        new("tr-edit-systems", "システムの説明を書く", "systems/order-sys/system.yaml の概要に「明細ごとに数量を入力する。」を追記する。",
            "受注管理システムの概要だけに追記が反映される。"),
        Detail,
        new("tr-edit-sys-detail", "機能と画面の対応を書く",
            $"{UseCase} の概要に「受注一覧から始める。」を追記し、{Portal} の説明に「営業担当が使用する。」を追記する。",
            "システムの一覧と図に受注登録のユースケースがあり、受注ポータルの画面遷移を選べる。"),
        Ui,
        new("tr-edit-ui", "登録時の応答を書く", "受注登録画面の説明に「合計金額は1円以上。」を加え、tr-submit-ok の効果を「受注と明細を保存して一覧へ戻る」にする。",
            "受注登録から受注一覧に戻る登録成功の線があり、遷移の表に変更後の効果が表示される。"),
        DetailBack, Registration,
        new("tr-edit-suc", "正常登録の確認内容を書く", $"register-happy の目的を「{note}」にして保存する。",
            $"受注登録の正常シナリオに「{note}」が反映され、4本の遷移が対象のまま残る。"),
        GoodCase,
        new("tr-edit-ssc", "保存される明細を指定する", "正常登録の期待結果に「P-1001 が5個保存される。」を記載する。再確認時は同じ文を重ねて書かない。",
            "数量5の入力と、5個保存されるという期待結果を同じシナリオで照合できる。"),
        CaseBack);

    private static Procedure Revisit(string id, string given, string issue, params Row[] rows) =>
        new("F-" + id, given, "開発者が「受注を登録する」の見直し箇所を記録し、業務設計に戻る。",
            [Systems, .. rows, new("tr-back-buc-from-suc", "元の業務へ戻る",
                "使用元から「受注から出荷まで」を開く。「業務フロー」で「すべての経路」を選び、登録完了と登録中止の行き先を見比べて、見直し内容を記録する。",
                $"登録完了は与信審査へ、中止は登録中止へ進む。見直し内容は「{issue}」。", "post/pc-1")]);

    private static Procedure RevisitDesign(string given) => Revisit("refine-system-revisit-business",
        given + "入力不備を直して続ける操作が、業務側の受注登録の説明にないことを確認しておく。",
        "入力の訂正と登録の中止を作業概要で区別する", DetailLink, Ui, DetailBack, Registration);

    private static Procedure CancelRefinement(string given) => new("F-refine-system-cancel",
        given + "受注管理システムの概要に「保存した版」を追記して保存する。",
        "今回のシステムの修正版は共有せず、合意の記録も作らない。",
        Systems, Edit,
        new("tr-cancel-system-edit", "システム概要の変更を取り消す",
            "受注管理システムの概要を「未保存の案」に書き換えて「取消」を押す。",
            "「保存した版」を含む元の概要に戻る。"), EndEdit,
        new(null, "中止後の状態を調べる", "system.yaml と共有したファイルの版、合意記録を確認する。",
            "「未保存の案」は残らない。保存済みの変更は残り、今回の修正版の共有と合意はない。", "post/pc-1"));

    private static void SystemCases(Catalog c)
    {
        c.Add(HappyRefine(Start, "明細と合計金額を保存できることを確かめる。"));
        c.Add(Refine("refine-system-read-scenarios", Start + "register-cancel の期待結果だけを「保存する。」にしておく。",
            Detail, Registration, GoodCase,
            new("tr-sibling-ssc", "中止の場合と比べる", "次のシナリオを表示する。", "「受注登録を中止する」の手順は中止だが期待結果は保存になっている。"),
            new("tr-edit-ssc", "中止時の期待結果を直す", "register-cancel の期待結果を「保存せず一覧に戻る。」にして保存する。",
                "中止の操作と「保存せず一覧に戻る。」が対応する。正常登録の期待結果は変わらない。"), CaseBack));
        c.Add(Refine("refine-system-inline-edit", Start, SystemLink, Edit,
            new("tr-text-save", "受注登録の概要を直す", "概要に「顧客コードは必須。」を追記して保存する。",
                $"画面と {UseCase} の summary に追記がある。"), EndEdit));
        c.Add(Refine("refine-system-fix-error", Start, UiLink,
            new("tr-spec-error", "存在しない画面を指定する", $"{Portal} で tr-submit-ok の遷移先を missing-list にして保存する。",
                "エラーで missing-list を特定できる。直前の画面遷移図を引き続き読める。"),
            new("tr-spec-fix", "一覧へ戻す", "遷移先を order-list に戻し、効果を「受注を確定して一覧へ戻る」にして保存する。",
                "エラーが消え、受注一覧への線と変更後の効果が表示される。")));
        c.Add(Refine("refine-system-iterate", Start + $" {UseCase} の register-validation-recovery と register-stopped-customer を控えて取り除く。",
            SystemLink,
            new("tr-edit-suc", "未確認の入力エラーを補う", "未確認の tr-submit-err を図で特定し、控えた2件を入力例とともに戻す。",
                "受注登録にとどまる線が確認済みになり、入力チェックが7件すべて確認済みになる。")));
        c.Add(Refine("refine-system-screen-spec", Start, DetailLink, Ui, OpenScreen,
            new("tr-open-other-screen", "登録後の画面を読む", "登録成功の遷移先「受注一覧」を開く。", "新規受注ボタンと受注一覧表が表示される。"),
            UiBack, DetailBack, OpenScreen with { Transition = "tr-nav-screen-spec", Action = "目次で受注ポータルの「受注登録」を開く。" },
            new("tr-edit-screen-spec", "金額欄の説明を補う", $"{Form} の total-amount に description として「明細の合計を円で入力する。」を加えて保存する。",
                "合計金額に新しい説明が表示され、入力チェックと画面イメージは残る。")));
        c.Add(Refine("refine-system-check-confirm", Start, UiLink, OpenScreen, FromScreen, FromCase, UiBack));
        c.Add(Refine("refine-system-input-values", Start, SystemLink, RetryCase,
            new("tr-open-spec-from-ssc", "最初の画面を開く", "「画面と操作」の先頭から受注一覧を開く。", "新規受注から受注登録へ進める。"),
            OpenScreen with { Transition = "tr-open-other-screen", Action = "新規受注の遷移先「受注登録」を開く。" }, FromScreen, CaseBack));
        c.Add(Refine("refine-system-check-coverage", Start + "register-stopped-customer だけを控えて取り除く。入力チェックが6/7になる。",
            Detail, Ui, FromDiagram with { Action = "「入力チェックの確認状況」を展開する。取引停止のチェックが未確認であることを確かめ、合計金額の確認シナリオを開く。" },
            FromCase, UiBack,
            new("tr-open-ssc-from-ui", "取引停止の確認を補う",
                "控えたシナリオを戻し、確認状況から取引停止の例を開く。",
                "7/7に戻り、C-9006 の登録を拒んで中止する手順を確認できる。"), CaseBack));
        c.Add(Refine("refine-system-screen-to-suc", Start, UiLink, OpenScreen, FromSpec, GoodCase, CaseBack));
        c.Add(RevisitDesign(Start));
        c.Add(Refine("refine-system-direct-scenario", Start, GoodCase with { Transition = "tr-nav-ssc", Action = $"目次から「{Good}」を開く。" },
            new("tr-edit-ssc", "数量と合計を直す", "register-happy の数量を6、合計金額を600000に変え、期待結果に「6個で60万円の受注を保存する。」を加える。",
                "画面と操作の表で数量6、単価100000、合計金額600000を確認できる。期待結果も6個で60万円となる。")));
        c.Add(CancelRefinement(Start));
        c.Add(Revisit("trace-business-source", Start + "登録中止後の処理について修正依頼を用意する。",
            "中止した受注が与信審査に進まないことを明記する", Detail, Registration));
        c.Add(Revisit("compare-entry-routes", Start + "訂正と中止の違いを作業の説明に補うよう依頼を用意する。",
            "入力を訂正すれば同じ画面で続行でき、中止した場合だけ登録せずに終わる",
            Detail, Registration, GoodCase, FromCase, UiBack, DetailBack, Registration, RetryCase,
            FromCase with { Expected = "控えた0と訂正後の120000は、正常時と同じ合計金額欄への入力。1円以上という条件を満たすのは訂正後の値だけ。" },
            UiBack, DetailBack, Registration));
        c.Add(Refine("check-from-diagram", Start, Detail, Ui, FromDiagram, CaseBack));
        c.Add(Refine("check-from-screen", Start, Detail, Ui, OpenScreen, FromScreen, CaseBack));
        c.Add(Refine("crosscheck-screen-and-diagram", Start, Detail, Ui, OpenScreen, FromSpec, GoodCase,
            FromCase with { Expected = "500000を入力する項目は受注登録の合計金額。" }, UiBack, FromDiagram,
            FromCase with { Expected = "0を入力した項目は正常時の500000と同じ受注登録の合計金額。" }));
    }
}
