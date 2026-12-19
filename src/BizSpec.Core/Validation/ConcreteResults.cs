using System.Text.Json;

namespace BizSpec.Core.Validation;

internal sealed record MeasuredStep(string Status, string[] Observations, string? Before, string? After, string? Video, double? Start);
internal sealed record MeasuredTest(string Status, MeasuredStep[] Steps);

internal static class ConcreteResults
{
    private sealed record Selection(string[] Records, string[]? Files);
    private sealed record Run(string Scenario, string CaseId, string Fingerprint, string DefinitionFingerprint,
        string Status, Call[] Calls, string? Movie, string? Mode, string? Failure);
    private sealed record Call(string Scenario, string CaseId, string Fingerprint, string? Status, Step[] Steps,
        Procedure[] Setups, Procedure[] Before, Procedure[] After, Database? Database, Settings? Settings,
        JsonElement? Input, JsonElement? Output, string? Movie, double? Start);
    private sealed record Settings(bool? Initialize, bool? Account, bool? Cleanup);
    private sealed record Procedure(string Kind, string Title, bool? Enabled, string? Status, Observation[]? Observations,
        string? Expected, string? Person, string? Error, string? Before, string? After);
    private sealed record Database(string? Status, Judgment? Judgment, JsonElement? Comparison, string Title, int AfterStep);
    private sealed record Step(string? Status, Observation[]? Observations, string? After, double? Start,
        Judgment? Judgment, string Title, string Action, string Expected, string? Error, string? Before);
    private sealed record Judgment(bool Passed, string? Comment);
    private sealed record Observation(string Name, string Expected, string Actual, bool? Passed)
    {
        public bool Matches => !string.IsNullOrWhiteSpace(Name) && Expected != null && Expected == Actual && Passed != false;
    }
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };

    internal static ConcreteReview ForDisplay(ModelAnalysisContext analysis, string? definitions, string? results)
    {
        var review = analysis.Concrete = new ConcreteReview(analysis, definitions);
        if (results == null) return review;
        var entries = Load(results, review);
        review.Report = TestResultVerifier.Verify(analysis.Tests, entries);
        foreach (var step in review.Runs.Values.SelectMany(r => r.Steps))
        {
            Capture(step.Before);
            Capture(step.After);
            Capture(step.Video);
        }
        return review;

        void Capture(string? file)
        {
            if (file != null && !review.Media.ContainsKey(file))
                review.Media.Add(file, File.ReadAllBytes(file));
        }
    }

    internal static IReadOnlyList<TestResultEntry> Load(string file, ConcreteReview? review)
    {
        if (review is not { HasDefinitions: true }) return TestResultVerifier.LoadResultsFile(file);
        IReadOnlyList<TestResultEntry> Legacy(string path)
        {
            review.ResultFiles.Add(path);
            var entries = TestResultVerifier.LoadResultsFile(path);
            foreach (var entry in entries)
                if (review.Cases.TryGetValue(entry.Id, out var item) && item.Tests.Length != 0)
                    throw new InvalidDataException($"具体テストと結果ファイルの対象が重複しています。{entry.Id}");
            return entries;
        }
        if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return Legacy(file);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("records", out _))
            return Legacy(file);

        var selection = doc.RootElement.Deserialize<Selection>(Options)!;
        if (selection.Records == null || selection.Records.Any(string.IsNullOrWhiteSpace)
            || selection.Files?.Any(string.IsNullOrWhiteSpace) == true || doc.RootElement.TryGetProperty("results", out _))
            throw new InvalidDataException("records には採用する実行記録の一覧だけを指定してください。");
        var root = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var definitions = review.Cases.Values.SelectMany(c => c.Tests).ToDictionary(t => t.Id);
        foreach (var name in selection.Records)
        {
            var path = Path.GetFullPath(name, root);
            review.ResultFiles.Add(path);
            var run = JsonSerializer.Deserialize<Run>(File.ReadAllBytes(path), Options);
            if (run?.Scenario == null || !definitions.TryGetValue(run.Scenario, out var test)
                || run.CaseId != test.CaseId || run.Calls == null || run.Calls.Any(c => c?.Steps == null)
                || run.Status is not ("合格" or "不合格" or "中断" or "エラー"))
                throw new InvalidDataException($"不明なテストまたは不正な実行記録です。{name}");
            var fresh = run.Fingerprint == test.Fingerprint && run.DefinitionFingerprint == test.Digest()
                && run.Calls.Length == test.Calls.Length && run.Calls.Zip(test.Calls).All(pair =>
                    pair.First.Scenario == pair.Second.Feature && pair.First.CaseId == pair.Second.CaseId &&
                    pair.First.Fingerprint == pair.Second.Fingerprint && pair.First.Steps.Length == pair.Second.Steps.Length);
            var directory = Path.GetDirectoryName(path)!;
            string? Evidence(string? leaf, string extension)
            {
                if (string.IsNullOrEmpty(leaf) || Path.GetFileName(leaf) != leaf || Path.GetExtension(leaf) != extension) return null;
                var local = Path.Combine(directory, leaf);
                review.ResultFiles.Add(local);
                return File.Exists(local) && !File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint) ? local : null;
            }
            var steps = new List<MeasuredStep>();
            var fullMovie = Evidence(run.Movie, ".webm");
            foreach (var call in run.Calls)
            {
                var clip = Evidence(call.Movie, ".webm");
                var movie = fullMovie ?? clip;
                foreach (var procedure in (call.Setups ?? []).Concat(call.Before ?? []).Concat(call.After ?? []))
                {
                    Evidence(procedure?.Before, ".png");
                    Evidence(procedure?.After, ".png");
                }
                foreach (var step in call.Steps)
                {
                    if (step == null || step.Observations?.Any(o => o is null) == true)
                        throw new InvalidDataException($"手順の記録が不正です。{name}");
                    var observations = (step.Observations ?? []).Select(o => $"{o.Name}　期待 {o.Expected} ／ 実測 {o.Actual}").ToList();
                    if (step.Judgment is { } judgment)
                        observations.Add($"目視で{(judgment.Passed ? "合格" : "不合格")}　{judgment.Comment}");
                    if (!string.IsNullOrWhiteSpace(step.Error)) observations.Add(step.Error);
                    var before = Evidence(step.Before, ".png");
                    double? start = fullMovie != null ? step.Start : step.Start - call.Start;
                    steps.Add(new(step.Status ?? "未実行", [.. observations],
                        step.Status == "ng" || step.Error != null ? before : null,
                        Evidence(step.After, ".png"), movie, start >= 0 ? start : null));
                }
            }
            if (fresh && run.Status == "合格")
            {
                if (run.Mode is not ("auto" or "guided") || run.Failure != null)
                    throw new InvalidDataException($"合格と実行モードまたは失敗理由が一致しません。{name}");
                int offset = 0;
                for (int i = 0; i < run.Calls.Length; i++)
                {
                    ValidatePassedCall(run, i, test.Calls[i], offset, name);
                    offset += run.Calls[i].Steps.Length;
                }
            }
            if (!review.Runs.TryAdd(test.Id, new(fresh ? run.Status : "再確認", fresh ? [.. steps] : [])))
                throw new InvalidDataException($"実行記録が重複しています。{test.Id}");
        }
        var results = new List<TestResultEntry>();
        foreach (var extra in selection.Files ?? []) results.AddRange(Legacy(Path.GetFullPath(extra, root)));
        foreach (var item in review.Cases.Values.Where(c => c.Tests.Length != 0))
        {
            var states = item.Tests.Select(t => (t.Id, Status: review.Runs.GetValueOrDefault(t.Id)?.Status ?? "未実行")).ToArray();
            var status = states.Any(s => s.Status is "不合格" or "エラー") ? TestExecutionStatus.Failed :
                item.Missing.Length == 0 && states.All(s => s.Status == "合格") ? TestExecutionStatus.Passed : TestExecutionStatus.Skipped;
            var note = string.Join("、", states.Select(s => $"{s.Id} {s.Status}"));
            if (item.Missing.Length != 0) note += "（確認漏れ）";
            results.Add(new(item.Id, status, note, 0, states.Any(s => s.Status == "再確認") ? "" : item.Tests[0].Fingerprint));
        }
        return results;
    }

    private static void ValidatePassedCall(Run run, int index, ConcreteCall definition, int offset, string file)
    {
        var call = run.Calls[index];
        static bool Valid(Procedure? p) => p is { Enabled: true, Status: "ok", Error: null } &&
            (p.Kind is not ("given" or "then") || p.Observations is { Length: > 0 }) &&
            (p.Observations == null || p.Observations.All(o => o is { Matches: true }));

        bool MatchesSetting(Procedure? p, bool enabled) => enabled ? Valid(p) :
            p is { Enabled: false, Status: null, Error: null };

        if (call.Status != "ok" || call.Settings != new Settings(definition.Initialize, definition.SwitchAccount, definition.Clean)
            || call.Setups == null || !call.Setups.All(p => Valid(p) && p.Kind == "prepare")
            || call.Before == null || !call.Before.All(p => p?.Kind switch
            {
                "given" => Valid(p),
                "initialize" => MatchesSetting(p, definition.Initialize),
                "account" => MatchesSetting(p, definition.SwitchAccount),
                _ => false
            })
            || !call.Setups.Concat(call.Before).Where(p => p.Enabled == true)
                .Select(p => new ConcretePreparation(p.Kind, p.Title, p.Expected, p.Person)).SequenceEqual(definition.Preparations)
            || call.After is not [{ Kind: "then" } then, ..] || !Valid(then) || then.Title != definition.Then
            || !call.After.Skip(1).All(p => p?.Kind == "cleanup" && MatchesSetting(p, definition.Clean))
            || !call.After.Skip(1).Where(p => p.Enabled == true).Select(p => p.Title).SequenceEqual(definition.Cleanup))
            throw new InvalidDataException($"合格と呼び出し {index + 1} の設定、準備または後処理が一致しません。{file}");

        if (!MatchesInput(run.Calls, call.Input, definition))
            throw new InvalidDataException($"呼び出し {index + 1} の入力が指定値または引き継いだ値と一致しません。{file}");

        bool guided = run.Mode == "guided";
        if (definition.DatabaseExpectation is { } expected
            ? call.Database is not { Status: "ok", Comparison: { } comparison } db ||
                db.Title != expected.Title || db.AfterStep != offset + expected.AfterStep ||
                db.Judgment?.Passed == false || guided && db.Judgment == null ||
                !JsonElement.DeepEquals(expected.Comparison, comparison)
            : call.Database != null)
            throw new InvalidDataException($"合格と呼び出し {index + 1} の DB 照合結果が一致しません。{file}");

        for (int i = 0; i < call.Steps.Length; i++)
        {
            var step = call.Steps[i];
            var target = definition.Steps[i];
            if (step.Status != "ok" || step.Error != null || step.Title != target.Title || step.Action != target.Action ||
                step.Expected != target.Expected || step.Observations == null || step.Judgment is { Passed: false } ||
                guided && step.Judgment == null || target.Manual && (!guided || string.IsNullOrWhiteSpace(step.Judgment?.Comment)) ||
                step.Observations.Length != target.Assertions.Length || step.Observations.Zip(target.Assertions).Any(pair =>
                    !pair.First.Matches || pair.First.Name != pair.Second.Name || pair.First.Expected != pair.Second.Expected))
                throw new InvalidDataException($"合格と手順 {offset + i + 1} の実測値が一致しません。{file}");
        }
    }

    private static bool MatchesInput(Call[] calls, JsonElement? input, ConcreteCall definition)
    {
        if (definition.InputValues is { } values)
        {
            if (input is not { ValueKind: JsonValueKind.Object } obj) return false;
            foreach (var field in values.EnumerateObject())
                if (!obj.TryGetProperty(field.Name, out var actual) || !JsonElement.DeepEquals(field.Value, actual)) return false;
        }
        if (definition.Sources.Length == 0) return input.HasValue == definition.InputValues.HasValue;
        // A text workflow carries all preceding observations through a join, omitting duplicate lines.
        var lines = new List<string>();
        foreach (var source in definition.Sources)
        {
            var output = calls[source.Call - 1].Output;
            if (source.Member is { } member)
            {
                if (output is not { ValueKind: JsonValueKind.Object } from || input is not { ValueKind: JsonValueKind.Object } to ||
                    !from.TryGetProperty(member, out var previous) || previous.ValueKind == JsonValueKind.Null ||
                    !to.TryGetProperty(member, out var current) || !JsonElement.DeepEquals(previous, current)) return false;
            }
            else
            {
                if (output is not { ValueKind: JsonValueKind.String } text || string.IsNullOrWhiteSpace(text.GetString())) return false;
                lines.AddRange(text.GetString()!.Split('\n'));
            }
        }
        return lines.Count == 0 || input is { ValueKind: JsonValueKind.String } result &&
            result.GetString() == string.Join("\n", lines.Distinct());
    }
}
