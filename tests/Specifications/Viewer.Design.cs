namespace Specifications;

internal static partial class Viewer
{
    private const string Start = "開発者が examples/order-management を空の作業場所の model にコピーし、bizspec serve model で開く。編集はコピーだけに行う。";
    private const string Continue = "前の手順の model とライブ画面を引き継ぐ。コピーし直さない。";
    private const string Process = "business/use-cases/order-fulfillment.yaml";
    private const string UseCase = "systems/order-sys/use-cases/register-order.yaml";
    private const string Portal = "systems/order-sys/ui/order-portal.yaml";
    private const string Form = "systems/order-sys/ui/order-portal/order-form.yaml";
    private const string Normal = "既存顧客の通常受注を出荷する";
    private const string Approval = "高額受注を上長承認のうえ出荷する";
    private const string Good = "正常に受注を登録する";
    private const string Correct = "入力不備を直して受注を登録する";
    private const string Message = "合計金額は1円以上で入力してください。";

    private static readonly Row BusinessTop = new("tr-nav-biz-top", "業務の一覧を開く", "目次の「業務」を選ぶ。",
        "「受注から出荷まで」「出荷前の受注を取り消す」が並び、営業担当と受注登録の作業を確認できる。");
    private static readonly Row BusinessDetail = new("tr-open-buc", "受注の流れを開く", "業務一覧で「受注から出荷まで」を選ぶ。",
        "業務フローに受注登録、与信審査、上長承認があり、在庫引当と帳票準備が並行する。");
    private static readonly Row BusinessLink = new("tr-nav-buc", "業務の詳細を開く", "「受注から出荷まで」のリンクを選ぶ。",
        "受注登録から出荷までの業務フローが開く。");
    private static readonly Row BusinessCase = new("tr-open-bsc", "通常受注の経路を読む", $"「シナリオ」タブで「{Normal}」を開く。",
        "既存顧客で100万円未満の受注が自動承認から出荷へ進み、上長審査を通らない。");
    private static readonly Row Back = new("tr-back-buc", "業務に戻る", "「受注から出荷まで」に戻る。", "同じ業務のフローとシナリオ一覧を再び選べる。");
    private static readonly Row Objects = new("tr-nav-objects", "業務データを開く", "「業務データ」を選ぶ。", "クラス図と一覧に受注・受注明細・顧客がある。");
    private static readonly Row Order = new("tr-open-object", "受注を選ぶ", "一覧の「受注」を開く。", "受注番号、合計金額、配送先住所、処理状態が並ぶ。");
    private static readonly Row OrderLink = new("tr-nav-object", "受注の利用箇所を開く", "目次の「業務データ」から「受注」を開く。", "受注の属性と利用箇所が表示される。");
    private static readonly Row Edit = new("tr-text-edit-on", "文言を編集する", "文言編集をオンにする。", "概要を選んで文言を入力できる。");
    private static readonly Row EndEdit = new("tr-text-edit-off", "閲覧に戻る", "文言編集をオフにし、同じページを再読み込みする。", "編集欄が閉じ、保存した文言だけが残る。");
    private static readonly Row Structure = new(null, "構造を再検査する", "作業場所で bizspec validate model を実行する。",
        "終了コード0。構造エラーは0件。", "post/pc-1");
    private static readonly Row CheckFlow = new(null, "図と確認範囲を照合する",
        "「受注から出荷まで」の業務フローで通常受注と上長承認の経路を切り替える。「テスト」の「全体の網羅状況」でビジネスレイヤーの行を読む。",
        "上長審査を通るのは高額受注。業務の遷移17本と連続2遷移18組が確認済み。対象外の2組はどちらもシステム側。", "post/pc-2");

    private static Procedure Design(string id, string given, params Row[] rows) =>
        new("F-design-business-" + id, given, "業務の構造、経路、対象外の有無を確認し、設計した版を記録する。",
            [BusinessTop, .. rows, Structure, CheckFlow]);

