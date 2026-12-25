using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BizSpec.App;

/// <summary>開いたことのあるセット。</summary>
/// <param name="Tests">起動を許可したテスト用プログラムのフルパス。</param>
internal sealed record RecentSet(string File, string Product, string Tests, DateTimeOffset OpenedAt)
{
    public string OpenedText => $"前回 {OpenedAt.LocalDateTime:yyyy-MM-dd HH:mm}";
    public string Label => $"{Product}　{File}";
}

/// <summary>
/// この PC の利用者ごとの情報。セットごとの作業フォルダー（sets）と、製品ごとの結果の保存先（products）を置く。
/// 複数のウィンドウが同時に使うので、1件ごとにファイルを分け、使うたびに読み直す。
/// </summary>
internal sealed class UserData(string root)
{
    private sealed record ProductSettings(string Results);

    /// <summary>既定の場所の代わりに使うフォルダー。別のウィンドウを起動するときに引き継ぐ。</summary>
    public string Root => root;

    public string WebView => Path.Combine(root, "WebView2");

    private string Sets => Directory.CreateDirectory(Path.Combine(root, "sets")).FullName;

    // 大文字と小文字の違いで別のセットにならないようにする。
    private string PathOf(string set) => Path.Combine(Sets, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(set.ToUpperInvariant())))[..16]);

    /// <summary>セットごとの作業フォルダー。実行中と未保存の記録、最新の結果の写しを置く。</summary>
    public string FolderOf(string set) => Directory.CreateDirectory(PathOf(set)).FullName;

    public RecentSet? Find(string set) => Read<RecentSet>(Path.Combine(PathOf(set), "set.json"));

    public RecentSet[] Recent() => [.. Directory.EnumerateDirectories(Sets).Select(folder => Read<RecentSet>(Path.Combine(folder, "set.json")))
        .OfType<RecentSet>().OrderByDescending(set => set.OpenedAt)];

    public void Remember(SpecSet set) =>
        Write(Path.Combine(FolderOf(set.File), "set.json"), new RecentSet(set.File, set.Product, set.Tests, DateTimeOffset.Now));

    public void Forget(string set) => Directory.Delete(PathOf(set), recursive: true);

    /// <summary>同じセットを二重に開かないための鍵。開いている間は持ち続ける。</summary>
    /// <returns>ほかのウィンドウが使っていれば null。</returns>
    public FileStream? Lock(string set)
    {
        try
        {
            var held = new FileStream(PathOf(set) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.DeleteOnClose);
            held.Write(Encoding.ASCII.GetBytes(Environment.ProcessId.ToString()));
            held.Flush();
            return held;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>セットを開いているプロセスの ID。閉じた直後なら null。</summary>
    public int? Owner(string set)
    {
        try
        {
            using var stream = new FileStream(PathOf(set) + ".lock", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return int.TryParse(new StreamReader(stream).ReadToEnd(), out var id) ? id : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>製品の結果の保存先。選んでいなければ、アプリの直下の Share。</summary>
    public string ResultsOf(string product) =>
        Read<ProductSettings>(SettingsOf(product))?.Results ?? Path.Combine(AppContext.BaseDirectory, "Share");

    public void ChooseResults(string product, string folder) => Write(SettingsOf(product), new ProductSettings(folder));

    /// <summary>製品名をフォルダー名とファイル名に使える形にする。</summary>
    public static string NameOf(string product) => string.Join('_', product.Split(Path.GetInvalidFileNameChars()));

    private string SettingsOf(string product) => Path.Combine(root, "products", NameOf(product) + ".json");

    private static T? Read<T>(string file) where T : class =>
        File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), JsonSerializerOptions.Web) : null;

    private static void Write<T>(string file, T content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(content, JsonSerializerOptions.Web));
    }
}
