using System.Text.Json;
using BizSpec.Core.Editing;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Core.Loading;

public sealed class ModelLoader
{
    public (BizSpecModel? Model, List<Diagnostic> Diagnostics) Load(
        string rootDir,
        IReadOnlyDictionary<string, string>? overrides = null,
        bool rethrowIoErrors = false,
        bool loadImages = true) =>
        new LoadContext(overrides, rethrowIoErrors, loadImages).LoadCore(rootDir);

    internal static (ClassDiagramLayout? Layout, List<Diagnostic> Diagnostics) ParseClassDiagramLayout(
        string text,
        DiagnosticSeverity errorSeverity = DiagnosticSeverity.Warning)
    {
        var diagnostics = new List<Diagnostic>();
        var (doc, schemaDiags) = YamlSchemaValidator.ValidateAndParse("layouts/class-diagram.yaml", text, errorSeverity);
        diagnostics.AddRange(schemaDiags);
        if (doc is null) return (null, diagnostics);
        using (doc)
        {
            return (JsonSerializer.Deserialize<ClassDiagramLayout>(doc.RootElement, YamlSchemaValidator.ModelJsonOptions), diagnostics);
        }
    }

    private sealed class LoadContext
    {
        private readonly Dictionary<string, string>? _overrides;
        private readonly bool _rethrowIoErrors;
        private readonly bool _loadImages;
        private readonly Dictionary<string, string> _fileVersions = new(StringComparer.Ordinal);

        public LoadContext(IReadOnlyDictionary<string, string>? overrides, bool rethrowIoErrors, bool loadImages)
        {
            if (overrides is not null)
            {
                _overrides = new Dictionary<string, string>(overrides.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in overrides)
                {
                    _overrides[key.Replace('\\', '/')] = value;
                }
            }
            _rethrowIoErrors = rethrowIoErrors;
            _loadImages = loadImages;
        }

        public (BizSpecModel? Model, List<Diagnostic> Diagnostics) LoadCore(string rootDir)
        {
            var diagnostics = new List<Diagnostic>();
            var fullRoot = Path.GetFullPath(rootDir);

            if (!Directory.Exists(fullRoot))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, rootDir, "", "指定されたモデルディレクトリーが存在しません。"));
                return (null, diagnostics);
            }

            var manifestPath = Path.Combine(fullRoot, "bizspec.yaml");
            if (!File.Exists(manifestPath) && !HasOverride("bizspec.yaml"))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "bizspec.yaml", "", "ルートマニフェスト bizspec.yaml が見つかりません。"));
                return (null, diagnostics);
            }

            var manifest = DeserializeFile<Manifest>("bizspec.yaml", manifestPath, diagnostics);
            if (manifest is not null)
            {
                manifest.SourceFile = "bizspec.yaml";
            }

            var actorsPath = Path.Combine(fullRoot, "business", "actors.yaml");
            var actors = new List<Actor>();
            if (!File.Exists(actorsPath) && !HasOverride("business/actors.yaml"))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "business/actors.yaml", "", "business/actors.yaml が見つかりません。"));
            }
            else
            {
                var file = DeserializeFile<ActorsFile>("business/actors.yaml", actorsPath, diagnostics);
                if (file is not null)
                {
                    foreach (var a in file.Actors)
                    {
                        a.SourceFile = "business/actors.yaml";
                        actors.Add(a);
                    }
                }
            }

            var objectsPath = Path.Combine(fullRoot, "business", "objects.yaml");
            var objects = new List<BusinessObject>();
            if (!File.Exists(objectsPath) && !HasOverride("business/objects.yaml"))
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "business/objects.yaml", "", "business/objects.yaml が見つかりません。"));
            }
            else
            {
                var file = DeserializeFile<ObjectsFile>("business/objects.yaml", objectsPath, diagnostics);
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

            var systems = LoadSystems(fullRoot, diagnostics);

            ClassDiagramLayout? classLayout = null;
            var classLayoutPath = Path.Combine(fullRoot, "layouts", "class-diagram.yaml");
            if (File.Exists(classLayoutPath) || HasOverride("layouts/class-diagram.yaml"))
            {
                // レイアウトは論理モデル SSOT から分離された任意のビュー設定のため、
                // 読み込み失敗時は警告に留め、論理モデルの検証・HTML 出力を阻害しない。
                classLayout = DeserializeFile<ClassDiagramLayout>("layouts/class-diagram.yaml", classLayoutPath, diagnostics, DiagnosticSeverity.Warning);
            }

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
                ClassDiagramLayout = classLayout,
                FileVersions = _fileVersions,
            };
            return (model, diagnostics);
        }

        private bool HasOverride(string relativePosixPath) =>
            _overrides is not null && _overrides.ContainsKey(relativePosixPath);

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
                var sysManifestPath = Path.Combine(sysDir, "system.yaml");
                var relManifest = ToRelativePosix(fullRoot, sysManifestPath);

                SystemDefinition? sys = null;
                if (!File.Exists(sysManifestPath) && !HasOverride(relManifest))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Error,
                        relManifest,
                        "",
                        $"システム定義ファイル systems/{dirName}/system.yaml が見つかりません。"));
                }
                else
                {
                    sys = DeserializeFile<SystemDefinition>(relManifest, sysManifestPath, diagnostics);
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
            var uisById = uis.ToFirstById(u => u.Id);
            foreach (var specDir in Directory.GetDirectories(uiDir, "*", SearchOption.TopDirectoryOnly)
                         .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal))
            {
                var specs = LoadEntities<ScreenSpec>(fullRoot, specDir, s => s.Id, (s, rel) => s.SourceFile = rel, diagnostics);
                var uiId = Path.GetFileName(specDir);
                if (!uisById.TryGetValue(uiId, out var owner))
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
                if (_loadImages)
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
            catch (IOException) when (_rethrowIoErrors)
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

            var files = Directory.GetFiles(dirPath, "*.yaml", SearchOption.TopDirectoryOnly);
            Array.Sort(files, (a, b) => StringComparer.Ordinal.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            yamlFileNames = new HashSet<string>(files.Length, StringComparer.Ordinal);

            foreach (var filePath in files)
            {
                var fileName = Path.GetFileName(filePath);
                yamlFileNames.Add(fileName);
                var rel = ToRelativePosix(fullRoot, filePath);
                if (!fileName.EndsWith(".yaml", StringComparison.Ordinal))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Error,
                        rel,
                        "",
                        "モデルファイルの拡張子は小文字の '.yaml' にしてください。"));
                    continue;
                }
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
                var text = _overrides?.GetValueOrDefault(rel) ?? FileRevision.ReadAllTextShared(filePath);
                _fileVersions[rel] = FileRevision.Hash(text);
                var (doc, schemaDiagnostics) = YamlSchemaValidator.ValidateAndParse(rel, text, errorSeverity);
                diagnostics.AddRange(schemaDiagnostics);
                if (doc is null) return null;
                using (doc)
                {
                    return JsonSerializer.Deserialize<T>(doc.RootElement, YamlSchemaValidator.ModelJsonOptions);
                }
            }
            catch (IOException) when (_rethrowIoErrors)
            {
                throw;
            }
            catch (Exception ex)
            {
                diagnostics.Add(new Diagnostic(errorSeverity, rel, "", $"読み込みエラー: {ex.Message}"));
                return null;
            }
        }

        private static string ToRelativePosix(string root, string path) =>
            Path.GetRelativePath(root, path).Replace('\\', '/');
    }
}
