using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Core.Validation;

namespace BizSpec.App;

/// <summary>
/// 終了した実行の記録を保存先（通常は共有フォルダー）にコピーし、テストごとの最新の記録を手元に写す。
/// 仕様書は手元の写しから表示するので、保存先に接続できない間も開ける。
/// </summary>
internal sealed class ResultStore
{
    private const string Stored = ".stored";
    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BizSpec", "settings.json");
    private readonly string runs;

    private sealed record Settings(string Results);

    /// <param name="folder">コマンドラインで指定した保存先。指定がなければ利用者の設定を使い、設定もなければ手元だけに保存する。</param>
    public ResultStore(string data, string? folder)
    {
        runs = Path.Combine(data, "runs");
        Latest = Path.Combine(data, "latest");
        Directory.CreateDirectory(runs);
        Directory.CreateDirectory(Latest);
        Folder = folder ?? (File.Exists(SettingsFile)
            ? JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(SettingsFile), JsonSerializerOptions.Web)!.Results
            : Path.Combine(data, "results"));
    }

    public string Folder { get; private set; }

    /// <summary>テストごとの最新の記録の写し。</summary>
    public string Latest { get; }

    public void Choose(string folder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllBytes(SettingsFile, JsonSerializer.SerializeToUtf8Bytes(new Settings(folder), JsonSerializerOptions.Web));
        Folder = folder;
    }

    /// <returns>最新の記録が変わったか。</returns>
    public bool Update(string product, IEnumerable<ConcreteTest> tests)
    {
        var folder = Path.Combine(Folder, string.Join('_', product.Split(Path.GetInvalidFileNameChars())));
        Directory.CreateDirectory(folder);
        foreach (var run in Directory.EnumerateDirectories(runs)) Save(run, folder);

        bool changed = false;
        foreach (var test in tests)
        {
            var mirror = Directory.CreateDirectory(Path.Combine(Latest, test.Id)).FullName;
            var latest = RecordFolder.Latest(folder, test);
            var target = latest == null ? null : Path.Combine(mirror, Path.GetFileName(latest));
            if (target != null && !Directory.Exists(target))
            {
                Copy(latest!, target);
                changed = true;
            }
            foreach (var old in Directory.GetDirectories(mirror).Where(d => d != target))
            {
                Directory.Delete(old, recursive: true);
                changed = true;
            }
        }
        return changed;
    }

    // アプリから実行し、まだ保存していない記録だけを対象にする。Studio やコマンドラインで試した分は共有しない。
    private static void Save(string run, string folder)
    {
        var file = Path.Combine(run, "record.json");
        if (!File.Exists(file) || File.Exists(Path.Combine(run, Stored))) return;
        var record = JsonNode.Parse(File.ReadAllBytes(file))!;
        if (record["environment"]?["app"] == null) return;
        var target = Path.Combine(folder, record["scenario"]!.GetValue<string>(),
            RecordFolder.Name(record["finishedAt"]!.GetValue<DateTimeOffset>(), record["id"]!.GetValue<string>()));
        if (!Directory.Exists(target)) Copy(run, target);
        File.WriteAllText(Path.Combine(run, Stored), target);
    }

    // 途中までコピーしたフォルダーを読まれないように、別の名前でコピーしてから名前を変える。
    private static void Copy(string source, string target)
    {
        var partial = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target));
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        Directory.CreateDirectory(partial);
        foreach (var file in Directory.EnumerateFiles(source).Where(f => Path.GetFileName(f) != Stored))
            File.Copy(file, Path.Combine(partial, Path.GetFileName(file)));
        Directory.Move(partial, target);
    }
}
