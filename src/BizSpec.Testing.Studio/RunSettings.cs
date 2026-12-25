using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BizSpec.Testing;

/// <summary>
/// Studio で変えた分類、手順のグループ、実行設定。テストプロジェクトの bizspec.testing.json に保存し、リポジトリーで共有する。
/// ファイルにない項目は C# の定義（分類名は TestHost.Run に渡した levels）どおりにする。ファイルの場所はビルド時に
/// BizSpec.Testing.Studio.targets がアセンブリに埋め込む（AssemblyMetadata "BizSpec.Testing.Settings"）。
/// </summary>
internal sealed class RunSettings
{
    private readonly string path;
    private readonly SettingsFile file;

    public RunSettings(Assembly assembly, string[] levels)
    {
        DefaultLevels = levels;
        path = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BizSpec.Testing.Settings")?.Value
            ?? throw new InvalidOperationException("設定の保存先が分かりません。テストプロジェクトで BizSpec.Testing.Studio.targets を読み込んでください。");
        file = File.Exists(path)
            ? JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(path), Options)!
            : new SettingsFile();
    }

    /// <summary>C# で定義した分類名。</summary>
    public string[] DefaultLevels { get; }

    /// <summary>分類名。階層の順に並ぶ。</summary>
    public string[] Levels => file.Layout?.Levels ?? DefaultLevels;

    /// <summary>シナリオの分類を、分類名と同じ数に揃えた値。空欄の階層は ""。</summary>
    public string[] PathOf<TSystem>(ScenarioPlan<TSystem> plan) =>
        file.Layout?.Paths.GetValueOrDefault(plan.Id) ?? Align(plan.Path, Levels.Length, plan.Id);

    /// <summary>C# で定義した分類を、C# で定義した分類名と同じ数に揃えた値。</summary>
    public string[] DefaultPathOf<TSystem>(ScenarioPlan<TSystem> plan) => Align(plan.Path, DefaultLevels.Length, plan.Id);

    /// <summary>保存済みの分類、グループ、実行設定を反映した定義。</summary>
    public ScenarioPlan<TSystem> Apply<TSystem>(ScenarioPlan<TSystem> plan) => plan
        .WithLayout(
            id => file.Layout?.Paths.GetValueOrDefault(id) is { } p ? [.. p.Where(v => v != "")] : null,
            id => file.Groups.GetValueOrDefault(id))
        .With(file.Calls.GetValueOrDefault(plan.Id));

    /// <summary>
    /// 手順のグループの既定値。機能は C# の定義、業務は呼び出し先の機能に保存したグループ（なければ C# の定義）。
    /// </summary>
    public string?[] DefaultGroupsOf<TSystem>(ScenarioPlan<TSystem> plan) =>
        [.. plan.WithLayout(_ => null, id => id == plan.Id ? null : file.Groups.GetValueOrDefault(id))
            .Calls.SelectMany(c => c.Feature.Steps.Select(s => s.Group))];

    /// <summary>実行設定を保存する。null または既定値と同じなら既定値に戻す。</summary>
    public void SaveCalls(string scenario, CallSettings[]? calls, IEnumerable<CallSettings> defaults)
    {
        if (calls == null || calls.SequenceEqual(defaults)) file.Calls.Remove(scenario);
        else file.Calls[scenario] = calls;
        Write();
    }

    /// <summary>手順のグループを保存する。null または既定値と同じなら既定値に戻す。</summary>
    public void SaveGroups(string scenario, string?[]? groups, IEnumerable<string?> defaults)
    {
        if (groups == null || groups.SequenceEqual(defaults)) file.Groups.Remove(scenario);
        else file.Groups[scenario] = groups;
        Write();
    }

    /// <summary>分類名とすべてのシナリオの分類を保存する。null または既定値と同じなら既定値に戻す。</summary>
    public void SaveLayout(Layout? layout, Layout defaults)
    {
        bool same = layout == null || layout.Levels.SequenceEqual(defaults.Levels)
            && defaults.Paths.All(d => layout.Paths.GetValueOrDefault(d.Key) is { } p && p.SequenceEqual(d.Value));
        file.Layout = same ? null : layout;
        Write();
    }

    // すべて既定値ならファイルを消す。
    private void Write()
    {
        if (file.Layout == null && file.Groups.Count == 0 && file.Calls.Count == 0)
        {
            File.Delete(path);
            return;
        }
        var sorted = new SettingsFile
        {
            Layout = file.Layout == null ? null : file.Layout with { Paths = Sort(file.Layout.Paths) },
            Groups = Sort(file.Groups),
            Calls = Sort(file.Calls)
        };
        File.WriteAllText(path, JsonSerializer.Serialize(sorted, Options) + "\n");
    }

    private static Dictionary<string, T> Sort<T>(Dictionary<string, T> items) => new(items.OrderBy(i => i.Key, StringComparer.Ordinal));

    private static string[] Align(string[] values, int count, string id) => values.Length <= count
        ? [.. values, .. Enumerable.Repeat("", count - values.Length)]
        : throw new InvalidOperationException($"{id} の分類は {values.Length} 階層ですが、分類名は {count} 階層です。");

    private static readonly JsonSerializerOptions Options = new(Runner.Json)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal sealed record Layout(string[] Levels, Dictionary<string, string[]> Paths);

    private sealed class SettingsFile
    {
        public Layout? Layout { get; set; }
        public Dictionary<string, string?[]> Groups { get; init; } = [];
        public Dictionary<string, CallSettings[]> Calls { get; init; } = [];
    }
}
