using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BizSpec.Core.Editing;
using BizSpec.Core.Generation;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BizSpec.Cli;

public sealed class BizSpecDevServer : IAsyncDisposable
{
    private const long MaxRequestBodyBytes = 2 * 1024 * 1024;
    private const int MaxIoRetries = 5;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly record struct SelfWriteEntry(bool InProgress, string? Version, DateTime ExpireUtc);
    private readonly record struct SseClient(Channel<string> Channel, string? ClientId);

    private readonly string _modelDir;
    private readonly ModelValidator _validator = new();
    private readonly SingleFileHtmlBuilder _builder = new();
    private readonly YamlTextPatcher _patcher = new();
    private readonly ClassDiagramLayoutPatcher _layoutPatcher = new();

    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, SseClient> _clients = new();
    private readonly ConcurrentDictionary<string, SelfWriteEntry> _selfWrites = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _pendingWatcherPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdownCts = new();

    private ValidationResult _latest;
    private BizSpecModel? _lastValidModel;
    private ModelAnalysisContext? _lastValidAnalysis;
    private long _generation = 1;
    private long _cachedDevDocGen;
    private string? _cachedDevDocHtml;
    private long _cachedSnapshotGen;
    private byte[]? _cachedSnapshotBytes;

    private WebApplication? _app;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private int _started;
    private int _disposed;
    private int _forceWatcherReload;
    private int _ioRetryCount;

    public string Url { get; private set; } = "";

    public BizSpecDevServer(string modelDir)
    {
        _modelDir = Path.GetFullPath(modelDir);
        _latest = _validator.LoadAndValidate(_modelDir);
        if (_latest.IsValid)
        {
            _lastValidModel = _latest.Model;
            _lastValidAnalysis = _latest.Analysis;
        }
    }

