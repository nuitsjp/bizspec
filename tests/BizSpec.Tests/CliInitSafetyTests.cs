using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Cli;
using BizSpec.Yaml.Loading;

namespace BizSpec.Tests;

public sealed class CliInitSafetyTests
{
    [Fact]
    public void InitPreservesJsoncSettingsAndIsByteStableOnRerun()
    {
        var workspace = CreateWorkspace();
        try
        {
            Directory.CreateDirectory(Path.Combine(workspace, "my-spec"));
            Directory.CreateDirectory(Path.Combine(workspace, ".vscode"));
            var manifestPath = Path.Combine(workspace, "my-spec", "bizspec.yaml");
            File.WriteAllText(manifestPath, "schema_version: \"0.1\"\nname: \"keep\"\n", Utf8NoBom);

            var settingsPath = Path.Combine(workspace, ".vscode", "settings.json");
            File.WriteAllText(settingsPath, """
                {
                  // Keep this comment and the unrelated setting.
                  "editor.formatOnSave": true,
                  "yaml.schemas": {
                    "./.bizspec/schemas/manifest.schema.json": ["custom/**/*.yaml"],
                    "./custom.json": ["custom.yaml"],
                  },
                }
                """, Utf8NoBom);

            var first = RunInit(workspace, ["my-spec", "--schemas-dir", ".bizspec/schemas"]);

            Assert.Equal(0, first.ExitCode);
            Assert.Empty(first.Stderr);
            var updated = File.ReadAllText(settingsPath, Encoding.UTF8);
            Assert.Contains("// Keep this comment", updated, StringComparison.Ordinal);
            Assert.Contains("\"editor.formatOnSave\": true", updated, StringComparison.Ordinal);
            Assert.Contains("\"./custom.json\": [\"custom.yaml\"]", updated, StringComparison.Ordinal);
            Assert.Contains("\"./.bizspec/schemas/manifest.schema.json\": [\"custom/**/*.yaml\"]", updated, StringComparison.Ordinal);
            Assert.Contains("\"./.bizspec/schemas/actors.schema.json\"", updated, StringComparison.Ordinal);

            var parsed = JsonNode.Parse(
                updated,
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
            Assert.NotNull(parsed);
            var firstBytes = File.ReadAllBytes(settingsPath);

            var second = RunInit(workspace, ["my-spec", "--schemas-dir", ".bizspec/schemas"]);

            Assert.Equal(0, second.ExitCode);
            Assert.Empty(second.Stderr);
            Assert.Equal(firstBytes, File.ReadAllBytes(settingsPath));
            Assert.Equal("schema_version: \"0.1\"\nname: \"keep\"\n", File.ReadAllText(manifestPath, Encoding.UTF8));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void InitAddsMappingsToTopLevelOnlyEvenAfterJapaneseTextAndComments()
    {
        var workspace = CreateWorkspace();
        try
        {
            Directory.CreateDirectory(Path.Combine(workspace, ".vscode"));
            var path = Path.Combine(workspace, ".vscode", "settings.json");
            var text = """
                { "メモ": "他の設定", "nested": { "yaml.schemas": {} },
                  /* 設定を保持 */ "yaml.schemas": {"local.json": "custom.yaml" /* このまま */} }
                """;
            File.WriteAllText(path, text, Utf8NoBom);
            var result = RunInit(workspace, []);
            Assert.Equal(0, result.ExitCode);
            var settings = File.ReadAllText(path, Encoding.UTF8);
            Assert.Contains("/* 設定を保持 */", settings);
            Assert.Contains("\"local.json\": \"custom.yaml\" /* このまま */", settings);
            using var doc = JsonDocument.Parse(settings, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            Assert.Empty(doc.RootElement.GetProperty("nested").GetProperty("yaml.schemas").EnumerateObject());
            Assert.Equal("**/bizspec.yaml", doc.RootElement.GetProperty("yaml.schemas").GetProperty("./schemas/manifest.schema.json")[0].GetString());
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void InitListsEverySchemaConflictBeforeWritingAnything()
    {
        var workspace = CreateWorkspace();
        try
        {
            var schemas = Path.Combine(workspace, "schemas");
            Directory.CreateDirectory(schemas);
            var commonPath = Path.Combine(schemas, "common.schema.json");
            var manifestPath = Path.Combine(schemas, "manifest.schema.json");
            File.WriteAllText(commonPath, "different-common", Utf8NoBom);
            File.WriteAllText(manifestPath, "different-manifest", Utf8NoBom);

            var result = RunInit(workspace, []);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains(commonPath, result.Stderr, StringComparison.Ordinal);
            Assert.Contains(manifestPath, result.Stderr, StringComparison.Ordinal);
            Assert.Contains("export-schemas", result.Stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(workspace, "spec")));
            Assert.Equal("different-common", File.ReadAllText(commonPath, Encoding.UTF8));
            Assert.Equal("different-manifest", File.ReadAllText(manifestPath, Encoding.UTF8));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Theory]
    [InlineData("{\"yaml.schemas\": 1}")]
    [InlineData("{\"yaml.schemas\": null}")]
    [InlineData("{\"yaml.schemas\": {\"local\": [true]}}")]
    [InlineData("{\"yaml.schemas\": {}, \"yaml.schemas\": {}}")]
    public void InitRejectsInvalidSettingsBeforeCreatingSchemasOrModels(string invalid)
    {
        var workspace = CreateWorkspace();
        try
        {
            var settingsDirectory = Path.Combine(workspace, ".vscode");
            Directory.CreateDirectory(settingsDirectory);
            File.WriteAllText(
                Path.Combine(settingsDirectory, "settings.json"),
                invalid,
                Utf8NoBom);

            var result = RunInit(workspace, []);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("yaml.schemas", result.Stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(workspace, "schemas")));
            Assert.False(Directory.Exists(Path.Combine(workspace, "spec")));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    [Fact]
    public void InitRejectsModelWriteCollisionBeforeCreatingSchemas()
    {
        var workspace = CreateWorkspace();
        try
        {
            Directory.CreateDirectory(Path.Combine(workspace, "spec", "bizspec.yaml"));

            var result = RunInit(workspace, []);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("bizspec.yaml", result.Stderr, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(workspace, "schemas", SchemaExporter.SchemaFileNames[0])));
        }
        finally
        {
            DeleteWorkspace(workspace);
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunInit(string workspace, string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = CliApp.RunInitInWorkspace(args, workspace, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private static string CreateWorkspace()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "bizspec-init-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        return workspace;
    }

    private static void DeleteWorkspace(string workspace)
    {
        if (Directory.Exists(workspace))
            Directory.Delete(workspace, recursive: true);
    }

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
