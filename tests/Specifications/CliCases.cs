using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Core.Validation;

namespace Specifications;

internal static class CliCases
{
    private const string Start = "開発者が書き込み可能な空の作業場所を用意する。他のテストとは共有しない。";
    private const string Template = "開発者が受注管理モデルと配布用の架空の合格例（order-management-passed.json）を用意する。";
    private const string Stop = "失敗の理由を記録して以降の処理を行わない。";
    private const string Installed = "最小モデル、スキーマ一式、VS Code の設定がそろう。";
    private const string Matched = "20件の ID と指紋が一致し、各 ID に合格が1件ずつある。";
    private const string FailureFile = "not-a-folder";
    // アプリから起動されると、カレントフォルダーはリポジトリーの外になる。
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
    private static readonly string Model = Path.Combine(Root, "examples", "order-management");
    private static readonly string Sample = Path.Combine(Root, "examples", "results", "order-management-passed.json");
    private static readonly string[] Schemas = Directory.GetFiles(Path.Combine(Root, "schemas"), "*.schema.json");

    public static void Define(Catalog c)
    {
        var init = new Procedure("F-bootstrap-cli-happy", Start, Installed, OpenInit(), Init, Update());
        var fail = new Procedure("F-bootstrap-init-failed", Start, Stop, OpenInit(conflict: true), Conflict(final: true));
        var retry = new Procedure("F-bootstrap-init-retry-outcome", Start, "競合を解消し、再実行を待っている。",
            OpenInit(conflict: true), Conflict(), FixInit(final: true));
        c.Add(init);
        c.Add(fail);
        c.Add(retry);
        c.Add(new("F-bootstrap-init-retry", Start, Installed, OpenInit(conflict: true), Conflict(), FixInit(), Init, Update()));
        c.Add(new("F-bootstrap-init-retry-pending", Start, Stop, OpenInit(conflict: true, second: "schemas"),
            Conflict(), FixInit(remaining: true), Conflict(final: true, remaining: true)));
        c.Add(new("F-bootstrap-schema-failed", Start, Stop, OpenInit(second: FailureFile), Init, SchemaFailure(final: true)));
        c.Add(new("F-bootstrap-schema-retry", Start, Installed, OpenInit(second: FailureFile), Init, SchemaFailure(), Update(retry: true)));
        c.Add(new("F-bootstrap-retry-init-and-schema", Start, Installed, OpenInit(conflict: true, second: FailureFile),
            Conflict(), FixInit(), Init, SchemaFailure(), Update(retry: true)));
        c.Business("bootstrap-happy", new Part(init));
        c.Business("bootstrap-failed", new Part(fail));
        c.Business("bootstrap-retry", new(retry),
            new(init with { Given = "退避後の作業場所をそのまま使う。", Rows = [OpenInit(resume: true), Init, Update()] },
                "競合を解消した場所と再入力した init を引き継ぐ。", 1));

        var verify = new Procedure("F-verify-cli-happy", Template, Matched, OpenResults(), Generate(), Verify());
        var mismatch = new Procedure("F-verify-results-failed", Template, Stop, OpenResults(), Generate(), Mismatch(all: true));
        var fix = new Procedure("F-verify-results-retry-outcome", Template, "再実行するファイルと ID を確認済み。",
            OpenResults(), Generate(), Mismatch(), Correct(final: true));
        c.Add(verify);
        c.Add(mismatch);
        c.Add(fix);
        c.Add(new("F-verify-template-failed", Template, Stop, OpenResults(conflict: true), TemplateFailure(final: true)));
        c.Add(new("F-verify-template-retry", Template, Matched, OpenResults(conflict: true), TemplateFailure(),
            Generate(retry: true), Verify()));
        c.Add(new("F-verify-template-retry-pending", Template, Stop, OpenResults(conflict: true), TemplateFailure(),
            Generate(retry: true), Mismatch(two: true), Correct(partial: true), Mismatch(remaining: true)));
        c.Add(new("F-verify-results-retry", Template, Matched, OpenResults(), Generate(), Mismatch(), Correct(), Verify(resume: true)));
        c.Business("verify-results-happy", new Part(verify));
        c.Business("verify-results-failed", new Part(mismatch));
        c.Business("verify-results-retry", new(fix),
            new(verify with { Given = "訂正した results.json を残す。", Rows = [OpenResults(resume: true), Generate(resume: true), Verify(resume: true)] },
                "訂正済みの results.json を引き継ぎ、ひな形は別名で出力する。", 1));
    }