    public async Task StartAsync(int port = 0, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("開発サーバーは既に起動しています。");
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
            o.Listen(IPAddress.Loopback, port);
        });

        var app = builder.Build();

        // DNS Rebinding / CSRF 対策: ローカルループバック Host のみ許可し、書き込み系 POST は Origin と JSON Content-Type を検証する
        app.Use(async (ctx, next) =>
        {
            if (!IsAllowedLoopbackHost(ctx.Request.Host.Host))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsync("ローカルホスト以外の Host ヘッダーは許可されていません。");
                return;
            }
            if (HttpMethods.IsPost(ctx.Request.Method))
            {
                var origin = ctx.Request.Headers.Origin.FirstOrDefault();
                if (!string.IsNullOrEmpty(origin) && !IsAllowedLoopbackOrigin(origin, ctx.Request.Host))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "許可されていない Origin からの書き込み要求です。" }, JsonOptions);
                    return;
                }
                var contentType = ctx.Request.ContentType ?? "";
                if (!contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "Content-Type は application/json を指定してください。" }, JsonOptions);
                    return;
                }
            }
            await next();
        });

        app.MapGet("/", () =>
        {
            var html = GetOrBuildDevDocument();
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/favicon.ico", () => Results.NoContent());

        // ADR-55: 開発モードの画面イメージ配信エンドポイント（読み込み済みモデルのみ参照しファイルパス直接参照は行わない）
        app.MapGet("/api/images/{systemId}/{uiId}/{fileName}", (HttpContext ctx, string systemId, string uiId, string fileName) =>
        {
            var (result, lastValid, _, _) = GetState();
            var model = result.IsValid ? result.Model : lastValid;
            var image = FindScreenImage(model, systemId, uiId, fileName);
            if (image is null)
            {
                return Results.NotFound();
            }

            var etag = $"\"{image.ContentHash}\"";
            ctx.Response.Headers.ETag = etag;
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            var requestedVersion = ctx.Request.Query["v"].FirstOrDefault();
            ctx.Response.Headers.CacheControl = string.Equals(requestedVersion, image.ContentHash, StringComparison.Ordinal)
                ? "public, max-age=31536000, immutable"
                : "no-cache";

            var ifNoneMatch = ctx.Request.Headers.IfNoneMatch.FirstOrDefault();
            if (string.Equals(ifNoneMatch, etag, StringComparison.Ordinal))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            return Results.Bytes(image.Content, image.MediaType);
        });

        app.MapGet("/api/snapshot", () =>
        {
            var jsonBytes = GetOrBuildSnapshotBytes();
            return Results.Bytes(jsonBytes, "application/json; charset=utf-8");
        });

        app.MapGet("/api/export", () =>
        {
            var (result, lastValid, lastValidAnalysis, _) = GetState();
            var target = result.IsValid ? result.Model : lastValid;
            var analysis = result.IsValid ? result.Analysis : lastValidAnalysis;
            if (target is null)
            {
                return Results.Problem("有効な論理モデルがないため単一 HTML を書き出せません。", statusCode: 400);
            }
            var html = _builder.BuildDocument(target, isDevMode: false, analysis: analysis);
            var normalized = html.Contains('\r') ? html.Replace("\r\n", "\n") : html;
            var bytes = Utf8NoBom.GetBytes(normalized);
            var safeName = new string(target.Manifest.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            return Results.File(bytes, "text/html; charset=utf-8", $"{safeName}-spec.html");
        });

        app.MapGet("/api/export-tests", () =>
        {
            var (result, lastValid, lastValidAnalysis, _) = GetState();
            var target = result.IsValid ? result.Model : lastValid;
            var analysis = result.IsValid ? result.Analysis : lastValidAnalysis;
            if (target is null)
            {
                return Results.Problem("有効な論理モデルがないためテストケース CSV を書き出せません。", statusCode: 400);
            }
            var csv = TestCaseCsvBuilder.Build(target, analysis);
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(csv);
            var safeName = new string(target.Manifest.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            return Results.File(bytes, "text/csv; charset=utf-8", $"{safeName}-test-cases.csv");
        });

        app.MapPost("/api/edit", async (HttpContext ctx) =>
        {
            var (req, parseError) = await TryReadJsonBodyAsync<YamlEditRequest>(ctx);
            if (parseError is not null) return parseError;

            string? trackedPath = TryResolveModelPath(req!.File);
            if (trackedPath is not null) BeginSelfWrite(trackedPath);
            try
            {
                var (editResult, validation, fullPath) = _patcher.ApplyEditWithValidation(_modelDir, req, loadImages: true);
                if (!editResult.Success)
                {
                    if (trackedPath is not null) CancelSelfWrite(trackedPath);
                    return Results.Json(
                        new { ok = false, conflict = editResult.IsConflict, error = editResult.ErrorMessage },
                        JsonOptions,
                        statusCode: editResult.IsConflict ? 409 : 400);
                }

                var newVersion = editResult.NewVersion ?? FileRevision.Missing;
                var effectivePath = fullPath ?? trackedPath;
                if (effectivePath is not null) CompleteSelfWrite(effectivePath, newVersion);

                var sourceClient = ctx.Request.Headers["X-BizSpec-Client"].FirstOrDefault();
                if (validation is not null)
                {
                    ApplyStateAndNotify(validation, sourceClient);
                }
                else
                {
                    ReloadAndNotify(sourceClient);
                }
                return Results.Json(new { ok = true, version = newVersion }, JsonOptions);
            }
            catch
            {
                if (trackedPath is not null) CancelSelfWrite(trackedPath);
                throw;
            }
        });

        app.MapPost("/api/layout/class-diagram", async (HttpContext ctx) =>
        {
            var (req, parseError) = await TryReadJsonBodyAsync<ClassDiagramLayoutUpdateRequest>(ctx);
            if (parseError is not null) return parseError;

            var layoutPath = Path.GetFullPath(Path.Combine(_modelDir, "layouts", "class-diagram.yaml"));
            BeginSelfWrite(layoutPath);
            try
            {
                var (res, parsedLayout) = _layoutPatcher.ApplyUpdateWithLayout(_modelDir, req!);
                if (!res.Success)
                {
                    CancelSelfWrite(layoutPath);
                    return Results.Json(
                        new { ok = false, conflict = res.IsConflict, error = res.ErrorMessage },
                        JsonOptions,
                        statusCode: res.IsConflict ? 409 : 400);
                }

                var newVersion = res.NewVersion ?? FileRevision.Missing;
                CompleteSelfWrite(layoutPath, newVersion);

                var sourceClient = ctx.Request.Headers["X-BizSpec-Client"].FirstOrDefault();
                if (!TryApplyLayoutUpdateInMemory(parsedLayout, newVersion, sourceClient))
                {
                    ReloadAndNotify(sourceClient);
                }
                return Results.Json(new { ok = true, version = newVersion }, JsonOptions);
            }
            catch
            {
                CancelSelfWrite(layoutPath);
                throw;
            }
        });

        app.MapGet("/events", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";

            var id = Guid.NewGuid();
            var clientId = ctx.Request.Query["clientId"].FirstOrDefault();
            var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            });
            _clients[id] = new SseClient(ch, string.IsNullOrEmpty(clientId) ? null : clientId);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, _shutdownCts.Token);

            try
            {
                await ctx.Response.WriteAsync(": connected\n\n", linkedCts.Token);
                await ctx.Response.Body.FlushAsync(linkedCts.Token);

                await foreach (var payload in ch.Reader.ReadAllAsync(linkedCts.Token))
                {
                    await ctx.Response.WriteAsync($"event: reload\ndata: {payload}\n\n", linkedCts.Token);
                    await ctx.Response.Body.FlushAsync(linkedCts.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
            }
            finally
            {
                _clients.TryRemove(id, out _);
                ch.Writer.TryComplete();
            }
        });

        await app.StartAsync(ct);
        _app = app;

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        Url = addresses?.Addresses.FirstOrDefault() ?? $"http://127.0.0.1:{port}";

        StartFileWatcher();
    }

    private static async Task<(T? Request, IResult? ErrorResult)> TryReadJsonBodyAsync<T>(HttpContext ctx) where T : class
    {
        try
        {
            var req = await JsonSerializer.DeserializeAsync<T>(ctx.Request.Body, JsonOptions, ctx.RequestAborted);
            if (req is null)
            {
                return (null, Results.Json(new { ok = false, error = "リクエストが空です。" }, JsonOptions, statusCode: 400));
            }
            return (req, null);
        }
        catch (Exception ex)
        {
            return (null, Results.Json(new { ok = false, error = $"リクエスト解析エラー: {ex.Message}" }, JsonOptions, statusCode: 400));
        }
    }

    private static ScreenImage? FindScreenImage(BizSpecModel? model, string systemId, string uiId, string fileName)
    {
        if (model is null || string.IsNullOrEmpty(fileName)) return null;
        foreach (var sys in model.Systems)
        {
            if (!string.Equals(sys.Id, systemId, StringComparison.Ordinal)) continue;
            foreach (var ui in sys.UserInterfaces)
            {
                if (!string.Equals(ui.Id, uiId, StringComparison.Ordinal)) continue;
                foreach (var spec in ui.ScreenSpecs)
                {
                    if (spec.ImageData is not null && string.Equals(spec.Image, fileName, StringComparison.Ordinal))
                    {
                        return spec.ImageData;
                    }
                }
            }
        }
        return null;
    }

    private string GetOrBuildDevDocument()
    {
        ValidationResult result;
        BizSpecModel? lastValid;
        ModelAnalysisContext? lastValidAnalysis;
        long gen;
        lock (_stateLock)
        {
            if (_cachedDevDocGen == _generation && _cachedDevDocHtml is not null)
            {
                return _cachedDevDocHtml;
            }
            result = _latest;
            lastValid = _lastValidModel;
            lastValidAnalysis = _lastValidAnalysis;
            gen = _generation;
        }

        var html = lastValid is not null
            ? _builder.BuildDocument(lastValid, isDevMode: true, analysis: lastValidAnalysis, diagnostics: result)
            : BuildErrorOnlyPage(result);

        lock (_stateLock)
        {
            if (_generation == gen)
            {
                _cachedDevDocGen = gen;
                _cachedDevDocHtml = html;
            }
        }
        return html;
    }

    private byte[] GetOrBuildSnapshotBytes()
    {
        ValidationResult result;
        BizSpecModel? lastValid;
        long gen;
        lock (_stateLock)
        {
            if (_cachedSnapshotGen == _generation && _cachedSnapshotBytes is not null)
            {
                return _cachedSnapshotBytes;
            }
            result = _latest;
            lastValid = _lastValidModel;
            gen = _generation;
        }

        var diagModel = result.Model ?? lastValid;
        var appHtml = result.IsValid ? _builder.BuildAppMarkup(result.Model!, isDevMode: true, analysis: result.Analysis) : null;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            ok = result.IsValid,
            appHtml,
            errors = result.Errors.Select(d => SingleFileHtmlBuilder.ProjectDiagnosticForUi(d, diagModel)),
            warnings = result.Warnings.Select(d => SingleFileHtmlBuilder.ProjectDiagnosticForUi(d, diagModel)),
            infos = result.Infos.Select(d => SingleFileHtmlBuilder.ProjectDiagnosticForUi(d, diagModel)),
        }, JsonOptions);

        lock (_stateLock)
        {
            if (_generation == gen)
            {
                _cachedSnapshotGen = gen;
                _cachedSnapshotBytes = bytes;
            }
        }
        return bytes;
    }

    private bool TryApplyLayoutUpdateInMemory(ClassDiagramLayout? parsedLayout, string newVersion, string? sourceClient)
    {
        lock (_stateLock)
        {
            if (!_latest.IsValid || _latest.Model is null)
            {
                return false;
            }

            var updatedVersions = new Dictionary<string, string>(_latest.Model.FileVersions, StringComparer.Ordinal);
            if (newVersion == FileRevision.Missing)
            {
                updatedVersions.Remove("layouts/class-diagram.yaml");
            }
            else
            {
                updatedVersions["layouts/class-diagram.yaml"] = newVersion;
            }

            var updatedModel = _latest.Model.WithClassDiagramLayout(parsedLayout, updatedVersions);
            var keptDiagnostics = _latest.Diagnostics
                .Where(d => !string.Equals(d.FilePath, "layouts/class-diagram.yaml", StringComparison.Ordinal))
                .ToList();
            var updatedResult = _latest.WithModel(updatedModel, keptDiagnostics);

            CommitStateLocked(updatedResult);
        }

        BroadcastReload(sourceClient);
        return true;
    }

    private void ApplyStateAndNotify(ValidationResult next, string? sourceClient)
    {
        lock (_stateLock)
        {
            CommitStateLocked(next);
        }
        BroadcastReload(sourceClient);
    }

    private void CommitStateLocked(ValidationResult next)
    {
        _latest = next;
        if (next.IsValid)
        {
            _lastValidModel = next.Model;
            _lastValidAnalysis = next.Analysis;
        }
        _generation++;
        _cachedDevDocHtml = null;
        _cachedSnapshotBytes = null;
    }

    private void BroadcastReload(string? sourceClient)
    {
        var payload = string.IsNullOrEmpty(sourceClient)
            ? "{}"
            : JsonSerializer.Serialize(new { sourceClient }, JsonOptions);
        foreach (var client in _clients.Values)
        {
            // 送信元自身のタブには送らず、1 スロットチャネルの外部通知を取りこぼさないようにする
            if (!string.IsNullOrEmpty(sourceClient)
                && string.Equals(client.ClientId, sourceClient, StringComparison.Ordinal))
            {
                continue;
            }
            client.Channel.Writer.TryWrite(payload);
        }
    }

    private string? TryResolveModelPath(string? relativeFile)
    {
        if (string.IsNullOrWhiteSpace(relativeFile)) return null;
        try
        {
            return Path.GetFullPath(Path.Combine(_modelDir, relativeFile.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch
        {
            return null;
        }
    }

    private static bool IsAllowedLoopbackHost(string host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "[::1]", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedLoopbackOrigin(string origin, HostString requestHost)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (!IsAllowedLoopbackHost(uri.Host)) return false;
        if (requestHost.Port.HasValue && uri.Port != requestHost.Port.Value) return false;
        return true;
    }

    private (ValidationResult Result, BizSpecModel? LastValid, ModelAnalysisContext? LastValidAnalysis, long Generation) GetState()
    {
        lock (_stateLock) return (_latest, _lastValidModel, _lastValidAnalysis, _generation);
    }

    private void BeginSelfWrite(string fullPath)
    {
        _selfWrites[fullPath] = new SelfWriteEntry(InProgress: true, Version: null, DateTime.UtcNow.AddSeconds(5));
    }

    private void CompleteSelfWrite(string fullPath, string version)
    {
        _selfWrites[fullPath] = new SelfWriteEntry(InProgress: false, Version: version, DateTime.UtcNow.AddMilliseconds(800));
    }

    private void CancelSelfWrite(string fullPath)
    {
        _selfWrites.TryRemove(fullPath, out _);
    }

    private bool IsAllPendingFromSelfWrite(List<string> paths)
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _selfWrites)
        {
            if (!pair.Value.InProgress && now > pair.Value.ExpireUtc)
            {
                _selfWrites.TryRemove(pair.Key, out _);
            }
        }

        if (paths.Count == 0) return false;

        foreach (var changedPath in paths)
        {
            if (!_selfWrites.TryGetValue(changedPath, out var entry))
                return false;
            if (entry.InProgress)
                continue;
            if (now > entry.ExpireUtc)
                return false;
            try
            {
                if (FileRevision.Read(changedPath) != entry.Version)
                    return false;
            }
            catch
            {
                return false;
            }
        }
        return true;
    }

    private void StartFileWatcher()
    {
        if (!Directory.Exists(_modelDir)) return;
        var watcher = new FileSystemWatcher(_modelDir, "*")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
        };
        FileSystemEventHandler onChange = (_, e) => OnWatcherEvent(e.FullPath);
        RenamedEventHandler onRename = (_, e) => OnWatcherEvent(e.FullPath, e.OldFullPath);
        watcher.Changed += onChange;
        watcher.Created += onChange;
        watcher.Deleted += onChange;
        watcher.Renamed += onRename;
        watcher.Error += (_, _) =>
        {
            Volatile.Write(ref _forceWatcherReload, 1);
            ScheduleReload();
        };
        watcher.EnableRaisingEvents = true;
        _watcher = watcher;
    }

    private void OnWatcherEvent(string fullPath, string? oldFullPath = null)
    {
        // FSW コールバック上ではディスク I/O を行わず、パス記録とデバウンス予約だけ行う
        var relevant = IsRelevantWatcherPath(fullPath);
        var oldRelevant = oldFullPath is not null && IsRelevantWatcherPath(oldFullPath);
        if (!relevant && !oldRelevant)
            return;

        if (oldRelevant)
        {
            Volatile.Write(ref _forceWatcherReload, 1);
        }
        else
        {
            _pendingWatcherPaths[Path.GetFullPath(fullPath)] = 0;
        }
        ScheduleReload();
    }

    private static bool IsRelevantWatcherPath(string path)
    {
        if (path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)) return true;
        // 画面仕様が指す画面イメージ（ADR-44・ADR-55）
        if (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg") return true;
        // ディレクトリー単位の削除・リネーム（拡張子なし）も検知対象にする
        return string.IsNullOrEmpty(Path.GetExtension(path));
    }

    private void ScheduleReload(int delayMs = 120)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _debounceTimer ??= new Timer(_ => OnDebounceElapsed(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(delayMs, Timeout.Infinite);
        }
    }

    private void OnDebounceElapsed()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var force = Interlocked.Exchange(ref _forceWatcherReload, 0) != 0;
        var paths = new List<string>();
        foreach (var key in _pendingWatcherPaths.Keys)
        {
            if (_pendingWatcherPaths.TryRemove(key, out _))
            {
                paths.Add(key);
            }
        }

        if (!force && paths.Count > 0 && IsAllPendingFromSelfWrite(paths))
        {
            return;
        }

        ReloadAndNotify();
    }

    public void ReloadAndNotify(string? sourceClient = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!_reloadLock.Wait(0))
        {
            // 既に再読み込み中なら完了を待って最新の変更を確実に反映する
            _reloadLock.Wait();
        }
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            ValidationResult next;
            try
            {
                next = _validator.LoadAndValidate(_modelDir, rethrowIoErrors: true);
                _ioRetryCount = 0;
            }
            catch (IOException ex)
            {
                var attempt = ++_ioRetryCount;
                if (attempt <= MaxIoRetries)
                {
                    // 外部エディター保存中の一時ロック時は旧状態を保持して指数バックオフで再試行する
                    var backoffMs = 150 * (1 << Math.Min(attempt - 1, 3));
                    Volatile.Write(ref _forceWatcherReload, 1);
                    ScheduleReload(backoffMs);
                    return;
                }
                _ioRetryCount = 0;
                next = new ValidationResult(
                    null,
                    [new Diagnostic(DiagnosticSeverity.Error, "", "", $"モデルファイルの読み込みに失敗しました: {ex.Message}")]);
            }
            catch (Exception ex)
            {
                _ioRetryCount = 0;
                next = new ValidationResult(
                    null,
                    [new Diagnostic(DiagnosticSeverity.Error, "", "", $"再読み込み中に予期しないエラーが発生しました: {ex.Message}")]);
            }

            ApplyStateAndNotify(next, sourceClient);
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    private static string BuildErrorOnlyPage(ValidationResult result)
    {
        var items = string.Join("", result.Errors.Select(e =>
            $"<li><b>{WebUtility.HtmlEncode(e.FilePath)}</b> ({WebUtility.HtmlEncode(e.Element)}): {WebUtility.HtmlEncode(e.Message)}</li>"));
        return $$"""
        <!doctype html>
        <html lang="ja">
        <head><meta charset="utf-8"><title>bizspec 構造エラー</title>
        <style>body{font:14px/1.65 sans-serif;padding:24px;background:#fef2f2;color:#7f1d1d}ul{padding-left:20px}</style>
        </head>
        <body>
        <h1>構造エラーが検出されました</h1>
        <p>仕様の誤りを直して保存すると、自動で表示し直します。</p>
        <ul>{{items}}</ul>
        <script>
        var es = new EventSource('/events');
        es.addEventListener('reload', function(){ location.reload(); });
        </script>
        </body></html>
        """;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        Timer? timer;
        lock (_stateLock)
        {
            timer = _debounceTimer;
            _debounceTimer = null;
        }
        if (timer is not null)
        {
            await timer.DisposeAsync();
        }

        // Wait for any in-flight reload to finish before callers delete temporary model directories.
        await _reloadLock.WaitAsync();
        _reloadLock.Release();
        _reloadLock.Dispose();

        await _shutdownCts.CancelAsync();
        foreach (var client in _clients.Values) client.Channel.Writer.TryComplete();
        _clients.Clear();

        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
        _shutdownCts.Dispose();
    }
}
