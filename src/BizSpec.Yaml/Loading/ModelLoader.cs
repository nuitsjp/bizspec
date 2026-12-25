using System.Text.Json;
using BizSpec.Bpmn;
using BizSpec.Yaml.Editing;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Yaml.Loading;

internal sealed record PendingYaml(string File, string Text, YamlDocument Document);
internal sealed record ValidatedYaml(string Version, ReadOnlyMemory<byte> Json);

public sealed class ModelLoader
{
    internal PendingYaml? Edit { get; init; }
    internal Dictionary<string, ValidatedYaml>? Cache { get; init; }

    public (BizSpecModel? Model, List<Diagnostic> Diagnostics) Load(
        string rootDir,
        bool rethrowIoErrors = false,
        bool loadImages = true) =>
        new LoadContext(Edit, rethrowIoErrors, loadImages, Cache).LoadCore(rootDir);

    internal static (ClassDiagramLayout? Layout, List<Diagnostic> Diagnostics) ParseClassDiagramLayout(
        string text,
        DiagnosticSeverity errorSeverity = DiagnosticSeverity.Warning)
    {
        var (json, diagnostics) = YamlSchemaValidator.ValidateAndParse("layouts/class-diagram.yaml", text, errorSeverity);
        return (json is null ? null : JsonSerializer.Deserialize<ClassDiagramLayout>(json.Value.Span, YamlSchemaValidator.ModelJsonOptions),
            [.. diagnostics]);
    }

    private sealed class LoadContext(PendingYaml? edit, bool rethrowIoErrors, bool loadImages, Dictionary<string, ValidatedYaml>? cache)
    {
        private readonly Dictionary<string, string> _fileVersions = new(StringComparer.Ordinal);

        public (BizSpecModel? Model, List<Diagnostic> Diagnostics) LoadCore(string rootDir)
        {
            try { return ReadModel(rootDir); }
            finally
            {
                if (cache is not null)
                    foreach (var path in cache.Keys)
                        if (!_fileVersions.ContainsKey(path)) cache.Remove(path);
            }
        }

