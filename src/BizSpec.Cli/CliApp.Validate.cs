using BizSpec.Yaml.Loading;
using System.Text.Json;
using BizSpec.Core.Validation;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private const string ValidateUsage =
        "使い方: bizspec validate <model-dir> [--definitions <file.json>] [--strict] [--json] [--suggest] [--prime-paths] [--baseline <model-dir>]";

    private static int RunValidate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (TryHandleHelp(args, stdout, ValidateUsage,
            """
            論理モデルの構造と網羅状況を検証します。
              --definitions  具体的なテスト定義を指定する。省略時は全件未作成として評価する
              --strict       シナリオがない場合や未確認の項目がある場合も終了コード 1 を返す
              --json         診断、網羅状況、未確認項目、対象外理由を JSON で出力する
              --suggest      未確認の経路に対するシナリオの候補を表示する
              --prime-paths  プライムパス網羅も評価する
              --baseline     前版とファイル・遷移・テストケースを比較する。--strict では削除があれば終了コード 1
            """))
            return 0;

        var strict = args.Contains("--strict");
        var json = args.Contains("--json");
        var suggest = args.Contains("--suggest");
        var prime = args.Contains("--prime-paths");
        string? modelDir = null;
        string? definitions = null;
        string? baselineDir = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--strict" or "--json" or "--suggest" or "--prime-paths") continue;
            if (args[i] == "--definitions" || args[i].StartsWith("--definitions=", StringComparison.Ordinal))
            {
                var parts = args[i].Split('=', 2);
                var path = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                if (definitions != null || string.IsNullOrWhiteSpace(path) || path.StartsWith('-'))
                {
                    stderr.WriteLine(ValidateUsage);
                    return 2;
                }
                definitions = path;
                continue;
            }
            if (args[i] == "--baseline" || args[i].StartsWith("--baseline=", StringComparison.Ordinal))
            {
                var parts = args[i].Split('=', 2);
                var value = parts.Length == 2 ? parts[1] : i + 1 < args.Length ? args[++i] : null;
                if (baselineDir is not null || string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
                {
                    stderr.WriteLine("オプション --baseline に比較元のディレクトリーを1つ指定してください。");
                    return 2;
                }
                baselineDir = value;
            }
            else if (!TryAcceptPositionalArg(args[i], ref modelDir, stderr)) return 2;
        }
        if (string.IsNullOrWhiteSpace(modelDir))
        {
            stderr.WriteLine(ValidateUsage);
            return 2;
        }

        var result = YamlModelValidator.LoadAndValidate(modelDir, loadImages: false);
        var baseline = baselineDir is null ? null : SameModelDirectory(modelDir, baselineDir)
            ? result : YamlModelValidator.LoadAndValidate(baselineDir, loadImages: false);
        var inventory = result.IsValid && baseline is { IsValid: true }
            ? new InventoryChanges(baseline.Analysis!, result.Analysis!) : null;
        var review = result.IsValid ? result.Analysis!.GetCoverageReview() : null;
        var paths = review is not null && (suggest || prime)
            ? PathEvaluation.Evaluate(result.Analysis!, prime, suggest)
            : null;
        ConcreteReview? concrete = null;
        string? definitionError = null;
        try
        {
            if (result.IsValid) concrete = new ConcreteReview(result.Analysis!, definitions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            if (!json)
            {
                stderr.WriteLine($"具体テスト定義エラー: {ex.Message}");
                return 1;
            }
            definitionError = ex.Message;
        }
        var success = definitionError is null && result.IsValid && baseline?.IsValid != false && paths?.LimitReached != true
            && (!strict || (concrete!.Complete && review!.Complete && paths?.UncoveredPrimePaths is null or 0 && inventory?.HasRemovals != true));
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                success,
                valid = result.IsValid,
                error = definitionError,
                concrete = concrete is null ? null : new
                {
                    covered = concrete.Covered, total = concrete.Cases.Count, complete = concrete.Complete,
                    cases = concrete.Cases.Values.Select(c => new { id = c.Id, status = c.Status, missing = c.Missing }),
                },
                name = result.Model?.Manifest.Name,
                diagnostics = result.Diagnostics.Select(d => new
                {
                    severity = d.Severity.ToString(),
                    file = d.FilePath,
                    d.Element,
                    d.Message,
                    d.TargetRoute,
                    d.TargetAnchor,
                }),
                files = result.Model?.FileVersions.Keys.Order(StringComparer.Ordinal),
                testCaseIds = result.Analysis?.Tests.CaseIds,
                transitionIds = result.Model is null ? null : InventoryChanges.TransitionIds(result.Model).Order(StringComparer.Ordinal),
                inventory,
                baselineErrors = baseline?.Errors.Select(d => new { file = d.FilePath, d.Element, d.Message }),
                coverage = review,
                paths,
            }, new JsonSerializerOptions(IndentedJsonOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return success ? 0 : 1;
        }

        foreach (var diagnostic in result.Diagnostics)
            (diagnostic.Severity == DiagnosticSeverity.Error ? stderr : stdout).WriteLine(diagnostic);

        if (baseline is { IsValid: false })
        {
            stderr.WriteLine("比較元のモデルに構造エラーがあります。");
            foreach (var error in baseline.Errors) stderr.WriteLine(error);
        }
        if (inventory is not null)
        {
            foreach (var items in inventory.Groups)
            {
                stdout.WriteLine($"前版との比較: {items.Kind} {items.Previous} → {items.Current} (追加={items.Added.Length}, 削除={items.Removed.Length})");
                foreach (var id in items.Removed) stdout.WriteLine($"  [削除] {id}");
                foreach (var id in items.Added) stdout.WriteLine($"  [追加] {id}");
            }
        }
        if (review is null)
        {
            stderr.WriteLine($"構造検証失敗: {result.Errors.Count} 件のエラーがあります。");
            return 1;
        }

        var m = result.Model!;
        stdout.WriteLine($"構造検証合格: {m.Manifest.Name} (actors={m.Actors.Count}, objects={m.Objects.Count}, tasks={m.Tasks.Count}, bucs={m.BusinessUseCases.Count}, systems={m.Systems.Count}, uis={m.UserInterfaces.Count}, sucs={m.SystemUseCases.Count}, scenarios={review.Scenarios})");
        stdout.WriteLine($"具体化済み={concrete!.Covered}/{concrete.Cases.Count}");
        foreach (var item in concrete.Cases.Values.Where(c => c.Missing.Length > 0))
            stdout.WriteLine($"  [警告] {item.Status} {item.Id}　{string.Join("、", item.Missing)}");
        var product = review.Product;
        stdout.WriteLine($"網羅状況: 遷移={Ratio(product.CoveredTransitions, product.TotalTransitions)}, " +
            $"連続2遷移={Ratio(product.CoveredPairs, product.EffectiveTotalPairs)} (対象外={product.ExcludedPairs}), " +
            $"作業結果={Ratio(review.CoveredOutcomes, review.TotalOutcomes)}, " +
            $"入力チェック確認={Ratio(review.CoveredChecks, review.TotalChecks)} (対象外={review.ExcludedChecks}), " +
            $"判断規則確認={Ratio(review.CoveredRules, review.TotalRules)} (対象外={review.ExcludedRules})");
        stdout.WriteLine($"  内訳: ビジネス{Layer(product.BusinessLayer)} / システム{Layer(product.SystemLayer)}");
        if (review.Scenarios == 0) stdout.WriteLine("シナリオがありません。");
        foreach (var item in review.Uncovered)
            stdout.WriteLine($"  [未確認] {item.Kind}　{item.Target}　{item.Item} ({item.Id})");
        if (prime)
        {
            var entries = paths!.PrimePaths;
            stdout.WriteLine($"プライムパス={Ratio(entries.Count(p => p.Covered), entries.Count)}");
            foreach (var entry in entries.Where(p => !p.Covered))
                stdout.WriteLine($"  [未確認] {entry.Target} [{string.Join(", ", entry.Path)}]");
        }
        if (suggest)
        {
            foreach (var entry in paths!.Suggestions)
                stdout.WriteLine($"  [候補] {entry.Target}　{entry.SourceFile}　path: [{string.Join(", ", entry.Path)}]" +
                    (entry.Outcome is null ? "" : $"　outcome: {entry.Outcome}"));
            foreach (var entry in paths.Unresolved)
                stdout.WriteLine($"  [候補なし] {entry.Target}　[{string.Join(", ", entry.Path)}] の範囲と対象外理由を確認してください。");
            if (!paths.LimitReached && paths.Suggestions.Count == 0 && paths.Unresolved.Count == 0)
                stdout.WriteLine(review.Complete && paths.UncoveredPrimePaths == 0
                    ? "対象の経路はすべて確認済みです。"
                    : "追加できる経路の候補はありません。未確認項目とユースケースの範囲を確認してください。");
        }
        if (paths?.LimitReached == true)
            stderr.WriteLine("経路探索が上限に達したため、評価を完了できませんでした。対象のフローを分割してください。");
        if (strict && inventory?.HasRemovals == true)
            stderr.WriteLine("前版にあったファイルまたはIDが見つかりません。削除した項目を確認してください。");
        if (strict && (!review.Complete || paths?.UncoveredPrimePaths is > 0))
            stderr.WriteLine("網羅判定に合格しませんでした。シナリオと未確認の項目を確認してください。");
        return success ? 0 : 1;

        static string Ratio(int covered, int total) => total == 0 ? "対象なし" : $"{covered}/{total}";
        static string Layer(LayerCoverageSummary layer) =>
            $"(遷移={Ratio(layer.CoveredTransitions, layer.TotalTransitions)}, 連続2遷移={Ratio(layer.CoveredPairs, layer.EffectiveTotalPairs)}, 対象外={layer.ExcludedPairs})";
    }
}
