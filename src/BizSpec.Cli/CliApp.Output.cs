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
        var resolvedOutput = ResolveLinks(fullOutput);
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (inputs.Any(input => comparer.Equals(resolvedOutput, ResolveLinks(Path.GetFullPath(input)))))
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

    private static string ResolveLinks(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath)!;
        var resolved = root;
        foreach (var component in fullPath[root.Length..].Split(Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, component);
            FileSystemInfo info = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
            if (info.LinkTarget is not null)
                resolved = info.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }

        return resolved;
    }
}