    private static string FileAt(Session s, string relative) => Path.Combine(s.Work, relative);

    private static Row OpenInit(bool conflict = false, string? second = null, bool resume = false) =>
        new("tr-open-bootstrap", "導入先を指定する",
            (conflict ? "内容が「保管用」のファイル spec を置く。" : "") +
            (second != null ? $"同じ内容のファイル {second} を置く。" : "") +
            (resume ? "退避先 spec.bak と再入力した bizspec init を照合する。" : "作業場所で bizspec init を入力する。"),
            "導入先は spec。スキーマと編集設定はまだ出力されていない。", Measure: s =>
            {
                if (conflict) File.WriteAllText(FileAt(s, "spec"), "保管用");
                if (second != null) File.WriteAllText(FileAt(s, second), "保管用");
                if (!resume) s.Command = ["init"];
                return s.Command is ["init"] &&
                    !Directory.Exists(FileAt(s, "schemas")) && !File.Exists(FileAt(s, ".vscode/settings.json")) &&
                    (!resume || s.Input == s.Work && File.ReadAllText(FileAt(s, "spec.bak")) == "保管用");
            });

    private static Row Conflict(bool final = false, bool remaining = false) =>
        new("tr-init-failed", "競合を確認する", "入力した init を実行し、エラーと出力先を確認する。",
            $"終了コード1。{(remaining ? "schemas" : "spec")} との競合が表示され、既存ファイルは「保管用」のまま。モデルと設定は作られない。",
            final ? "post/pc-1" : "", s =>
            {
                var result = s.Invoke(s.Command);
                string name = remaining ? "schemas" : "spec";
                return result.Code == 1 && result.Output.Contains("競合") &&
                    result.Output.Contains(FileAt(s, name)) && File.ReadAllText(FileAt(s, name)) == "保管用" &&
                    (!remaining || File.ReadAllText(FileAt(s, "spec.bak")) == "保管用") &&
                    !Directory.Exists(FileAt(s, "spec")) && !Directory.Exists(FileAt(s, "schemas")) &&
                    !File.Exists(FileAt(s, ".vscode/settings.json"));
            });

    private static Row FixInit(bool final = false, bool remaining = false) =>
        new("tr-init-retry", "競合ファイルを退避する", "spec を spec.bak に改名し、同じ場所で bizspec init を入力し直す。",
            "spec.bak の内容は「保管用」。spec は空いている。" + (remaining ? "ファイル schemas は残る。" : "再実行できる。"),
            final ? "post/pc-1" : "", s =>
            {
                File.Move(FileAt(s, "spec"), FileAt(s, "spec.bak"));
                s.Output = s.Work;
                s.Command = ["init"];
                return File.ReadAllText(FileAt(s, "spec.bak")) == "保管用" &&
                    !Path.Exists(FileAt(s, "spec")) && File.Exists(FileAt(s, "schemas")) == remaining;
            });

    private static bool Ready(Session s) =>
        File.Exists(FileAt(s, "spec/bizspec.yaml")) && File.Exists(FileAt(s, "spec/business/actors.yaml")) &&
        File.Exists(FileAt(s, "spec/business/objects.yaml")) &&
        File.ReadAllText(FileAt(s, ".vscode/settings.json")).Contains("yaml.schemas") &&
        Schemas.Length > 0 && Schemas.All(f => File.ReadAllText(f).ReplaceLineEndings() ==
            File.ReadAllText(FileAt(s, "schemas/" + Path.GetFileName(f))).ReplaceLineEndings()) &&
        (!File.Exists(FileAt(s, "spec.bak")) || File.ReadAllText(FileAt(s, "spec.bak")) == "保管用");

    private static readonly Row Init = new("tr-init", "最小構成を作成する", "bizspec init を実行して作成されたファイルを開く。",
        "終了コード0。spec のモデル、schemas の全スキーマ、.vscode/settings.json の yaml.schemas がそろう。",
        Measure: s => s.Invoke(s.Command).Code == 0 && Ready(s));

