using System.Diagnostics;

namespace BizSpec.Tests;

internal static class TemporaryFolder
{
    /// <summary>テストの一時フォルダーを削除する。ウイルス対策ソフトなどが中のファイルを一時的に開いていれば、閉じるまで待つ。</summary>
    public static void Delete(string path)
    {
        var watch = Stopwatch.StartNew();
        while (Directory.Exists(path))
        {
            try { Directory.Delete(path, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && watch.Elapsed.TotalSeconds < 5) { Thread.Sleep(20); }
        }
    }
}
