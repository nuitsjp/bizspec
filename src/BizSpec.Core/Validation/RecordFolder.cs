using System.Text.Json;

namespace BizSpec.Core.Validation;

/// <summary>
/// 実行記録の保存先。&lt;製品のフォルダー&gt;/&lt;テストID&gt;/&lt;終了日時&gt;-&lt;実行ID&gt;/record.json に置く。
/// 終了日時は UTC で書き、名前の順を終了の順に一致させる。コピーや削除の途中のフォルダーには record.json がない。
/// </summary>
public static class RecordFolder
{
    private sealed record Header(string? CaseId, string? Status);

    public static bool HasRecord(string run) => File.Exists(Path.Combine(run, "record.json"));

    public static string Name(DateTimeOffset finished, string id) => $"{finished.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{id}";

    public static string RunId(string name)
    {
        const string prefix = "yyyyMMddTHHmmssZ-";
        return name.IndexOf("Z-", StringComparison.Ordinal) == prefix.Length - 2 ? name[prefix.Length..] : name;
    }

    /// <summary>
    /// 終了が最も新しい「合格」「不合格」「エラー」の記録のフォルダー。「中断」と、別のシナリオを対象にしていた頃の記録は除く。
    /// </summary>
    public static string? Latest(string folder, ConcreteTest test) =>
        Directory.EnumerateDirectories(folder, test.Id).SelectMany(Directory.EnumerateDirectories)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .FirstOrDefault(run => HasRecord(run) && JsonSerializer.Deserialize<Header>(File.ReadAllBytes(Path.Combine(run, "record.json")), JsonSerializerOptions.Web)
                is { Status: "合格" or "不合格" or "エラー" } header && header.CaseId == test.CaseId);
}