    private static Row SchemaFailure(bool final = false) => new("tr-schema-update-failed", "更新先の競合を確かめる",
        "bizspec export-schemas -o not-a-folder を実行する。",
        "終了コード1。スキーマの出力失敗を表示し、not-a-folder の内容と導入済みファイルを保持する。",
        final ? "post/pc-1" : "", s =>
        {
            var result = s.Invoke("export-schemas", "-o", FailureFile);
            return result.Code == 1 && result.Output.Contains("失敗") &&
                File.ReadAllText(FileAt(s, FailureFile)) == "保管用" && Ready(s);
        });

    private static Row Update(bool retry = false) => new(retry ? "tr-schema-update-retry" : "tr-schema-update", "スキーマを更新する",
        "テスト用の schemas/common.schema.json の $defs だけを空にし、bizspec export-schemas -o schemas を実行する。",
        "終了コード0。全ファイルが配布版のスキーマと一致する。モデル、設定、退避したファイルは残る。",
        "post/pc-1", s =>
        {
            var path = FileAt(s, "schemas/common.schema.json");
            var previous = JsonNode.Parse(File.ReadAllBytes(path))!;
            previous["$defs"] = new JsonObject();
            File.WriteAllText(path, previous.ToJsonString());
            return s.Invoke("export-schemas", "-o", "schemas").Code == 0 &&
                Ready(s) && (!retry || File.ReadAllText(FileAt(s, FailureFile)) == "保管用");
        });

    private static Row OpenResults(bool conflict = false, bool resume = false) =>
        new("tr-open-verify", "ひな形の出力先を決める",
            (conflict ? "ファイル not-a-folder を置く。" : "") +
            $"bizspec export-results-template examples/order-management -o {(conflict ? "not-a-folder/" : resume ? "retry-" : "")}template.json を入力する。",
            "ひな形の出力先は未使用。結果の記入先 results.json とは別のファイル。", Measure: s =>
            {
                if (conflict) File.WriteAllText(FileAt(s, FailureFile), "保管用");
                s.Command = ["export-results-template", Model, "-o", conflict ? "not-a-folder/template.json" : resume ? "retry-template.json" : "template.json"];
                return !Path.Exists(FileAt(s, s.Command[^1])) &&
                    (!resume || s.Input == FileAt(s, "results.json") && File.Exists(s.Input));
            });

    private static Row TemplateFailure(bool final = false) => new("tr-results-template-failed", "ひな形の出力エラーを読む",
        "ファイル not-a-folder の直下にひな形を出力する。",
        "終了コード1。出力できない理由が表示される。not-a-folder は変わらず、結果は作られない。",
        final ? "post/pc-1" : "", s =>
        {
            var result = s.Invoke(s.Command);
            return result.Code == 1 && result.Output.Contains(FailureFile) &&
                File.ReadAllText(FileAt(s, FailureFile)) == "保管用" && !File.Exists(FileAt(s, "results.json"));
        });

    private static Row Generate(bool retry = false, bool resume = false)
    {
        var name = resume ? "retry-template" : "template";
        return new(retry ? "tr-results-template-retry" : "tr-results-template",
        "2形式のひな形を比較する", (retry ? "出力先を作業場所に直す。" : "") +
        $"受注管理の export-results-template を -o {name}.json と -o {name}.csv で実行する。",
        "両方とも終了コード0。20件すべてが skipped。ID と指紋の組が両形式と配布例で一致する。",
        Measure: s =>
        {
            if (retry) s.Command[^1] = "template.json";
            var json = s.Invoke(s.Command);
            var csv = s.Invoke("export-results-template", Model, "-o", name + ".csv");
            var reference = TestResultVerifier.LoadResultsFile(Sample).ToDictionary(r => r.Id, r => r.Fingerprint);
            bool Matches(string file)
            {
                var rows = TestResultVerifier.LoadResultsFile(FileAt(s, file));
                return rows.Select(r => r.Id).Distinct().Count() == 20 && rows.Count == 20 &&
                    rows.All(r => r.Status == TestExecutionStatus.Skipped && reference[r.Id] == r.Fingerprint);
            }
            return json.Code == 0 && csv.Code == 0 &&
                Matches(name + ".json") && Matches(name + ".csv");
        });
    }

    private static JsonObject Filled(Session s)
    {
        var file = JsonNode.Parse(File.ReadAllBytes(FileAt(s, "template.json")))!;
        var sample = TestResultVerifier.LoadResultsFile(Sample).ToDictionary(r => r.Id);
        foreach (var row in file["results"]!.AsArray())
            row!["status"] = sample[row["id"]!.GetValue<string>()].Status.ToString().ToLowerInvariant();
        return file.AsObject();
    }