    private static Procedure HappyDesign(string given, string note) => Design("happy", given,
        new("tr-edit-biz-top", "担当と作業を書く",
            "business/actors.yaml の営業担当の役割と business/tasks/register-order.yaml の概要に「明細と合計を照合する。」を追記して保存する。",
            "営業担当と「受注を登録する」に追記が反映される。受注登録の担当は営業担当のまま。"),
        BusinessDetail,
        new("tr-edit-buc", "業務の流れと目的を書く",
            $"{Process} の概要と happy-auto-approved の目的に「{note}」を追記する。保存後に通常受注の経路を選ぶ。",
            $"概要に「{note}」が表示され、与信の自動承認後に在庫引当と帳票準備を経て出荷する。"),
        BusinessCase, Back);

    private static Procedure CancelDesign() => new("F-design-business-cancel",
        Start + "受注登録の作業概要に「保存済み」と追記して保存する。", "未保存の修正を破棄し、共有と合意を行わない。",
        BusinessTop, Edit, new("tr-cancel-biz-edit", "作業概要の編集を取り消す",
            "「受注を登録する」の概要を「未確定の変更」に書き換えて「取消」を押す。",
            "元の概要に戻り、「保存済み」が残る。「未確定の変更」は残らない。"), EndEdit,
        new(null, "中止を確認する", "作業の YAML と配布先の記録を確認する。",
            "保存済みの追記だけが残り、今回の仕様書の共有も合意もない。", "post/pc-1"));