        private (BizSpecModel? Model, List<Diagnostic> Diagnostics) ReadModel(string rootDir)
        {
            var diagnostics = new List<Diagnostic>();
            var fullRoot = Path.GetFullPath(rootDir);

            if (!Directory.Exists(fullRoot))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, rootDir, "", "指定されたモデルディレクトリーが存在しません。"));
                return (null, diagnostics);
            }

            var manifestPath = ResolveModelFile(fullRoot, "bizspec.yaml", diagnostics, out var manifestAlternative);
            if (manifestPath is null && !HasOverride("bizspec.yaml") && !manifestAlternative)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "bizspec.yaml", "", "ルートマニフェスト bizspec.yaml が見つかりません。"));
                return (null, diagnostics);
            }

            var manifest = manifestPath is not null || HasOverride("bizspec.yaml")
                ? DeserializeFile<Manifest>("bizspec.yaml", manifestPath ?? Path.Combine(fullRoot, "bizspec.yaml"), diagnostics)
                : null;
            if (manifest is not null)
            {
                manifest.SourceFile = "bizspec.yaml";
            }

            var actorsPath = ResolveModelFile(fullRoot, "business/actors.yaml", diagnostics, out var actorsAlternative);
            var actors = new List<Actor>();
            if (actorsPath is null && !HasOverride("business/actors.yaml") && !actorsAlternative)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "business/actors.yaml", "", "business/actors.yaml が見つかりません。"));
            }
            else if (actorsPath is not null || HasOverride("business/actors.yaml"))
            {
                var file = DeserializeFile<ActorsFile>("business/actors.yaml", actorsPath ?? Path.Combine(fullRoot, "business", "actors.yaml"), diagnostics);
                if (file is not null)
                {
                    foreach (var a in file.Actors)
                    {
                        a.SourceFile = "business/actors.yaml";
                        actors.Add(a);
                    }
                }
            }

            var objectsPath = ResolveModelFile(fullRoot, "business/objects.yaml", diagnostics, out var objectsAlternative);
            var objects = new List<BusinessObject>();
            if (objectsPath is null && !HasOverride("business/objects.yaml") && !objectsAlternative)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "business/objects.yaml", "", "business/objects.yaml が見つかりません。"));
            }
            else if (objectsPath is not null || HasOverride("business/objects.yaml"))
            {
                var file = DeserializeFile<ObjectsFile>("business/objects.yaml", objectsPath ?? Path.Combine(fullRoot, "business", "objects.yaml"), diagnostics);
                if (file is not null)
                {
                    foreach (var o in file.Objects)
                    {
                        o.SourceFile = "business/objects.yaml";
                        objects.Add(o);
                    }
                }
            }

            var tasks = LoadEntities<BusinessTask>(
                fullRoot,
                Path.Combine(fullRoot, "business", "tasks"),
                t => t.Id,
                (t, rel) => t.SourceFile = rel,
                diagnostics);

            var bucs = LoadEntities<BusinessUseCase>(
                fullRoot,
                Path.Combine(fullRoot, "business", "use-cases"),
                b => b.Id,
                (b, rel) => b.SourceFile = rel,
                diagnostics);

            var bpmnModels = LoadEntities<BpmnModel>(
                fullRoot,
                Path.Combine(fullRoot, "business", "bpmn"),
                b => b.Id,
                static (_, _) => { },
                diagnostics);

            var systems = LoadSystems(fullRoot, diagnostics);

            ClassDiagramLayout? classLayout = null;
            var classLayoutPath = ResolveModelFile(fullRoot, "layouts/class-diagram.yaml", diagnostics, out _);
            if (classLayoutPath is not null || HasOverride("layouts/class-diagram.yaml"))
            {
                // レイアウトは論理モデル SSOT から分離された任意のビュー設定のため、
                // 読み込み失敗時は警告に留め、論理モデルの検証・HTML 出力を阻害しない。
                classLayout = DeserializeFile<ClassDiagramLayout>(
                    "layouts/class-diagram.yaml",
                    classLayoutPath ?? Path.Combine(fullRoot, "layouts", "class-diagram.yaml"),
                    diagnostics,
                    DiagnosticSeverity.Warning);
            }

            BpmnLayout? bpmnLayout = null;
            var bpmnLayoutPath = ResolveModelFile(fullRoot, "layouts/bpmn.yaml", diagnostics, out _);
            if (bpmnLayoutPath is not null || HasOverride("layouts/bpmn.yaml"))
            {
                bpmnLayout = DeserializeFile<BpmnLayout>(
                    "layouts/bpmn.yaml",
                    bpmnLayoutPath ?? Path.Combine(fullRoot, "layouts", "bpmn.yaml"),
                    diagnostics,
                    DiagnosticSeverity.Warning);
            }

            const string screenLayoutFile = "layouts/screens.yaml";
            var screenLayoutPath = ResolveModelFile(fullRoot, screenLayoutFile, diagnostics, out _);
            var screenLayout = screenLayoutPath is not null || HasOverride(screenLayoutFile)
                ? DeserializeFile<ScreenLayout>(screenLayoutFile, screenLayoutPath ?? Path.Combine(fullRoot, screenLayoutFile), diagnostics)
                : null;

            ReportMisplacedFiles(fullRoot, diagnostics);
            if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || manifest is null)
            {
                return (null, diagnostics);
            }

            var model = new BizSpecModel
            {
                Manifest = manifest,
                Actors = actors,
                Objects = objects,
                Tasks = tasks,
                BusinessUseCases = bucs,
                Systems = systems,
                BpmnModels = bpmnModels,
                ClassDiagramLayout = classLayout,
                BpmnLayout = bpmnLayout,
                ScreenLayout = screenLayout,
                FileVersions = _fileVersions,
            };
            return (model, diagnostics);
        }

        private bool HasOverride(string relativePosixPath) =>
            edit is not null && string.Equals(edit.File, relativePosixPath, StringComparison.OrdinalIgnoreCase);

        private void ReportMisplacedFiles(string root, List<Diagnostic> diagnostics)
        {
            var reported = diagnostics.Select(d => d.FilePath).ToHashSet(StringComparer.Ordinal);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
            };
            foreach (var folder in new[] { "business", "systems", "layouts" })
            {
                var dir = Path.Combine(root, folder);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", options)
                    .Where(IsYamlModelFileName).Select(path => ToRelativePosix(root, path)).Order(StringComparer.Ordinal))
                {
                    if (_fileVersions.ContainsKey(file) || reported.Contains(file)) continue;
                    diagnostics.Add(new(DiagnosticSeverity.Error, file, "",
                        "モデルの配置規則に合わないため読み込めません。ファイル名とディレクトリーの階層を確認してください。"));
                }
            }
        }

        private List<SystemDefinition> LoadSystems(string fullRoot, List<Diagnostic> diagnostics)
        {
            var results = new List<SystemDefinition>();
            var systemsDir = Path.Combine(fullRoot, "systems");
            if (!Directory.Exists(systemsDir)) return results;

            var dirs = Directory.GetDirectories(systemsDir, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal);

            foreach (var sysDir in dirs)
            {
                var dirName = Path.GetFileName(sysDir);
                var expectedSysManifestPath = Path.Combine(sysDir, "system.yaml");
                var relManifest = ToRelativePosix(fullRoot, expectedSysManifestPath);
                var sysManifestPath = ResolveModelFile(fullRoot, relManifest, diagnostics, out var manifestAlternative);

                SystemDefinition? sys = null;
                if (sysManifestPath is null && !HasOverride(relManifest) && !manifestAlternative)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Error,
                        relManifest,
                        "",
                        $"システム定義ファイル systems/{dirName}/system.yaml が見つかりません。"));
                }
                else if (sysManifestPath is not null || HasOverride(relManifest))
                {
                    sys = DeserializeFile<SystemDefinition>(relManifest, sysManifestPath ?? expectedSysManifestPath, diagnostics);
                    if (sys is not null)
                    {
                        sys.SourceFile = relManifest;
                        if (!string.IsNullOrEmpty(sys.Id) && !string.Equals(sys.Id, dirName, StringComparison.Ordinal))
                        {
                            diagnostics.Add(new Diagnostic(
                                DiagnosticSeverity.Error,
                                relManifest,
                                "id",
                                $"id '{sys.Id}' がディレクトリー名 '{dirName}' と一致していません。"));
                        }
                    }
                }

                var sysId = sys is not null && !string.IsNullOrEmpty(sys.Id) ? sys.Id : dirName;
                var uiDir = Path.Combine(sysDir, "ui");
                var uis = LoadEntities<UserInterface>(
                    fullRoot,
                    uiDir,
                    u => u.Id,
                    (u, rel) =>
                    {
                        u.SystemId = sysId;
                        u.SourceFile = rel;
                    },
                    diagnostics,
                    out var uiYamlFileNames);

                LoadScreenSpecs(fullRoot, uiDir, uis, uiYamlFileNames, diagnostics);

                var sucs = LoadEntities<SystemUseCase>(
                    fullRoot,
                    Path.Combine(sysDir, "use-cases"),
                    s => s.Id,
                    (s, rel) =>
                    {
                        s.SystemId = sysId;
                        s.SourceFile = rel;
                    },
                    diagnostics);

                if (sys is not null)
                {
                    sys.UserInterfaces = uis;
                    sys.SystemUseCases = sucs;
                    results.Add(sys);
                }
            }

            return results;
        }

        private void LoadScreenSpecs(
            string fullRoot,
            string uiDir,
            List<UserInterface> uis,
            HashSet<string>? uiYamlFileNames,
            List<Diagnostic> diagnostics)
        {
            if (!Directory.Exists(uiDir)) return;
            var uisById = uis.ToLookup(u => u.Id, StringComparer.Ordinal);
            foreach (var specDir in Directory.GetDirectories(uiDir, "*", SearchOption.TopDirectoryOnly)
                         .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal))
            {
                var specs = LoadEntities<ScreenSpec>(fullRoot, specDir, s => s.Id, (s, rel) => s.SourceFile = rel, diagnostics);
                var uiId = Path.GetFileName(specDir);
                if (uisById[uiId].FirstOrDefault() is not { } owner)
                {
                    if (specs.Count == 0) continue;
                    // ユーザーインターフェースのファイルはあるがスキーマ違反で読めなかったときは、そのエラーだけを示す。
                    // 大文字と小文字を区別しないファイルシステムでも名前の違いを見逃さないよう、実際のファイル名と比べる
                    var uiFileExists = uiYamlFileNames is not null && uiYamlFileNames.Contains(uiId + ".yaml");
                    if (!uiFileExists)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Error,
                            ToRelativePosix(fullRoot, specDir),
                            "",
                            $"画面仕様のディレクトリー '{uiId}' に対応するユーザーインターフェース '{uiId}.yaml' がありません。"));
                    }
                    continue;
                }
                foreach (var spec in specs)
                {
                    LoadScreenImage(specDir, spec, diagnostics);
                }
                owner.ScreenSpecs = specs;
            }
        }

        private void LoadScreenImage(string specDir, ScreenSpec spec, List<Diagnostic> diagnostics)
        {
            if (string.IsNullOrEmpty(spec.Image)) return;
            var path = Path.Combine(specDir, spec.Image);
            var mediaType = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                _ => "image/svg+xml",
            };
            try
            {
                if (loadImages)
                {
                    spec.ImageData = new ScreenImage(mediaType, File.ReadAllBytes(path));
                }
                else
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    spec.SourceFile,
                    "image",
                    $"画面イメージ '{spec.Image}' が見つかりません。"));
            }
            catch (IOException) when (rethrowIoErrors)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Error,
                    spec.SourceFile,
                    "image",
                    $"画面イメージ '{spec.Image}' を読み込めません: {ex.Message}"));
            }
        }

        private List<T> LoadEntities<T>(
            string fullRoot,
            string dirPath,
            Func<T, string> getId,
            Action<T, string> validateAndTag,
            List<Diagnostic> diagnostics) where T : class =>
            LoadEntities(fullRoot, dirPath, getId, validateAndTag, diagnostics, out _);

        private List<T> LoadEntities<T>(
            string fullRoot,
            string dirPath,
            Func<T, string> getId,
            Action<T, string> validateAndTag,
            List<Diagnostic> diagnostics,
            out HashSet<string>? yamlFileNames) where T : class
        {
            var results = new List<T>();
            if (!Directory.Exists(dirPath))
            {
                yamlFileNames = null;
                return results;
            }

            var files = Directory.GetFiles(dirPath, "*", SearchOption.TopDirectoryOnly)
                .Where(path =>
                {
                    var fileName = Path.GetFileName(path);
                    if (IsCanonicalYamlFileName(fileName)) return true;
                    if (IsYamlModelFileName(fileName))
                    {
                        ReportWrongYamlExtension(fullRoot, path, diagnostics);
                    }
                    return false;
                })
                .ToArray();
            Array.Sort(files, (a, b) => StringComparer.Ordinal.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            yamlFileNames = new HashSet<string>(files.Length, StringComparer.Ordinal);

            foreach (var filePath in files)
            {
                var fileName = Path.GetFileName(filePath);
                yamlFileNames.Add(fileName);
                var rel = ToRelativePosix(fullRoot, filePath);
                var entity = DeserializeFile<T>(rel, filePath, diagnostics);
                if (entity is null) continue;

                validateAndTag(entity, rel);
                var id = getId(entity);
                var stem = Path.GetFileNameWithoutExtension(filePath);
                if (!string.IsNullOrEmpty(id) && !string.Equals(id, stem, StringComparison.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Error,
                        rel,
                        "id",
                        $"id '{id}' がファイル名 '{stem}' と一致していません。"));
                }
                results.Add(entity);
            }

            return results;
        }

        private T? DeserializeFile<T>(
            string rel,
            string filePath,
            List<Diagnostic> diagnostics,
            DiagnosticSeverity errorSeverity = DiagnosticSeverity.Error) where T : class
        {
            try
            {
                var pending = HasOverride(rel) ? edit : null;
                var text = pending?.Text ?? FileRevision.ReadAllTextShared(filePath);
                var version = _fileVersions[rel] = FileRevision.Hash(text);
                // 毎回ファイルを読み、同じパスで内容も一致したときだけ、スキーマ検証済みの JSON を使う。
                // 画面仕様や画像を後から設定するので、モデルのインスタンスは読み込みごとに作る。
                if (cache != null && cache.TryGetValue(rel, out var previous) && previous.Version == version)
                    return JsonSerializer.Deserialize<T>(previous.Json.Span, YamlSchemaValidator.ModelJsonOptions);
                var (json, schemaDiagnostics) = YamlSchemaValidator.ValidateAndParse(rel, text, errorSeverity, pending?.Document);
                if (json is null)
                {
                    diagnostics.AddRange(schemaDiagnostics);
                    cache?.Remove(rel);
                    return null;
                }
                var entity = JsonSerializer.Deserialize<T>(json.Value.Span, YamlSchemaValidator.ModelJsonOptions);
                if (cache != null) cache[rel] = new(version, json.Value);
                return entity;
            }
            catch (IOException) when (rethrowIoErrors)
            {
                throw;
            }
            catch (Exception ex)
            {
                diagnostics.Add(new Diagnostic(errorSeverity, rel, "", $"読み込みエラー: {ex.Message}"));
                return null;
            }
        }

        private static string? ResolveModelFile(
            string fullRoot,
            string relativePath,
            List<Diagnostic> diagnostics,
            out bool alternativeFound)
        {
            alternativeFound = false;
            var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
            var expectedName = Path.GetFileName(normalized);
            var parent = Path.Combine(fullRoot, Path.GetDirectoryName(normalized) ?? string.Empty);
            if (!Directory.Exists(parent)) return null;

            var expectedStem = Path.GetFileNameWithoutExtension(expectedName);
            string? exactFile = null;
            foreach (var file in Directory.EnumerateFiles(parent))
            {
                var fileName = Path.GetFileName(file);
                if (fileName == expectedName)
                {
                    exactFile = file;
                    continue;
                }
                if (!IsYamlModelFileName(fileName)
                    || !string.Equals(Path.GetFileNameWithoutExtension(fileName), expectedStem, StringComparison.OrdinalIgnoreCase))
                    continue;

                alternativeFound = true;
                if (IsCanonicalYamlFileName(fileName))
                    diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, ToRelativePosix(fullRoot, file), "",
                        $"ファイル名の大文字と小文字を '{expectedName}' に合わせてください。"));
                else
                    ReportWrongYamlExtension(fullRoot, file, diagnostics);
            }
            return exactFile;
        }

        private static bool IsCanonicalYamlFileName(string fileName) =>
            fileName.Length > ".yaml".Length
            && fileName.EndsWith(".yaml", StringComparison.Ordinal);

        private static bool IsYamlModelFileName(string fileName) =>
            fileName.Length > ".yml".Length
            && (fileName.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".yml", StringComparison.OrdinalIgnoreCase));

        private static void ReportWrongYamlExtension(string fullRoot, string path, List<Diagnostic> diagnostics)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                ToRelativePosix(fullRoot, path),
                "",
                "モデルファイルの拡張子は小文字の '.yaml' にしてください。"));
        }

        private static string ToRelativePosix(string root, string path) =>
            Path.GetRelativePath(root, path).Replace('\\', '/');
    }
}
