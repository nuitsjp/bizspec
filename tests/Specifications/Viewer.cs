namespace Specifications;

internal static partial class Viewer
{
    private static readonly Row Tests = new("tr-nav-tests", "テスト一覧を開く", "目次から「テスト」を開く。",
        "受注管理の業務8件と機能12件、計20件を確認できる。");
    private static readonly Row Html = new("tr-export-html", "配布用の仕様書を作る",
        "「仕様書を書き出す」を押す。ダウンロードした HTML を別のタブで開き、受注登録の説明とテストを確認する。",
        "単一の HTML で最新の受注登録の説明、図、入力不備のテストを読める。ライブ編集の操作は表示されない。");
    private static readonly Row Csv = new("tr-export-tests", "抽象テストを照合する",
        "「テストCSV」を押し、出力をテストケース ID ごとにまとめる。正常登録の入力値を同じ版の HTML と見比べる。",
        "20種類の ID があり、各 ID の全行で64桁の指紋が一致する。正常登録は5個、単価10万円、合計50万円。", "post/pc-1");
    private static Row Handoff(string version) => new(null, "読めることを確かめる",
        $"HTML と CSV を演習用の共有場所の「{version}」に置く。関係者役がそこから両方を開く。",
        $"関係者役が「{version}」の受注登録と対応するテストを読める。古い版とは区別できる。", "post/pc-2");

    private static Procedure Share(string given, string version) => new("F-share-docs-happy", given,
        $"「{version}」の仕様書と抽象テストケースを関係者役が受け取った。", Tests,
        new("tr-nav-overview", "確認範囲を読む", "「概要」を開く。", "構造エラーはなく、遷移38/38、連続2遷移34/34。"),
        new("tr-nav-review", "未確認と未実行を区別する", "「確認事項」で通常検査の未確認数を読み、直前の「概要」にあった実テストの表示と見比べる。",
            "確認していない遷移はない。実行記録を読み込んでいないテストを合格に数えていない。"),
        Tests, new("tr-nav-ssc", "機能のシナリオを読む", $"テストケース一覧で、対象が「受注を登録する」の行から「{Correct}」を開く。",
            "目的、手順、期待結果と、テストケース ID を1つのページで読める。"),
        Tests with { Title = "テスト一覧に戻る", Expected = "受注登録の正常登録、登録中止、入力訂正、取引停止を含む一覧に戻る。" },
        Html, Csv, Handoff(version));

    private static Procedure Agree(string version, string change) => new("review-spec-agreed",
        $"関係者役が「{version}」の HTML と CSV を開く。", $"合意した版は「{version}」。確認者と確認範囲が議事録に残る。",
        new(null, "業務とシステムの対応を読む", $"受注登録から与信審査と出荷までを図とテストでたどる。{change}",
            "登録を中止した受注は与信審査に進まない。正常登録は与信審査に進み、承認後に在庫と帳票の両方がそろうと出荷する。"),
        new(null, "確認範囲と対象外の理由を読む", "概要とテストの対象外一覧を開き、続けて別の受注を入力する場合の扱いを確認する。",
            "遷移38/38、連続2遷移34/34。登録完了または中止の後に新規登録へ進む2組は別の受注の開始と確認できる。", "post/coverage"),
        new(null, "合意を記録する", "構造エラーと未解決の指摘がないことを確認する。関係者役と開発者役が版と確認範囲を演習用の議事録に記録する。",
            $"「{version}」の仕様とテストの十分性について、双方が合意した記録がある。", "post/pc-1"));

    private static Procedure Request(bool business, string issue) =>
        new(business ? "review-spec-revise-business" : "review-spec-revise-system",
            "関係者役が共有済みの初版を開く。", "開発者役が初版の修正依頼を受け取った。合意は保留する。",
            new Row(null, "修正を依頼する",
                $"初版の「{(business ? "受注から出荷まで" : "受注を登録する")}」を開き、レビュー票に「{issue}」と記入する。開発者役が内容を復唱する。",
                $"初版の該当箇所と「{issue}」という依頼が一致し、修正対象が{(business ? "業務" : "システム")}と記録される。", "post/pc-1"));

