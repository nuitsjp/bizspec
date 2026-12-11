using System.Text;
using System.Text.Json;
using BizSpec.Core.Models;

namespace BizSpec.Core.Validation;

public enum TestExecutionStatus
{
    Passed,
    Failed,
    Skipped,
}

public sealed record ExpectedTestCase(
    string Id,
    string Layer,
    string TargetName,
    string UseCaseName,
    string ScenarioName);

public sealed record TestResultEntry(
    string Id,
    TestExecutionStatus Status,
    string? Note,
    int LineOrIndex);

public sealed record TestVerificationReport(
    IReadOnlyList<ExpectedTestCase> Expected,
    IReadOnlyList<TestResultEntry> Passed,
    IReadOnlyList<TestResultEntry> Failed,
    IReadOnlyList<TestResultEntry> Skipped,
    IReadOnlyList<ExpectedTestCase> Missing,
    IReadOnlyList<TestResultEntry> Unexpected,
    IReadOnlyList<string> DuplicateIds)
{
    public bool IsSuccess =>
        Failed.Count == 0
        && Skipped.Count == 0
        && Missing.Count == 0
        && Unexpected.Count == 0
        && DuplicateIds.Count == 0;
}

/// <summary>
/// 論理モデルから導出されるテストケース ID と、実テストの合否一覧（JSON / CSV）を突き合わせる（ADR-66、ADR-68）。
/// </summary>
public static class TestResultVerifier
{
    public static IReadOnlyList<ExpectedTestCase> CollectExpectedTestCases(BizSpecModel model)
    {
        var list = new List<ExpectedTestCase>();

        foreach (var buc in model.BusinessUseCases.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            foreach (var sc in buc.Scenarios)
            {
                list.Add(new ExpectedTestCase(
                    Id: $"business/{buc.Id}/{sc.Id}",
                    Layer: "ビジネス",
                    TargetName: "ビジネス",
                    UseCaseName: buc.Name,
                    ScenarioName: sc.Name));
            }
        }

        foreach (var task in model.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (task.Kind != "manual" || task.Process is null) continue;
            foreach (var sc in task.Process.Scenarios)
            {
                list.Add(new ExpectedTestCase(
                    Id: $"business/tasks/{task.Id}/{sc.Id}",
                    Layer: "ビジネス（マニュアル作業）",
                    TargetName: "ビジネス",
                    UseCaseName: task.Name,
                    ScenarioName: sc.Name));
            }
        }

        foreach (var sys in model.Systems.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            foreach (var suc in sys.SystemUseCases.OrderBy(u => u.Id, StringComparer.Ordinal))
            {
                foreach (var sc in suc.Scenarios)
                {
                    list.Add(new ExpectedTestCase(
                        Id: $"{sys.Id}/{suc.Id}/{sc.Id}",
                        Layer: "システム",
                        TargetName: sys.Name,
                        UseCaseName: suc.Name,
                        ScenarioName: sc.Name));
                }
            }
        }

        return list;
    }

