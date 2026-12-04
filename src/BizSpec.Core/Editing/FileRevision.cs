using System.Security.Cryptography;
using System.Text;

namespace BizSpec.Core.Editing;

public static class FileRevision
{
    public const string Missing = "missing";
    private static readonly Lock WriteLock = new();
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string Read(string path) => File.Exists(path) ? Hash(File.ReadAllText(path)) : Missing;

    internal static (string? Error, bool IsConflict) Commit(string path, string expectedVersion, string text)
    {
        lock (WriteLock)
        {
            if (Read(path) != expectedVersion) return ("外部でファイルが変更されています。再読み込みして変更内容を確認してください。", true);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, text, new UTF8Encoding(false));
                if (Read(path) != expectedVersion) return ("保存中にファイルが変更されました。再読み込みしてください。", true);
                File.Move(temporary, path, overwrite: true);
                return (null, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return ($"保存できませんでした: {ex.Message}", false); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
