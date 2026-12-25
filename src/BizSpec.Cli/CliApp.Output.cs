using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BizSpec.Core.Models;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private static IEnumerable<string> ModelInputFiles(string root, BizSpecModel model)
    {
        foreach (var path in model.FileVersions.Keys)
            yield return Path.Combine(root, path);

        foreach (var spec in model.UserInterfaces.SelectMany(ui => ui.ScreenSpecs))
            if (!string.IsNullOrEmpty(spec.Image))
                yield return Path.Combine(root, Path.GetDirectoryName(spec.SourceFile)!, spec.Image);
    }

    private static void WriteOutputFile(string output, IEnumerable<string> inputs, Action<string> write, bool overwrite = true)
    {
        var fullOutput = Path.GetFullPath(output);
        var directories = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolvedOutput = ResolveLinks(fullOutput, directories);
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (inputs.Any(input => comparer.Equals(resolvedOutput, ResolveLinks(Path.GetFullPath(input), directories))))
            throw new ArgumentException($"出力先が入力ファイルと同じです。別の出力先を指定してください。{fullOutput}");

        var directory = Path.GetDirectoryName(fullOutput)!;
        Directory.CreateDirectory(directory);
        var temporaryFile = Path.Combine(directory, $".bizspec-{Guid.NewGuid():N}{Path.GetExtension(fullOutput)}");
        try
        {
            write(temporaryFile);
            File.Move(temporaryFile, fullOutput, overwrite);
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }

    // 画像と動画を、内容から決めた名前で index.html の隣の media に保存する。前回の書き出しだけが使っていたファイルは消す。
    private static void WriteSite(string index, Action<Func<string, byte[], string>> write)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(index)!, "media")).FullName;
        HashSet<string> used = [];
        write((type, content) =>
        {
            var name = Convert.ToHexString(SHA256.HashData(content))[..32].ToLowerInvariant() + type switch
            {
                "image/svg+xml" => ".svg",
                "image/jpeg" => ".jpg",
                _ => "." + type[(type.IndexOf('/') + 1)..],
            };
            var file = new FileInfo(Path.Combine(folder, name));
            if (used.Add(name) && !(file.Exists && file.Length == content.Length)) File.WriteAllBytes(file.FullName, content);
            return "media/" + name;
        });
        foreach (var file in Directory.EnumerateFiles(folder))
            if (SiteMedia().IsMatch(Path.GetFileName(file)) && !used.Contains(Path.GetFileName(file))) File.Delete(file);
    }

    [GeneratedRegex(@"^[0-9a-f]{32}\.[a-z]+$")]
    private static partial Regex SiteMedia();

    private static string ResolveLinks(string fullPath, Dictionary<string, string> directories)
    {
        // 同じ出力先との照合中だけ、入力ファイルに共通する親フォルダーのリンク解決結果を使う。
        var parent = Path.GetDirectoryName(fullPath);
        if (parent is null) return fullPath;
        if (!directories.TryGetValue(parent, out var directory))
        {
            directory = Path.GetPathRoot(parent)!;
            foreach (var component in parent[directory.Length..].Split(Path.DirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
                directory = ResolveLink(Path.Combine(directory, component));
            directories.Add(parent, directory);
        }
        return ResolveLink(Path.Combine(directory, Path.GetFileName(fullPath)));
    }

    private static string ResolveLink(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.LinkTarget is null ? path : info.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
    }
}
