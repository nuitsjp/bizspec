using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace BizSpec.Core.Loading;

public sealed class ModelLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    private readonly Dictionary<string, string>? _overrides;
    private readonly bool _rethrowIoErrors;
    private readonly Dictionary<string, string> _fileVersions = new(StringComparer.Ordinal);

    public ModelLoader() { }

    private ModelLoader(IReadOnlyDictionary<string, string>? overrides, bool rethrowIoErrors)
    {
        if (overrides is not null)
        {
            _overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in overrides)
            {
                _overrides[key.Replace('\\', '/')] = value;
            }
        }
        _rethrowIoErrors = rethrowIoErrors;
    }

    public (BizSpecModel? Model, List<Diagnostic> Diagnostics) Load(
        string rootDir,
        IReadOnlyDictionary<string, string>? overrides = null,
        bool rethrowIoErrors = false) =>
        new ModelLoader(overrides, rethrowIoErrors).LoadCore(rootDir);

    private (BizSpecModel? Model, List<Diagnostic> Diagnostics) LoadCore(string rootDir)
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

        var manifest = DeserializeFile<Manifest>(fullRoot, manifestPath, diagnostics);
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
            var file = DeserializeFile<ActorsFile>(fullRoot, actorsPath, diagnostics);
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
            var file = DeserializeFile<ObjectsFile>(fullRoot, objectsPath, diagnostics);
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
            classLayout = DeserializeFile<ClassDiagramLayout>(fullRoot, classLayoutPath, diagnostics, DiagnosticSeverity.Warning);
            if (classLayout is not null)
            {
                classLayout.SourceFile = "layouts/class-diagram.yaml";
            }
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
                sys = DeserializeFile<SystemDefinition>(fullRoot, sysManifestPath, diagnostics);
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

            var uis = LoadEntities<UserInterface>(
                fullRoot,
                Path.Combine(sysDir, "ui"),
                u => u.Id,
                (u, rel) =>
                {
                    u.SystemId = sysId;
                    u.SourceFile = rel;
                },
                diagnostics);

            LoadScreenSpecs(fullRoot, Path.Combine(sysDir, "ui"), uis, diagnostics);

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

    private void LoadScreenSpecs(string fullRoot, string uiDir, List<UserInterface> uis, List<Diagnostic> diagnostics)
    {
        if (!Directory.Exists(uiDir)) return;
        foreach (var specDir in Directory.GetDirectories(uiDir, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal))
        {
            var specs = LoadEntities<ScreenSpec>(fullRoot, specDir, s => s.Id, (s, rel) => s.SourceFile = rel, diagnostics);
            var uiId = Path.GetFileName(specDir);
            var owner = uis.FirstOrDefault(u => string.Equals(u.Id, uiId, StringComparison.Ordinal));
            if (owner is null)
            {
                // ユーザーインターフェースのファイルはあるがスキーマ違反で読めなかったときは、そのエラーだけを示す。
                // 大文字と小文字を区別しないファイルシステムでも名前の違いを見逃さないよう、実際のファイル名と比べる
                var uiFileExists = Directory.GetFiles(uiDir, "*.yaml", SearchOption.TopDirectoryOnly)
                    .Any(f => string.Equals(Path.GetFileName(f), uiId + ".yaml", StringComparison.Ordinal));
                if (specs.Count > 0 && !uiFileExists)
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
            spec.ImageData = new ScreenImage(mediaType, File.ReadAllBytes(path));
        }
        catch (IOException) when (_rethrowIoErrors && File.Exists(path))
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                spec.SourceFile,
                "image",
                File.Exists(path) ? $"画面イメージ '{spec.Image}' を読み込めません: {ex.Message}" : $"画面イメージ '{spec.Image}' が見つかりません。"));
        }
    }

    private List<T> LoadEntities<T>(
        string fullRoot,
        string dirPath,
        Func<T, string> getId,
        Action<T, string> validateAndTag,
        List<Diagnostic> diagnostics) where T : class
    {
        var results = new List<T>();
        if (!Directory.Exists(dirPath)) return results;

        var files = Directory.GetFiles(dirPath, "*.yaml", SearchOption.TopDirectoryOnly)
            .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal);

        foreach (var filePath in files)
        {
            var rel = ToRelativePosix(fullRoot, filePath);
            var entity = DeserializeFile<T>(fullRoot, filePath, diagnostics);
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
        string fullRoot,
        string filePath,
        List<Diagnostic> diagnostics,
        DiagnosticSeverity errorSeverity = DiagnosticSeverity.Error) where T : class
    {
        var rel = ToRelativePosix(fullRoot, filePath);
        try
        {
            var text = _overrides?.GetValueOrDefault(rel) ?? BizSpec.Core.Editing.FileRevision.ReadAllTextShared(filePath);
            _fileVersions[rel] = BizSpec.Core.Editing.FileRevision.Hash(text);
            var schemaDiagnostics = YamlSchemaValidator.Validate(rel, text, errorSeverity);
            diagnostics.AddRange(schemaDiagnostics);
            if (schemaDiagnostics.Count > 0) return null;
            return Deserializer.Deserialize<T>(text);
        }
        catch (YamlException ex)
        {
            diagnostics.Add(new Diagnostic(
                errorSeverity,
                rel,
                $"line {ex.Start.Line}",
                $"YAML 構文またはスキーマエラー: {ex.InnerException?.Message ?? ex.Message}"));
            return null;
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