    public static void Define(Catalog c)
    {
        DesignCases(c);
        SystemCases(c);
        var share = Share(Continue, "初版");
        c.Add(Share(Start, "初版"));
        c.Add(new("F-share-docs-export-tests", Start + "ブラウザーの開発者ツールで /api/snapshot の通信をブロックする。bizspec.yaml の summary に「変更版」と追記し、ライブ表示が「更新失敗」になるまで待つ。",
            "再取得した版を関係者役が読める。", Tests,
            new("tr-reload", "接続後に取り直す", "通信のブロックを解除して「再取得」を選ぶ。", "ライブ表示に復帰し、更新後の版を取得できる。書き出した HTML の概要で「変更版」を確認する。"),
            new("tr-search", "テストを検索する", $"検索欄に「{Correct}」と入力する。", "入力訂正のシナリオが候補に出る。"),
            new("tr-nav-ssc", "検索結果から開く", "入力訂正のシナリオを選ぶ。", "0円のエラーと12万円に直した後の登録を読める。"),
            Html, Csv, Handoff("変更版")));

        const string biz = "中止した受注が与信審査に進まないことを明記する";
        const string sys = "正常登録で数量と単価から合計金額を照合する";
        const string correction = "入力の訂正と登録の中止を作業概要で区別する";
        var first = HappyDesign(Start + "初版と修正版を別々に保管できる演習用フォルダーを用意する。", "承認後に出荷の準備を始める。");
        var refine = HappyRefine(Continue, "受注と明細の保存を確認する。");
        var revisit = RevisitDesign(Continue);
        var revised = Share(Continue, "修正版");

        Procedure Redesign(string issue, string text)
        {
            var design = HappyDesign(Continue + $"見直し内容は「{issue}」。", text);
            design.Rows[1] = new("tr-edit-biz-top", "担当と作業を書く",
                $"business/tasks/register-order.yaml の概要に「{text}」を追記する。",
                $"「受注を登録する」の概要に「{text}」が表示される。担当者は営業担当のまま。");
            return design;
        }

        var afterReview = Redesign(biz, "登録を中止した受注は与信審査に進まない。");
        var afterRevisit = Redesign(correction, "入力不備は同じ画面で直せる。中止したときだけ登録せずに終わる。");
        var refineAgain = HappyRefine(Continue, "数量5と単価10万円から合計50万円を照合する。");
        var businessReview = Request(true, biz);
        var systemReview = Request(false, sys);

        void Workflow(string id, params Procedure[] procedures)
        {
            var parts = procedures.Select((p, i) => i == 0 ? new Part(p) :
                new Part(p, $"{i}番目の作業結果を引き継ぐ。{procedures[i - 1].Then}", i)).ToArray();
            c.Business(id, parts);
        }

        Workflow("happy-path", first, refine, share, Agree("初版", "初回に合意できるかを判断する。"));
        Workflow("revisit-business-during-refinement", first, revisit, afterRevisit, refine, share,
            Agree("初版", "作業概要に入力訂正と中止の違いが反映されたことを確かめる。"));
        Workflow("revise-business-after-review", first, refine, share, businessReview, afterReview, refine, revised,
            Agree("修正版", "中止後に与信審査へ進まないことが明記されているかを初版と比べる。"));
        Workflow("revise-system-after-review", first, refine, share, systemReview, refineAgain, revised,
            Agree("修正版", "初版の指摘に対し、数量5、単価10万円、合計50万円を照合できるかを確かめる。"));
        Workflow("revise-system-to-revisit-business", first, refine, share, systemReview, revisit, afterRevisit, refineAgain, revised,
            Agree("修正版", "作業での訂正と中止の違い、シナリオでの金額の照合を初版と比べる。"));
        Workflow("cancel-creation", CancelDesign());
        Workflow("cancel-refinement", first, CancelRefinement(Continue));
        Workflow("cancel-after-business-review", first, refine, share, businessReview, afterReview,
            CancelRefinement(Continue + "共有した初版だけを残す。"));
    }
}
