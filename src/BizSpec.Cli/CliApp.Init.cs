using System.Text;
using System.Text.Json;
using BizSpec.Yaml.Loading;

namespace BizSpec.Cli;

public static partial class CliApp
{
    private sealed record InitFilePlan(string Path, string Content);

    private static int RunInit(string[] args, TextWriter stdout, TextWriter stderr) =>
        RunInitInWorkspace(args, Directory.GetCurrentDirectory(), stdout, stderr);

    internal static int RunInitInWorkspace(string[] args, string workspaceDir, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec init [model-dir] [--schemas-dir <dir>] [--no-vscode]";
        if (TryHandleHelp(args, stdout, usage, "モデルの最小構成、JSON Schema、VS Code設定を作成します。"))
            return 0;

        string? modelDir = null;
        var schemasDir = "schemas";
        var configureVsCode = true;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--schemas-dir")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    stderr.WriteLine("--schemas-dir には出力ディレクトリパスが必要です。");
                    return 2;
                }
                schemasDir = args[++i];
            }
            else if (args[i].StartsWith("--schemas-dir=", StringComparison.Ordinal))
            {
                var value = args[i]["--schemas-dir=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    stderr.WriteLine("--schemas-dir には出力ディレクトリパスが必要です。");
                    return 2;
                }
                schemasDir = value;
            }
            else if (args[i] == "--no-vscode")
            {
                configureVsCode = false;
            }
            else if (!TryAcceptPositionalArg(args[i], ref modelDir, stderr))
            {
                return 2;
            }
        }

        modelDir ??= "spec";

        try
        {
            var fullWorkspaceDir = Path.GetFullPath(workspaceDir);
            var fullModelDir = Path.GetFullPath(modelDir, fullWorkspaceDir);
            var fullSchemasDir = Path.GetFullPath(schemasDir, fullWorkspaceDir);
            var projectName = Path.GetFileName(fullWorkspaceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(projectName)) projectName = "sample";

            var conflicts = new List<string>();
            var schemaConflicts = SchemaExporter.FindConflicts(fullSchemasDir);
            conflicts.AddRange(schemaConflicts);
            var modelFiles = PlanMinimalModelFiles(fullModelDir, projectName, out var skippedModelFiles, conflicts);

            string? settingsPath = null;
            string? settingsContent = null;
            if (configureVsCode)
            {
                settingsPath = Path.Combine(fullWorkspaceDir, ".vscode", "settings.json");
                settingsContent = PlanVsCodeSchemaSettings(settingsPath, fullWorkspaceDir, fullSchemasDir, conflicts);
            }

            if (conflicts.Count > 0)
            {
                stderr.WriteLine("init を安全に実行できません。書き込み前に競合または不正な設定を検出しました。");
                foreach (var conflict in conflicts.Distinct(StringComparer.Ordinal))
                    stderr.WriteLine($"競合: {conflict}");
                if (schemaConflicts.Count > 0)
                {
                    stderr.WriteLine("既存の JSON Schema を更新する場合は export-schemas を実行してください。");
                    stderr.WriteLine("別のファイルと競合している場合は --schemas-dir で出力先を変更してください。");
                }
                return 1;
            }

            var writtenSchemas = SchemaExporter.ExportToDirectory(fullSchemasDir, overwriteExisting: false);
            stdout.WriteLine($"JSON Schema を出力しました（{writtenSchemas.Count} ファイル）: {fullSchemasDir}");

            foreach (var file in modelFiles)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
                using (var stream = new FileStream(file.Path, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(Utf8NoBom.GetBytes(file.Content));
                stdout.WriteLine($"モデルファイルを作成しました: {file.Path}");
            }
            foreach (var file in skippedModelFiles)
                stdout.WriteLine($"既存ファイルを保持しました: {file}");

            if (settingsPath is not null && settingsContent is not null)
            {
                WriteOutputFile(settingsPath, [], file => File.WriteAllText(file, settingsContent, Utf8NoBom));
                stdout.WriteLine($"VS Code設定を更新しました: {settingsPath}");
            }

            stdout.WriteLine($"次のコマンドで検証できます: bizspec validate {modelDir}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException)
        {
            stderr.WriteLine($"init に失敗しました: {ex.Message}");
            return 1;
        }
    }

    private static int RunExportSchemas(string[] args, TextWriter stdout, TextWriter stderr)
    {
        const string usage = "使い方: bizspec export-schemas [-o <output-dir>]";
        if (TryHandleHelp(args, stdout, usage, "埋め込み済み JSON Schema を指定ディレクトリへ出力します。"))
            return 0;

        var outputDir = "schemas";
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "-o" or "--output")
            {
                if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    stderr.WriteLine("-o / --output には出力ディレクトリパスが必要です。");
                    return 2;
                }
                outputDir = args[++i];
            }
            else if (args[i].StartsWith("--output=", StringComparison.Ordinal))
            {
                var value = args[i]["--output=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    stderr.WriteLine("--output には出力ディレクトリパスが必要です。");
                    return 2;
                }
                outputDir = value;
            }
            else
            {
                stderr.WriteLine($"不正な引数です: {args[i]}");
                stderr.WriteLine(usage);
                return 2;
            }
        }

        try
        {
            var fullOutputDir = Path.GetFullPath(outputDir);
            var written = SchemaExporter.ExportToDirectory(fullOutputDir);
            stdout.WriteLine($"JSON Schema を出力しました（{written.Count} ファイル）: {fullOutputDir}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.WriteLine($"JSON Schema の出力に失敗しました: {ex.Message}");
            return 1;
        }
    }

    private static List<InitFilePlan> PlanMinimalModelFiles(
        string fullModelDir,
        string projectName,
        out List<string> skipped,
        List<string> conflicts)
    {
        var created = new List<InitFilePlan>();
        skipped = [];
        var escapedName = projectName.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var files = new (string RelativePath, string Content)[]
        {
            ("bizspec.yaml", $"schema_version: \"0.1\"\nname: \"{escapedName}\"\nsummary: \"\"\n"),
            (Path.Combine("business", "actors.yaml"), "actors: []\n"),
            (Path.Combine("business", "objects.yaml"), "objects: []\n"),
        };

        foreach (var (relativePath, content) in files)
        {
            var path = Path.Combine(fullModelDir, relativePath);
            if (Directory.Exists(path))
            {
                conflicts.Add(path);
            }
            else if (File.Exists(path))
            {
                skipped.Add(path);
            }
            else if (!CanCreatePath(path, out var blockingPath))
            {
                conflicts.Add(blockingPath!);
            }
            else
            {
                created.Add(new InitFilePlan(path, content));
            }
        }
        return created;
    }

    private static string? PlanVsCodeSchemaSettings(
        string settingsPath,
        string workspaceDir,
        string fullSchemasDir,
        List<string> conflicts)
    {
        if (Directory.Exists(settingsPath))
        {
            conflicts.Add(settingsPath);
            return null;
        }
        if (!CanCreatePath(settingsPath, out var blockingPath) && !File.Exists(settingsPath))
        {
            conflicts.Add(blockingPath!);
            return null;
        }

        var hasExistingSettings = File.Exists(settingsPath);
        var existingText = hasExistingSettings
            ? File.ReadAllText(settingsPath, Encoding.UTF8)
            : "{}\n";
        try
        {
            var updated = UpdateVsCodeSchemaSettingsText(existingText, workspaceDir, fullSchemasDir);
            return hasExistingSettings && string.Equals(existingText, updated, StringComparison.Ordinal)
                ? null
                : updated;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            conflicts.Add($"{settingsPath}: {ex.Message}");
            return null;
        }
    }

    private static bool CanCreatePath(string path, out string? blockingPath)
    {
        blockingPath = null;
        var parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrWhiteSpace(parent))
        {
            if (File.Exists(parent))
            {
                blockingPath = parent;
                return false;
            }
            if (Directory.Exists(parent)) return true;
            var next = Path.GetDirectoryName(parent);
            if (string.Equals(parent, next, StringComparison.Ordinal)) break;
            parent = next;
        }
        return true;
    }

    private static string UpdateVsCodeSchemaSettingsText(
        string text,
        string workspaceDir,
        string fullSchemasDir)
    {
        var bytes = Utf8NoBom.GetBytes(text);
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            AllowDuplicateProperties = false,
        });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("設定のルートは JSON オブジェクトである必要があります。");

        var hasSchemas = root.TryGetProperty("yaml.schemas", out var schemas);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (hasSchemas)
        {
            if (schemas.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("yaml.schemas は JSON オブジェクトである必要があります。");
            foreach (var entry in schemas.EnumerateObject())
            {
                var value = entry.Value;
                if (value.ValueKind != JsonValueKind.String &&
                    !(value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String)))
                    throw new InvalidOperationException($"yaml.schemas の {entry.Name} には文字列か文字列の配列を指定してください。");
                keys.Add(NormalizeKey(entry.Name));
            }
        }

        var dir = Path.GetRelativePath(workspaceDir, fullSchemasDir).Replace('\\', '/');
        var prefix = dir == "." ? "./" : dir.StartsWith("../", StringComparison.Ordinal) || dir == ".." ||
            Path.IsPathRooted(dir) ? dir.TrimEnd('/') + "/" : "./" + dir + "/";
        var missing = SchemaExporter.EditorSchemaMappings
            .Where(m => !keys.Contains(NormalizeKey(prefix + m.SchemaFile)))
            .Select(m => $"\"{JsonEncodedText.Encode(prefix + m.SchemaFile)}\": [\"{JsonEncodedText.Encode(m.GlobPattern)}\"]")
            .ToArray();
        if (missing.Length == 0) return text;

        // 先頭に追加すれば、末尾カンマやコメントを含む既存の記述に手を加えずに済む。
        // UTF-8 のバイト位置から挿入先を求める。別の設定内にある同名のキーは対象にしない。
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        reader.Read();
        if (hasSchemas)
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 ||
                    !reader.ValueTextEquals("yaml.schemas"u8)) continue;
                reader.Read();
                break;
            }
        }

        var offset = Utf8NoBom.GetCharCount(bytes.AsSpan(0, (int)reader.BytesConsumed));
        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var entries = "    " + string.Join("," + eol + "    ", missing);
        if (!hasSchemas) entries = "  \"yaml.schemas\": {" + eol + entries + eol + "  }";
        if ((hasSchemas ? schemas : root).EnumerateObject().Any()) entries += ",";
        if (text[offset] is not ('\n' or '\r')) entries += eol + (hasSchemas ? "  " : "");
        return text.Insert(offset, eol + entries);

        static string NormalizeKey(string key)
        {
            key = key.Replace('\\', '/');
            return key.StartsWith("./", StringComparison.Ordinal) ? key[2..] : key;
        }
    }
}
