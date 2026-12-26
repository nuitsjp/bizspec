using System.Text.Json;

namespace BizSpec.Core.Validation;

/// <summary>
/// 実行記録の保存先。&lt;製品のフォルダー&gt;/&lt;テストID&gt;/&lt;終了日時&gt;-&lt;実行ID&gt;/record.json に置く。
/// フォルダー名は UTC の秒単位。同じ秒に終了した記録は record.json の終了日時で比べる。
/// </summary>
public static class RecordFolder
{
    private const string Prefix = "yyyyMMddTHHmmssZ-";
    private sealed record Header(string? Scenario, string? CaseId, string? Status, DateTimeOffset? FinishedAt);

    public static bool HasRecord(string run) => File.Exists(Path.Combine(run, "record.json"));

    public static string Name(DateTimeOffset finished, string id) =>
        FormattableString.Invariant($"{finished.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{id}");

    public static string RunId(string name) =>
        name.IndexOf("Z-", StringComparison.Ordinal) == Prefix.Length - 2 ? name[Prefix.Length..] : name;

    /// <summary>
    /// 終了が最も新しい「合格」「不合格」「エラー」の記録のフォルダー。「中断」と、別のシナリオを対象にしていた頃の記録は除く。
    /// </summary>
    public static string? Latest(string folder, ConcreteTest test)
    {
        string? latest = null;
        DateTimeOffset? finished = null;
        string? second = null;
        var runs = Directory.EnumerateDirectories(folder, test.Id).SelectMany(Directory.EnumerateDirectories);
        foreach (var run in runs.OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(run);
            if (second != null && !name.StartsWith(second, StringComparison.Ordinal)) break;
            if (!HasRecord(run)) continue;
            var header = JsonSerializer.Deserialize<Header>(File.ReadAllBytes(Path.Combine(run, "record.json")), JsonSerializerOptions.Web);
            if (header is not { Status: "合格" or "不合格" or "エラー" }
                || header.Scenario != test.Id || header.CaseId != test.CaseId) continue;

            // コピーや中断の記録を除いて候補が見つかったら、それより古い秒のファイルは開かない。
            second ??= name[..Math.Min(Prefix.Length, name.Length)];
            if (latest == null || Nullable.Compare(header.FinishedAt, finished) > 0)
            {
                latest = run;
                finished = header.FinishedAt;
            }
        }
        return latest;
    }
}