    private static void DesignCases(Catalog c)
    {
        c.Add(HappyDesign(Start, "承認後に出荷の準備を始める。"));
        c.Add(Design("read-scenarios", Start + $" {Process} で happy-manual-approved の目的だけを「自動承認を確認する。」に変えておく。",
            BusinessDetail, BusinessCase,
            new("tr-sibling-bsc", "高額受注と比べる", "次のシナリオを選ぶ。",
                $"「{Approval}」では上長承認を通る。自動承認と書かれた目的が経路と食い違う。"),
            new("tr-edit-bsc", "目的を直す", "高額受注の目的を「100万円以上で上長が承認した後に出荷する。」に直して保存する。",
                "高額受注の目的だけが変わり、手順には上長審査が残る。"), Back));
        c.Add(Design("object-screens", Start, Objects, Order,
            new("tr-open-spec-from-object", "合計金額を使う画面を開く", "画面項目の表で「合計金額」の「受注登録」を選ぶ。",
                "受注登録の画面イメージと画面項目が表示される。"),
            new("tr-focus-screen-item", "金額の入力欄を特定する", "画面イメージで合計金額の印を選ぶ。",
                $"合計金額の詳細へ移動し、違反時の文言は「{Message}」。")));
        c.Add(Design("attribute-notes", Start, OrderLink,
            new("tr-edit-object", "属性の説明を補う", "business/objects.yaml で受注の合計金額の型を「金額」、説明を「数量と単価の積を全明細で合計した額。」にして保存する。",
                "合計金額の行で型と新しい説明の両方を読める。"),
            new("tr-open-related-object", "明細の型と比べる", "関係のクラス図で「受注明細」を選ぶ。", "数量は整数、単価は金額。合計金額の説明と整合する。")));
        c.Add(Design("object-pages", Start, Objects, Order,
            new("tr-back-objects", "一覧へ戻る", "パンくずの「業務データ」を選ぶ。", "一覧から別の業務データを選べる。"),
            new("tr-open-object", "受注明細と比べる", "一覧の「受注明細」を開く。", "商品コード、数量、単価がある。合計金額は明細でなく受注の属性。")));
        var position = c.Feature("design-business-layout-edit").Inputs.Single(i => i.Item == "class-box-position").Value;
        c.Add(Design("layout-edit", Start, Objects,
            new("tr-edit-objects", "受注に属性を足す", "business/objects.yaml で受注の属性に「受付日」（型「日付」）を追加する。",
                "一覧の受注とクラス図に受付日が加わる。"),
            new("tr-switch-tab", "受注のグループを開く", "クラス図の「受注」タブを選ぶ。", "受注、受注明細、顧客を見比べられる。"),
            new("tr-layout-mode", "配置を編集する", "レイアウト編集をオンにする。", "受注の位置を変更できる。"),
            new("tr-layout-edit", "受注を移動する", $"受注を {position} まで動かし、配置を保存する。",
                $"layouts/class-diagram.yaml の受注の座標は {position}。明細への線が受注につながる。"),
            new("tr-layout-mode", "保存した配置を開く", "保存後にレイアウト編集がオフになったことを確認し、再読み込みして同じタブを開く。", "受注が移動後の位置にあり、受付日も残る。")));
        c.Add(Design("inline-edit", Start, BusinessLink, Edit,
            new("tr-text-save", "業務概要を保存する", "概要に「登録を中止したら与信審査に進まない。」を追記して保存する。",
                $"画面と {Process} の summary の両方に追記が残る。"), EndEdit));
        c.Add(Design("fix-error", Start, BusinessDetail,
            new("tr-spec-error", "未定義の遷移先を保存する", $"{Process} で t-cancelled の遷移先を unknown-end にして保存する。",
                "エラーに問題の遷移先が示され、直前の有効な図が残る。"),
            new("tr-spec-fix", "登録中止へ戻す", "遷移先を end-cancelled に戻し、終了名を「登録取止め」に変えて保存する。",
                "エラーが消え、登録から「登録取止め」に向かう線が表示される。")));
        c.Add(Design("iterate", Start + $" {Process} の register-cancelled シナリオだけを別ファイルに控えて取り除く。", BusinessLink,
            new("tr-flow-uncovered", "未確認の経路を探す", "業務フローの「次の未確認」を押す。", "登録中止に進む未確認の線が表示される。"),
            new("tr-edit-buc", "中止のシナリオを追加する", "控えた register-cancelled を確認先も含めて戻す。",
                "登録中止の線が確認済みになり、業務の遷移が16/17から17/17に戻る。")));
        c.Add(Design("compare-scenarios", Start, BusinessLink,
            new("tr-flow-tab", "図を選ぶ", "「業務フロー」を選ぶ。", "受注から出荷までの図とシナリオ選択欄がある。"),
            new("tr-flow-scenario", "通常受注を選ぶ", $"「{Normal}」を選ぶ。", "自動承認の線と手順が強調される。"),
            new("tr-flow-compare", "上長承認と比べる", $"比較対象に「{Approval}」を選ぶ。", "登録は共通で、上長審査は比較側だけにある。"),
            new("tr-flow-minimap", "分岐に移動する", "拡大してミニマップの与信審査付近を選ぶ。", "与信審査の分岐が表示枠内に移る。"),
            new("tr-flow-step", "図と手順を照らす", "図で「与信を自動審査する」を選ぶ。", "対応する手順と作業の詳細が示される。"),
            new("tr-flow-tab", "シナリオの一覧に切り替える", "「シナリオ」タブを開く。", "各シナリオの目的と終わり方が並ぶ。"),
            new("tr-open-bsc", "シナリオの詳細を開く", $"「{Approval}」を選ぶ。", "与信審査の後に上長が承認する手順と、出荷完了で終わることを読める。")));
        c.Add(Design("trace-data", Start, OrderLink, BusinessLink, OrderLink,
            SystemLink with { Action = "「関連する仕様とシナリオ」で受注管理システムの「受注を登録する」を選ぶ。" }, OrderLink,
            new("tr-nav-bsc", "利用する業務シナリオを調べる", $"「関連する仕様とシナリオ」の「受注から出荷まで」で「7 件のシナリオ」を展開し、「{Normal}」を選ぶ。", "受注を登録した後に与信審査に進む。"),
            OrderLink, new("tr-nav-ssc", "利用する機能シナリオを開く", "「受注を登録する」の「4 件のシナリオ」を展開し、正常登録を選ぶ。",
                "受注を保存するシナリオで、合計金額と配送先住所を読める。")));
        c.Add(Design("direct-scenario", Start,
            new("tr-nav-bsc", "登録中止を直接開く", "目次から「受注登録を途中で中止する」を開く。", "登録中止で終わるシナリオが開く。"),
            new("tr-edit-bsc", "中止時の結果を直す", "register-cancelled の目的を「仮入力の破棄を確認する。」、期待結果を「受注も審査依頼も残らない。」にして保存する。",
                "新しい目的と期待結果が同じページに表示され、経路は登録中止のまま。")));
        c.Add(CancelDesign());
    }
}
