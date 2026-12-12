using System.Text;

namespace BizSpec.Core.Loading;

/// <summary>Exports embedded JSON Schemas and editor mappings for external repositories.</summary>
public static class SchemaExporter
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static IReadOnlyList<string> SchemaFileNames { get; } =
    [
        "common.schema.json",
        "manifest.schema.json",
        "actors.schema.json",
        "objects.schema.json",
        "task.schema.json",
        "business-use-case.schema.json",
        "system.schema.json",
        "ui.schema.json",
        "screen.schema.json",
        "system-use-case.schema.json",
        "class-diagram.schema.json",
        "bpmn.schema.json",
        "bpmn-model.schema.json",
    ];

    public static IReadOnlyList<(string SchemaFile, string GlobPattern)> EditorSchemaMappings { get; } =
    [
        ("manifest.schema.json", "**/bizspec.yaml"),
        ("actors.schema.json", "**/business/actors.yaml"),
        ("objects.schema.json", "**/business/objects.yaml"),
        ("task.schema.json", "**/business/tasks/*.yaml"),
        ("business-use-case.schema.json", "**/business/use-cases/*.yaml"),
        ("system.schema.json", "**/systems/*/system.yaml"),
        ("ui.schema.json", "**/systems/*/ui/*.yaml"),
        ("screen.schema.json", "**/systems/*/ui/*/*.yaml"),
        ("system-use-case.schema.json", "**/systems/*/use-cases/*.yaml"),
        ("class-diagram.schema.json", "**/layouts/class-diagram.yaml"),
        ("bpmn.schema.json", "**/layouts/bpmn.yaml"),
        ("bpmn-model.schema.json", "**/business/bpmn/*.yaml"),
    ];

    /// <summary>既存ファイルを保持したままスキーマを配置できない箇所を列挙する。</summary>
    public static IReadOnlyList<string> FindConflicts(string outputDir) =>
        FindConflicts(Path.GetFullPath(outputDir), ReadEmbeddedSchemas(), overwriteExisting: false);

    private static IReadOnlyList<string> FindConflicts(
        string outputDir, IReadOnlyList<(string FileName, byte[] Content)> schemas, bool overwriteExisting)
    {
        if (File.Exists(outputDir)) return [outputDir];
        if (!Directory.Exists(outputDir))
            return FindBlockingFile(outputDir) is { } blocker ? [blocker] : [];

        var conflicts = new List<string>();
        foreach (var schema in schemas)
        {
            var target = Path.Combine(outputDir, schema.FileName);
            if (Directory.Exists(target) || (!overwriteExisting && File.Exists(target)
                && !File.ReadAllBytes(target).AsSpan().SequenceEqual(schema.Content)))
            {
                conflicts.Add(target);
            }
        }
        return conflicts;
    }

    /// <summary>全ファイルを事前に検査する。init での書き込みは新規作成だけに限る。</summary>
    public static IReadOnlyList<string> ExportToDirectory(string outputDir, bool overwriteExisting = true)
    {
        var fullOutputDir = Path.GetFullPath(outputDir);
        var schemas = ReadEmbeddedSchemas();
        var conflicts = FindConflicts(fullOutputDir, schemas, overwriteExisting);
        if (conflicts.Count > 0)
            throw new IOException($"スキーマの出力先が競合しています: {string.Join(", ", conflicts)}");

        Directory.CreateDirectory(fullOutputDir);
        var written = new List<string>(schemas.Count);
        foreach (var schema in schemas)
        {
            var target = Path.Combine(fullOutputDir, schema.FileName);
            if (!overwriteExisting && File.Exists(target)) continue;
            var mode = overwriteExisting ? FileMode.Create : FileMode.CreateNew;
            using var stream = new FileStream(target, mode, FileAccess.Write);
            stream.Write(schema.Content);
            written.Add(target);
        }
        return written;
    }

    private static IReadOnlyList<(string FileName, byte[] Content)> ReadEmbeddedSchemas()
    {
        var assembly = typeof(YamlSchemaValidator).Assembly;
        var resourceNames = assembly.GetManifestResourceNames();
        var schemas = new List<(string FileName, byte[] Content)>(SchemaFileNames.Count);

        foreach (var fileName in SchemaFileNames)
        {
            var suffix = "." + fileName;
            var resource = resourceNames.Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"埋め込みスキーマを読み込めません: {fileName}");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var content = reader.ReadToEnd();
            schemas.Add((fileName, Utf8NoBom.GetBytes(content)));
        }

        return schemas;
    }

    private static string? FindBlockingFile(string path)
    {
        var parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrWhiteSpace(parent))
        {
            if (File.Exists(parent)) return parent;
            if (Directory.Exists(parent)) return null;
            var next = Path.GetDirectoryName(parent);
            if (string.Equals(parent, next, StringComparison.Ordinal)) break;
            parent = next;
        }

        return null;
    }
}
