using System.Text.Json;

namespace BizSpec.App;

/// <summary>利用者ごとの設定。結果の保存先と、実行を許可したテスト用プログラムの場所を保存する。</summary>
internal sealed class UserSettings
{
    private sealed record Content(string? Results, string[] Tests);

    private readonly string file;
    private Content content;

    public UserSettings(string? file)
    {
        this.file = file ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BizSpec", "settings.json");
        content = File.Exists(this.file)
            ? JsonSerializer.Deserialize<Content>(File.ReadAllBytes(this.file), JsonSerializerOptions.Web)!
            : new(null, []);
    }

    /// <summary>結果の保存先。選んでいなければ null。</summary>
    public string? Results
    {
        get => content.Results;
        set => Save(content with { Results = value });
    }

    public bool Allows(string tests) => content.Tests?.Contains(tests, StringComparer.OrdinalIgnoreCase) == true;

    public void Allow(string tests) => Save(content with { Tests = [.. content.Tests ?? [], tests] });

    private void Save(Content changed)
    {
        content = changed;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(content, JsonSerializerOptions.Web));
    }
}