    private static (int Code, string Output) Reconcile(Session s) =>
        s.Invoke("verify-tests", Model, "--results", "results.json");

    private static Row Verify(bool resume = false) => new("tr-verify-tests", "結果を突き合わせる",
        (resume ? "訂正済みの results.json を使う。" : "ひな形に配布例の合否を記入し、results.json として保存する。") +
        "bizspec verify-tests examples/order-management --results results.json を実行する。",
        "終了コード0。対象20件、合格20件。重複や不足、余分な結果、指紋の不一致はない。",
        "post/pc-1 post/pc-2", s =>
        {
            if (!resume) File.WriteAllText(FileAt(s, "results.json"), Filled(s).ToJsonString());
            var result = Reconcile(s);
            return result.Code == 0 && result.Output.Contains("対象=20, 合格=20") &&
                result.Output.Contains("未対応=0, 孤立=0, 重複=0, 再確認が必要=0");
        });

    private static Row Mismatch(bool all = false, bool two = false, bool remaining = false) =>
        new("tr-verify-tests-failed", "不一致の内訳を確認する",
            (remaining ? "未訂正の1件を残す。" : "合格例の合否を記入し、先頭" + (two ? "2件" : "1件") + "の指紋を64桁の0にする。") +
            (all ? "2件目を failed、3件目を skipped にし、4件目を複製、5件目の ID を extra にする。" : "") +
            "results.json を指定して verify-tests を実行する。",
            $"終了コード1。指紋の異なる{(two ? 2 : 1)}件は再確認。" +
            (all ? "失敗、スキップ、未対応、孤立、重複も各1件。該当 ID が表示される。" : ""),
            all || remaining ? "post/pc-1" : "", s =>
            {
                var path = FileAt(s, "results.json");
                var data = Filled(s);
                var rows = data["results"]!.AsArray();
                string Id(int n) => rows[n]!["id"]!.GetValue<string>();
                var missing = Id(4);
                if (!remaining)
                {
                    rows[0]!["fingerprint"] = new string('0', 64);
                    if (two) rows[1]!["fingerprint"] = new string('0', 64);
                    if (all)
                    {
                        rows[1]!["status"] = "failed";
                        rows[2]!["status"] = "skipped";
                        rows.Add(rows[3]!.DeepClone());
                        rows[4]!["id"] = "extra";
                    }
                    File.WriteAllText(path, data.ToJsonString());
                }
                var result = Reconcile(s);
                return result.Code == 1 &&
                    result.Output.Contains($"再確認が必要={(two ? 2 : 1)}") && result.Output.Contains(Id(remaining ? 1 : 0)) &&
                    (!two || result.Output.Contains(Id(1))) &&
                    (!all || result.Output.Contains("失敗=1, スキップ=1, 未対応=1, 孤立=1, 重複=1") &&
                        new[] { Id(1), Id(2), Id(3), missing, "extra" }.All(result.Output.Contains));
            });

    private static Row Correct(bool final = false, bool partial = false) => new("tr-verify-tests-retry", "記入誤りを直す",
        "配布例で先頭の ID と指紋を照合し、誤って0を記入した先頭の指紋だけを直す。verify-tests に results.json を指定し直す。",
        "先頭の指紋は配布例と一致する。" + (partial ? "2件目は0のまま。" : "全件の ID と指紋を確認できる。"),
        final ? "post/pc-1" : "", s =>
        {
            var path = FileAt(s, "results.json");
            var document = JsonNode.Parse(File.ReadAllBytes(path))!;
            var rows = document["results"]!.AsArray();
            var sample = TestResultVerifier.LoadResultsFile(Sample).ToDictionary(r => r.Id);
            rows[0]!["fingerprint"] = sample[rows[0]!["id"]!.GetValue<string>()].Fingerprint;
            File.WriteAllText(path, document.ToJsonString());
            s.Output = path;
            var differences = TestResultVerifier.LoadResultsFile(path).Where(r => r.Fingerprint != sample[r.Id].Fingerprint).ToArray();
            return partial ?
                differences.Length == 1 && differences[0].Id == rows[1]!["id"]!.GetValue<string>() : differences.Length == 0;
        });
}
