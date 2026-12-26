using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BizSpec.Yaml.Editing;

public static class FileRevision
{
    public const string Missing = "missing";
    private static readonly Lock WriteLock = new();

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Read(string path) => ReadVersionAndBom(path).Version;

    internal static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static bool TryReadText(string path, out string? text, out string? error)
    {
        error = null;
        try
        {
            text = ReadAllTextShared(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            text = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = null;
            error = $"ファイルを読み込めませんでした: {ex.Message}";
            return false;
        }
    }

    internal static (string? Error, bool IsConflict, string? NewVersion) Commit(
        string path, string expectedVersion, string text, Action? waitBeforeRetry = null)
    {
        lock (WriteLock)
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var (currentVersion, emitBom) = ReadVersionAndBom(path);
                if (currentVersion != expectedVersion)
                    return ("ほかの場所で仕様が変更されています。最新の内容に更新するので、確かめてからやり直してください。", true, null);

                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(temporary, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: emitBom));

                // ウイルス対策ソフトなどが置き換え先を一時的に開いていると、置き換えを拒否される。閉じるまで少し待ってやり直す。
                const int limitMilliseconds = 1000;
                var watch = Stopwatch.StartNew();
                while (true)
                {
                    if (ReadVersionAndBom(path).Version != expectedVersion)
                        return ("保存の途中で、ほかの場所から仕様が変更されました。最新の内容に更新するので、確かめてからやり直してください。", true, null);
                    try
                    {
                        File.Move(temporary, path, overwrite: true);
                        return (null, false, Hash(text));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && watch.ElapsedMilliseconds < limitMilliseconds)
                    {
                        waitBeforeRetry ??= static () => Thread.Sleep(20);
                        waitBeforeRetry();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return ($"保存できませんでした: {ex.Message}", false, null);
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
                catch
                {
                    // 一時ファイルの掃除失敗で保存結果や HTTP 応答を壊さない
                }
            }
        }
    }

    private static (string Version, bool HasBom) ReadVersionAndBom(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> prefix = stackalloc byte[3];
            var read = fs.Read(prefix);
            var hasBom = read == 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF;
            fs.Position = 0;
            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return (Hash(reader.ReadToEnd()), hasBom);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (Missing, false);
        }
    }
}
