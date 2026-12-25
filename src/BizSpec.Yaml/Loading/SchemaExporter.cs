using System.Text.Json;

namespace BizSpec.Yaml.Loading;

/// <summary>Exports embedded JSON Schemas and editor mappings for external repositories.</summary>
public static class SchemaExporter
{
    private static readonly Lazy<IReadOnlyList<(string FileName, byte[] Content)>> Embedded = new(ReadEmbeddedSchemas);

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
        "screens-layout.schema.json",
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
        ("screens-layout.schema.json", "**/layouts/screens.yaml"),
    ];

    /// <summary>既存ファイルを保持したままスキーマを配置できない箇所を列挙する。</summary>
    public static IReadOnlyList<string> FindConflicts(string outputDir) =>
        FindConflicts(Path.GetFullPath(outputDir), overwriteExisting: false, unchanged: null);

    private static IReadOnlyList<string> FindConflicts(
        string outputDir, bool overwriteExisting, HashSet<string>? unchanged)
    {
        if (File.Exists(outputDir)) return [outputDir];
        if (!Directory.Exists(outputDir))
            return FindBlockingFile(outputDir) is { } blocker ? [blocker] : [];

        var conflicts = new List<string>();
        foreach (var schema in Embedded.Value)
        {
            var target = Path.Combine(outputDir, schema.FileName);
            if (Directory.Exists(target))
            {
                conflicts.Add(target);
                continue;
            }
            var file = new FileInfo(target);
            if (!file.Exists) continue;
            var bytes = File.ReadAllBytes(target);
            if (bytes.AsSpan().SequenceEqual(schema.Content))
            {
                // 別のスキーマの差し替えでリンク先の内容が変わり得る。
                if (!overwriteExisting || (file.Attributes & FileAttributes.ReparsePoint) == 0)
                    unchanged?.Add(schema.FileName);
            }
            else if (!overwriteExisting || !IsSchema(target)) conflicts.Add(target);
        }
        return conflicts;
    }

    private static bool IsSchema(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("$schema", out var identifier)
                && identifier.ValueKind == JsonValueKind.String
                && Uri.TryCreate(identifier.GetString(), UriKind.Absolute, out var metaSchema)
                && string.Equals(metaSchema.Host, "json-schema.org", StringComparison.OrdinalIgnoreCase)
                && (root.TryGetProperty("$ref", out _) || root.TryGetProperty("$defs", out _) ||
                    root.TryGetProperty("definitions", out _) || root.TryGetProperty("type", out _));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>全ファイルを事前に検査する。init での書き込みは新規作成だけに限る。</summary>
    public static IReadOnlyList<string> ExportToDirectory(string outputDir, bool overwriteExisting = true)
    {
        var fullOutputDir = Path.GetFullPath(outputDir);
        var schemas = Embedded.Value;
        HashSet<string> unchanged = [];
        var conflicts = FindConflicts(fullOutputDir, overwriteExisting, unchanged);
        if (conflicts.Count > 0)
            throw new IOException($"スキーマの出力先が競合しています: {string.Join(", ", conflicts)}");

        Directory.CreateDirectory(fullOutputDir);
        var written = new List<string>(schemas.Count);
        foreach (var schema in schemas)
        {
            var target = Path.Combine(fullOutputDir, schema.FileName);
            if (unchanged.Contains(schema.FileName))
            {
                if (overwriteExisting) written.Add(target);
                continue;
            }
            var temporaryFile = Path.Combine(fullOutputDir, $".bizspec-{Guid.NewGuid():N}.json");
            try
            {
                using (var stream = new FileStream(temporaryFile, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(schema.Content);
                File.Move(temporaryFile, target, overwriteExisting);
            }
            finally
            {
                File.Delete(temporaryFile);
            }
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
            var content = new byte[stream.Length];
            stream.ReadExactly(content);
            schemas.Add((fileName, content));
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