    public static IReadOnlyList<TestResultEntry> LoadResultsFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"実テスト結果ファイルが見つかりません: {filePath}", filePath);

        var ext = Path.GetExtension(filePath);
        var text = File.ReadAllText(filePath, Encoding.UTF8);
        return ext.ToLowerInvariant() switch
        {
            ".json" => ParseJson(text),
            ".csv" => ParseCsv(text),
            _ => throw new InvalidDataException($"未対応のファイル形式です（.json または .csv を指定してください）: {filePath}"),
        };
    }

    public static IReadOnlyList<TestResultEntry> ParseJson(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("results", out var resultsElem)
            || resultsElem.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("JSON のルートは {\"results\": [...]} 形式のオブジェクトである必要があります。");
        }

        var entries = new List<TestResultEntry>();
        var index = 0;
        foreach (var item in resultsElem.EnumerateArray())
        {
            index++;
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"results[{index - 1}] はオブジェクトである必要があります。");

            if (!item.TryGetProperty("id", out var idElem) || idElem.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"results[{index - 1}] に文字列の id が必要です。");
            var id = idElem.GetString()?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException($"results[{index - 1}] の id が空です。");

            if (!item.TryGetProperty("status", out var statusElem) || statusElem.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"results[{index - 1}] に文字列の status が必要です。");
            var status = ParseStatus(statusElem.GetString() ?? "", $"results[{index - 1}]");

            string? note = null;
            if (item.TryGetProperty("note", out var noteElem) && noteElem.ValueKind != JsonValueKind.Null)
            {
                if (noteElem.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException($"results[{index - 1}] の note は文字列である必要があります。");
                note = noteElem.GetString();
            }

            entries.Add(new TestResultEntry(id, status, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), index));
        }

        return entries;
    }

    public static IReadOnlyList<TestResultEntry> ParseCsv(string csvText)
    {
        var rows = ReadCsvRows(csvText);
        if (rows.Count == 0)
            throw new InvalidDataException("CSV ファイルにヘッダー行がありません。");

        var header = rows[0];
        var idCol = FindColumn(header, "id", "テストケースID");
        var statusCol = FindColumn(header, "status", "結果");
        var noteCol = FindColumn(header, "note", "備考");

        if (idCol < 0 || statusCol < 0)
            throw new InvalidDataException("CSV のヘッダーには id（または テストケースID）と status（または 結果）の列が必要です。");

        var entries = new List<TestResultEntry>();
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            var lineNo = r + 1;
            var id = idCol < row.Count ? row[idCol].Trim() : "";
            var statusText = statusCol < row.Count ? row[statusCol].Trim() : "";
            var note = noteCol >= 0 && noteCol < row.Count ? row[noteCol].Trim() : null;

            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException($"CSV {lineNo} 行目の id が空です。");

            var status = ParseStatus(statusText, $"CSV {lineNo} 行目");
            entries.Add(new TestResultEntry(id, status, string.IsNullOrWhiteSpace(note) ? null : note, lineNo));
        }

        return entries;
    }

    public static TestVerificationReport Verify(BizSpecModel model, IReadOnlyList<TestResultEntry> results)
    {
        var expected = CollectExpectedTestCases(model);
        var expectedById = expected.ToDictionary(e => e.Id, StringComparer.Ordinal);

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var duplicateIds = new SortedSet<string>(StringComparer.Ordinal);
        var firstEntriesById = new Dictionary<string, TestResultEntry>(StringComparer.Ordinal);
        var unexpected = new List<TestResultEntry>();

        foreach (var entry in results)
        {
            if (!seenIds.Add(entry.Id))
            {
                duplicateIds.Add(entry.Id);
                continue;
            }
            firstEntriesById[entry.Id] = entry;
            if (!expectedById.ContainsKey(entry.Id))
            {
                unexpected.Add(entry);
            }
        }

        var passed = new List<TestResultEntry>();
        var failed = new List<TestResultEntry>();
        var skipped = new List<TestResultEntry>();
        var missing = new List<ExpectedTestCase>();

        foreach (var exp in expected)
        {
            if (!firstEntriesById.TryGetValue(exp.Id, out var entry))
            {
                missing.Add(exp);
                continue;
            }

            switch (entry.Status)
            {
                case TestExecutionStatus.Passed:
                    passed.Add(entry);
                    break;
                case TestExecutionStatus.Failed:
                    failed.Add(entry);
                    break;
                case TestExecutionStatus.Skipped:
                    skipped.Add(entry);
                    break;
            }
        }

        unexpected.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));

        return new TestVerificationReport(
            Expected: expected,
            Passed: passed,
            Failed: failed,
            Skipped: skipped,
            Missing: missing,
            Unexpected: unexpected,
            DuplicateIds: [.. duplicateIds]);
    }

    private static TestExecutionStatus ParseStatus(string raw, string location) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "passed" => TestExecutionStatus.Passed,
            "failed" => TestExecutionStatus.Failed,
            "skipped" => TestExecutionStatus.Skipped,
            _ => throw new InvalidDataException($"{location} の status が不正です（passed / failed / skipped のいずれかを指定してください）: '{raw}'"),
        };

    private static int FindColumn(IReadOnlyList<string> header, params string[] candidates)
    {
        for (var i = 0; i < header.Count; i++)
        {
            var col = header[i].Trim().TrimStart('\uFEFF');
            foreach (var c in candidates)
            {
                if (string.Equals(col, c, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    private static List<List<string>> ReadCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }

            if (ch == '"' && field.Length == 0)
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                field.Append(ch);
            }
        }

        if (inQuotes)
            throw new InvalidDataException("CSV の引用符が閉じられていません。");

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
