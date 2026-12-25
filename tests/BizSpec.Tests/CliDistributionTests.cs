using System.Text;
using System.Text.Json.Nodes;
using BizSpec.Cli;
using BizSpec.Yaml.Loading;

namespace BizSpec.Tests;

public sealed class CliDistributionTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "bizspec.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("リポジトリー ルートが見つかりません。");
    }

    [Fact]
    public void VersionFlagOutputsSemanticVersion()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = CliApp.Run(["--version"], stdout, stderr);

        Assert.Equal(0, exit);
        Assert.Empty(stderr.ToString());
        Assert.Matches(@"^bizspec \d+\.\d+\.\d+", stdout.ToString().Trim());
    }

    [Fact]
    public void ExportSchemasMatchesRepositorySchemas()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "bizspec-schemas-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = CliApp.Run(["export-schemas", "-o", tempDir], stdout, stderr);

            Assert.Equal(0, exit);
            Assert.Empty(stderr.ToString());

            var repoSchemasDir = Path.Combine(FindRepoRoot(), "schemas");
            foreach (var fileName in SchemaExporter.SchemaFileNames)
            {
                var exportedPath = Path.Combine(tempDir, fileName);
                var repoPath = Path.Combine(repoSchemasDir, fileName);
                Assert.True(File.Exists(exportedPath), $"書き出し漏れ: {fileName}");
                var exported = File.ReadAllText(exportedPath, Encoding.UTF8).Replace("\r\n", "\n");
                var original = File.ReadAllText(repoPath, Encoding.UTF8).Replace("\r\n", "\n");
                Assert.Equal(original, exported);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                TemporaryFolder.Delete(tempDir);
        }
    }

    [Fact]
    public void ExportSchemasProtectsAnExistingResultsFileAndCanUpdateSchemas()
    {
        var directory = Directory.CreateTempSubdirectory("bizspec-schema-conflict-");
        try
        {
            var target = Path.Combine(directory.FullName, "common.schema.json");
            const string results = """
                {"results": []}
                """;
            File.WriteAllText(target, results);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, CliApp.Run(["export-schemas", "-o", directory.FullName], stdout, stderr));
            Assert.Equal(results, File.ReadAllText(target));
            Assert.Single(Directory.GetFiles(directory.FullName));

            File.WriteAllText(target, """
                {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","title":"previous schema"}
                """);
            Assert.Equal(0, CliApp.Run(["export-schemas", "-o", directory.FullName], stdout, stderr));
            Assert.DoesNotContain("previous schema", File.ReadAllText(target));
            File.SetLastWriteTimeUtc(target, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            var timestamp = File.GetLastWriteTimeUtc(target);
            Assert.Equal(0, CliApp.Run(["export-schemas", "-o", directory.FullName], stdout, stderr));
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(target));
        }
        finally
        {
            TemporaryFolder.Delete(directory.FullName);
        }
    }

    [Fact]
    public void ExportSchemasReplacesALinkToAnotherExportedSchema()
    {
        // Windows でシンボリックリンクを作成するには追加の権限が必要。
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("bizspec-schema-link-");
        try
        {
            SchemaExporter.ExportToDirectory(directory.FullName);
            var common = Path.Combine(directory.FullName, "common.schema.json");
            var actors = Path.Combine(directory.FullName, "actors.schema.json");
            var expected = File.ReadAllBytes(actors);
            File.Move(actors, common, overwrite: true);
            File.CreateSymbolicLink(actors, common);

            SchemaExporter.ExportToDirectory(directory.FullName);

            Assert.Null(new FileInfo(actors).LinkTarget);
            Assert.Equal(expected, File.ReadAllBytes(actors));
        }
        finally
        {
            TemporaryFolder.Delete(directory.FullName);
        }
    }

    [Fact]
    public void InitCreatesValidMinimalProjectAndPassesValidateExportAndTests()
    {
        var workspaceDir = Path.Combine(Path.GetTempPath(), "bizspec-init-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspaceDir);
        try
        {
            using var initOut = new StringWriter();
            using var initErr = new StringWriter();
            var initExit = CliApp.RunInitInWorkspace([], workspaceDir, initOut, initErr);

            Assert.Equal(0, initExit);
            Assert.Empty(initErr.ToString());

            var modelDir = Path.Combine(workspaceDir, "spec");
            var schemasDir = Path.Combine(workspaceDir, "schemas");
            var settingsPath = Path.Combine(workspaceDir, ".vscode", "settings.json");

            Assert.True(File.Exists(Path.Combine(modelDir, "bizspec.yaml")));
            Assert.True(File.Exists(Path.Combine(modelDir, "business", "actors.yaml")));
            Assert.True(File.Exists(Path.Combine(modelDir, "business", "objects.yaml")));
            Assert.Equal(SchemaExporter.SchemaFileNames.Count, Directory.GetFiles(schemasDir, "*.schema.json").Length);
            Assert.True(File.Exists(settingsPath));

            var settings = JsonNode.Parse(File.ReadAllText(settingsPath, Encoding.UTF8))!.AsObject();
            var yamlSchemas = settings["yaml.schemas"]!.AsObject();
            Assert.Equal("**/bizspec.yaml", yamlSchemas["./schemas/manifest.schema.json"]![0]!.GetValue<string>());
            Assert.Equal("**/layouts/class-diagram.yaml", yamlSchemas["./schemas/class-diagram.schema.json"]![0]!.GetValue<string>());
            Assert.Equal("**/layouts/screens.yaml", yamlSchemas["./schemas/screens-layout.schema.json"]![0]!.GetValue<string>());

            using var valOut = new StringWriter();
            using var valErr = new StringWriter();
            Assert.Equal(0, CliApp.Run(["validate", modelDir], valOut, valErr));
            Assert.Contains("構造検証合格", valOut.ToString());
            Assert.Empty(valErr.ToString());

            var htmlOut = Path.Combine(workspaceDir, "out", "spec.html");
            using var expOut = new StringWriter();
            using var expErr = new StringWriter();
            Assert.Equal(0, CliApp.Run(["export", modelDir, "-o", htmlOut], expOut, expErr));
            Assert.True(File.Exists(htmlOut));

            var csvOut = Path.Combine(workspaceDir, "out", "tests.csv");
            using var csvStdOut = new StringWriter();
            using var csvStdErr = new StringWriter();
            Assert.Equal(0, CliApp.Run(["export-tests", modelDir, "-o", csvOut], csvStdOut, csvStdErr));
            Assert.True(File.Exists(csvOut));
        }
        finally
        {
            if (Directory.Exists(workspaceDir))
                TemporaryFolder.Delete(workspaceDir);
        }
    }

    [Fact]
    public void InitPreservesExistingModelFilesAndMergesVsCodeSettings()
    {
        var workspaceDir = Path.Combine(Path.GetTempPath(), "bizspec-init-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(workspaceDir, "my-spec"));
        Directory.CreateDirectory(Path.Combine(workspaceDir, ".vscode"));
        try
        {
            var existingManifest = "schema_version: \"0.1\"\nname: \"既存プロジェクト\"\n";
            var manifestPath = Path.Combine(workspaceDir, "my-spec", "bizspec.yaml");
            File.WriteAllText(manifestPath, existingManifest, new UTF8Encoding(false));

            var settingsPath = Path.Combine(workspaceDir, ".vscode", "settings.json");
            File.WriteAllText(settingsPath, "{\n  \"editor.formatOnSave\": true,\n  \"yaml.schemas\": {\n    \"./custom.json\": [\"custom.yaml\"]\n  }\n}\n", new UTF8Encoding(false));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliApp.RunInitInWorkspace(["my-spec", "--schemas-dir", ".bizspec/schemas"], workspaceDir, stdout, stderr);

            Assert.Equal(0, exit);
            Assert.Empty(stderr.ToString());
            Assert.Equal(existingManifest, File.ReadAllText(manifestPath, Encoding.UTF8));

            var settings = JsonNode.Parse(File.ReadAllText(settingsPath, Encoding.UTF8))!.AsObject();
            Assert.True(settings["editor.formatOnSave"]!.GetValue<bool>());
            var yamlSchemas = settings["yaml.schemas"]!.AsObject();
            Assert.Equal("custom.yaml", yamlSchemas["./custom.json"]![0]!.GetValue<string>());
            Assert.Equal("**/bizspec.yaml", yamlSchemas["./.bizspec/schemas/manifest.schema.json"]![0]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(workspaceDir))
                TemporaryFolder.Delete(workspaceDir);
        }
    }
}
