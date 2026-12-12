using BizSpec.Yaml.Loading;
using System.Text.Json;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private const string ValidateUsage =
        "使い方: bizspec validate <model-dir> [--strict] [--json] [--suggest] [--prime-paths]";

    private static int RunValidate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (TryHandleHelp(args, stdout, ValidateUsage,
            """
            論理モデルの構造と網羅状況を検証します。
              --strict       シナリオがない場合や未確認の項目がある場合も終了コード 1 を返す
              --json         診断、網羅状況、未確認項目、対象外理由を JSON で出力する
              --suggest      未確認の経路に対するシナリオの候補を表示する
              --prime-paths  プライムパス網羅も評価する
            """))
            return 0;

        var strict = args.Contains("--strict");
        var json = args.Contains("--json");
        var suggest = args.Contains("--suggest");
        var prime = args.Contains("--prime-paths");
        var positional = args.Where(a => a is not ("--strict" or "--json" or "--suggest" or "--prime-paths")).ToArray();
        if (!TryParseModelDirOnly(positional, ValidateUsage, stderr, out var modelDir)) return 2;

        var result = YamlModelValidator.LoadAndValidate(modelDir, loadImages: false);
        var review = result.IsValid ? result.Analysis!.GetCoverageReview() : null;
        var paths = review is not null && (suggest || prime)
            ? PathEvaluation.Evaluate(result.Analysis!, prime, suggest)
            : null;
        var success = result.IsValid && paths?.LimitReached != true
            && (!strict || (review!.Complete && paths?.UncoveredPrimePaths is null or 0));
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                success,
                valid = result.IsValid,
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
                testCaseIds = result.Analysis?.Tests.Cases.Select(t => t.Id),
                transitionIds = result.Model is null ? null : TransitionIds(result.Model).Order(StringComparer.Ordinal),
                coverage = review,
                paths,
            }, new JsonSerializerOptions(IndentedJsonOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return success ? 0 : 1;
        }

        foreach (var diagnostic in result.Diagnostics)
            (diagnostic.Severity == DiagnosticSeverity.Error ? stderr : stdout).WriteLine(diagnostic);

        if (review is null)
        {
            stderr.WriteLine($"構造検証失敗: {result.Errors.Count} 件のエラーがあります。");
            return 1;
        }

        var m = result.Model!;
        stdout.WriteLine($"構造検証合格: {m.Manifest.Name} (actors={m.Actors.Count}, objects={m.Objects.Count}, tasks={m.Tasks.Count}, bucs={m.BusinessUseCases.Count}, systems={m.Systems.Count}, uis={m.UserInterfaces.Count}, sucs={m.SystemUseCases.Count}, scenarios={review.Scenarios})");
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
        else if (!success)
            stderr.WriteLine("網羅判定に合格しませんでした。シナリオと未確認の項目を確認してください。");
        return success ? 0 : 1;

        static string Ratio(int covered, int total) => total == 0 ? "対象なし" : $"{covered}/{total}";
        static string Layer(LayerCoverageSummary layer) =>
            $"(遷移={Ratio(layer.CoveredTransitions, layer.TotalTransitions)}, 連続2遷移={Ratio(layer.CoveredPairs, layer.EffectiveTotalPairs)}, 対象外={layer.ExcludedPairs})";
    }

    private static IEnumerable<string> TransitionIds(BizSpecModel model)
    {
        foreach (var buc in model.BusinessUseCases)
            foreach (var t in buc.Transitions)
                yield return $"business/use-cases/{buc.Id}/{t.Id}";

        foreach (var task in model.Tasks)
            if (task.Process is not null)
                foreach (var t in task.Process.Transitions)
                    yield return $"business/tasks/{task.Id}/{t.Id}";

        foreach (var system in model.Systems)
        {
            foreach (var ui in system.UserInterfaces)
                foreach (var t in ui.Transitions)
                    yield return $"systems/{system.Id}/ui/{ui.Id}/{t.Id}";
            foreach (var uc in system.SystemUseCases.Where(u => u.Kind == "service"))
                foreach (var t in uc.Transitions)
                    yield return $"systems/{system.Id}/use-cases/{uc.Id}/{t.Id}";
        }
    }
}
