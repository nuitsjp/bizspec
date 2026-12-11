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
    ];

    public static IReadOnlyList<string> ExportToDirectory(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var assembly = typeof(YamlSchemaValidator).Assembly;
        var resourceNames = assembly.GetManifestResourceNames();
        var written = new List<string>(SchemaFileNames.Count);

        foreach (var fileName in SchemaFileNames)
        {
            var suffix = "." + fileName;
            var resource = resourceNames.Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"埋め込みスキーマを読み込めませんでした: {fileName}");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var content = reader.ReadToEnd();
            var targetPath = Path.Combine(outputDir, fileName);
            File.WriteAllText(targetPath, content, Utf8NoBom);
            written.Add(targetPath);
        }

        return written;
    }
}
