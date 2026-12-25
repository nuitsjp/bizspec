using System.Reflection;
using System.Text.Json;

namespace BizSpec.Testing;

/// <summary>
/// アプリで変えた手順のグループと実行設定。テストプロジェクトの bizspec.testing.json に保存し、リポジトリーで共有する。
/// ファイルにない項目は C# の定義どおりにする。ファイルの場所はビルド時に BizSpec.Testing.targets が
/// アセンブリに埋め込む（AssemblyMetadata "BizSpec.Testing.Settings"）。
/// </summary>
internal sealed class RunSettings
{
    private readonly string path;
    private readonly SettingsFile file;

    public RunSettings(Assembly assembly)
    {
        path = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BizSpec.Testing.Settings")?.Value
            ?? throw new InvalidOperationException("設定の保存先が分かりません。テストプロジェクトで BizSpec.Testing.targets を読み込んでください。");
        file = File.Exists(path)
            ? JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(path), Runner.Json)!
            : new SettingsFile();
    }

    /// <summary>保存済みのグループと実行設定を反映した定義。</summary>
    public ScenarioPlan<TSystem> Apply<TSystem>(ScenarioPlan<TSystem> plan) =>
        plan.WithGroups(file.Groups.GetValueOrDefault).With(file.Calls.GetValueOrDefault(plan.Id));

    /// <summary>
    /// 手順のグループの既定値。機能は C# の定義、業務は呼び出し先の機能に保存したグループ（なければ C# の定義）。
    /// </summary>
    public string?[] DefaultGroupsOf<TSystem>(ScenarioPlan<TSystem> plan) =>
        [.. plan.WithGroups(id => id == plan.Id ? null : file.Groups.GetValueOrDefault(id)).Calls.SelectMany(c => c.Feature.Steps.Select(s => s.Group))];

    /// <summary>実行設定を保存する。既定値と同じなら既定値に戻す。</summary>
    public void SaveCalls(string scenario, CallSettings[] calls, IEnumerable<CallSettings> defaults)
    {
        if (calls.SequenceEqual(defaults)) file.Calls.Remove(scenario);
        else file.Calls[scenario] = calls;
        Write();
    }

    /// <summary>手順のグループを保存する。既定値と同じなら既定値に戻す。</summary>
    public void SaveGroups(string scenario, string?[] groups, IEnumerable<string?> defaults)
    {
        if (groups.SequenceEqual(defaults)) file.Groups.Remove(scenario);
        else file.Groups[scenario] = groups;
        Write();
    }

    // すべて既定値ならファイルを消す。
    private void Write()
    {
        if (file.Groups.Count == 0 && file.Calls.Count == 0) File.Delete(path);
        else File.WriteAllText(path, JsonSerializer.Serialize(new SettingsFile { Groups = Sort(file.Groups), Calls = Sort(file.Calls) }, Runner.Json) + "\n");
    }

    private static Dictionary<string, T> Sort<T>(Dictionary<string, T> items) => new(items.OrderBy(i => i.Key, StringComparer.Ordinal));

    private sealed class SettingsFile
    {
        public Dictionary<string, string?[]> Groups { get; init; } = [];
        public Dictionary<string, CallSettings[]> Calls { get; init; } = [];
    }
}
