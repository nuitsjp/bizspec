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
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _modelDir;
    private readonly ModelValidator _validator = new();
    private readonly SingleFileHtmlBuilder _builder = new();
    private readonly YamlTextPatcher _patcher = new();
    private readonly ClassDiagramLayoutPatcher _layoutPatcher = new();

    private readonly Lock _stateLock = new();
    private readonly Lock _reloadLock = new();
    private readonly ConcurrentDictionary<Guid, Channel<string>> _clients = new();
    private readonly CancellationTokenSource _shutdownCts = new();

    private ValidationResult _latest;
    private BizSpecModel? _lastValidModel;
    private WebApplication? _app;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private volatile bool _disposed;
    private (string FullPath, string Version, DateTime ExpireUtc)? _lastSelfWrite;

    public string Url { get; private set; } = "";

    public BizSpecDevServer(string modelDir)
    {
        _modelDir = Path.GetFullPath(modelDir);
        _latest = _validator.LoadAndValidate(_modelDir);
        if (_latest.IsValid)
        {
            _lastValidModel = _latest.Model;
        }
    }

    public ValidationResult LatestValidation
    {
        get { lock (_stateLock) return _latest; }
    }

    public async Task StartAsync(int port = 0, CancellationToken ct = default)
    {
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

        app.MapGet("/", (HttpContext ctx) =>
        {
            var (result, lastValid) = GetState();
            var html = lastValid is not null
                ? _builder.BuildDocument(lastValid, isDevMode: true)
                : BuildErrorOnlyPage(result);
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/favicon.ico", () => Results.NoContent());

        app.MapGet("/api/snapshot", () =>
        {
            var (result, _) = GetState();
            var appHtml = result.IsValid ? _builder.BuildAppMarkup(result.Model!, isDevMode: true) : null;
            return Results.Json(new
            {
                ok = result.IsValid,
                appHtml,
                errors = result.Errors.Select(d => new { d.FilePath, d.Element, d.Message }),
                warnings = result.Warnings.Select(d => new { d.FilePath, d.Element, d.Message }),
                infos = result.Infos.Select(d => new { d.FilePath, d.Element, d.Message }),
            }, JsonOptions);
        });

        app.MapGet("/api/export", () =>
        {
            var (result, lastValid) = GetState();
            var target = result.IsValid ? result.Model : lastValid;
            if (target is null)
            {
                return Results.Problem("有効な論理モデルがないため単一 HTML を書き出せません。", statusCode: 400);
            }
            var html = _builder.BuildDocument(target, isDevMode: false);
            var bytes = new UTF8Encoding(false).GetBytes(html.Replace("\r\n", "\n"));
            var safeName = new string(target.Manifest.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            return Results.File(bytes, "text/html; charset=utf-8", $"{safeName}-spec.html");
        });

        app.MapPost("/api/edit", async (HttpContext ctx) =>
        {
            YamlEditRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<YamlEditRequest>(ctx.Request.Body, JsonOptions, ctx.RequestAborted);
            }
            catch (Exception ex)
            {
                return Results.Json(new { ok = false, error = $"リクエスト解析エラー: {ex.Message}" }, JsonOptions, statusCode: 400);
            }

            if (req is null)
            {
                return Results.Json(new { ok = false, error = "リクエストが空です。" }, JsonOptions, statusCode: 400);
            }

            var editResult = _patcher.ApplyEdit(_modelDir, req);
            if (!editResult.Success)
            {
                return Results.Json(
                    new { ok = false, conflict = editResult.IsConflict, error = editResult.ErrorMessage },
                    JsonOptions,
                    statusCode: editResult.IsConflict ? 409 : 400);
            }

            var fullPath = Path.GetFullPath(Path.Combine(_modelDir, req.File.Replace('/', Path.DirectorySeparatorChar)));
            var newVersion = editResult.NewVersion ?? FileRevision.Missing;
            RecordSelfWrite(fullPath, newVersion);
            var sourceClient = ctx.Request.Headers["X-BizSpec-Client"].FirstOrDefault();
            ReloadAndNotify(sourceClient);
            return Results.Json(new { ok = true, version = newVersion }, JsonOptions);
        });

        app.MapPost("/api/layout/class-diagram", async (HttpContext ctx) =>
        {
            ClassDiagramLayoutUpdateRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<ClassDiagramLayoutUpdateRequest>(ctx.Request.Body, JsonOptions, ctx.RequestAborted);
            }
            catch (Exception ex)
            {
                return Results.Json(new { ok = false, error = $"リクエスト解析エラー: {ex.Message}" }, JsonOptions, statusCode: 400);
            }

            if (req is null)
            {
                return Results.Json(new { ok = false, error = "リクエストが空です。" }, JsonOptions, statusCode: 400);
            }

            var res = _layoutPatcher.ApplyUpdate(_modelDir, req);
            if (!res.Success)
            {
                return Results.Json(
                    new { ok = false, conflict = res.IsConflict, error = res.ErrorMessage },
                    JsonOptions,
                    statusCode: res.IsConflict ? 409 : 400);
            }

            var fullPath = Path.GetFullPath(Path.Combine(_modelDir, "layouts", "class-diagram.yaml"));
            var newVersion = res.NewVersion ?? FileRevision.Missing;
            RecordSelfWrite(fullPath, newVersion);
            var sourceClient = ctx.Request.Headers["X-BizSpec-Client"].FirstOrDefault();
            ReloadAndNotify(sourceClient);
            return Results.Json(new { ok = true, version = newVersion }, JsonOptions);
        });

        app.MapGet("/events", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Connection = "keep-alive";
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";

            var id = Guid.NewGuid();
            var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            });
            _clients[id] = ch;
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
            catch (OperationCanceledException)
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

    private (ValidationResult Result, BizSpecModel? LastValid) GetState()
    {
        lock (_stateLock) return (_latest, _lastValidModel);
    }

    private void RecordSelfWrite(string fullPath, string version)
    {
        lock (_stateLock)
        {
            _lastSelfWrite = (fullPath, version, DateTime.UtcNow.AddMilliseconds(600));
        }
    }

    private bool IsOwnRecentWrite(string? changedPath)
    {
        if (string.IsNullOrEmpty(changedPath)) return false;
        (string FullPath, string Version, DateTime ExpireUtc)? selfWrite;
        lock (_stateLock)
        {
            selfWrite = _lastSelfWrite;
        }
        if (selfWrite is null || DateTime.UtcNow > selfWrite.Value.ExpireUtc) return false;
        if (!string.Equals(Path.GetFullPath(changedPath), selfWrite.Value.FullPath, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            return FileRevision.Read(selfWrite.Value.FullPath) == selfWrite.Value.Version;
        }
        catch
        {
            return false;
        }
    }

    private void StartFileWatcher()
    {
        if (!Directory.Exists(_modelDir)) return;
        _watcher = new FileSystemWatcher(_modelDir, "*")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler onChange = (_, e) => OnWatcherEvent(e.FullPath);
        RenamedEventHandler onRename = (_, e) => OnWatcherEvent(e.FullPath, e.OldFullPath);
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Deleted += onChange;
        _watcher.Renamed += onRename;
        _watcher.Error += (_, _) => ScheduleReload();
    }

    private void OnWatcherEvent(string fullPath, string? oldFullPath = null)
    {
        if (!IsRelevantWatcherPath(fullPath) && (oldFullPath is null || !IsRelevantWatcherPath(oldFullPath)))
            return;
        if (IsOwnRecentWrite(fullPath))
            return;
        ScheduleReload();
    }

    private static bool IsRelevantWatcherPath(string path)
    {
        if (path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)) return true;
        // 画面仕様が指す画面イメージ（ADR-44）
        if (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg") return true;
        // ディレクトリー単位の削除・リネーム（拡張子なし）も検知対象にする
        return string.IsNullOrEmpty(Path.GetExtension(path));
    }

    private void ScheduleReload(int delayMs = 120)
    {
        if (_disposed) return;
        lock (_stateLock)
        {
            if (_disposed) return;
            _debounceTimer ??= new Timer(_ => ReloadAndNotify(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(delayMs, Timeout.Infinite);
        }
    }

    public void ReloadAndNotify(string? sourceClient = null)
    {
        if (_disposed) return;
        lock (_reloadLock)
        {
            if (_disposed) return;
            ValidationResult next;
            try
            {
                next = _validator.LoadAndValidate(_modelDir, rethrowIoErrors: true);
            }
            catch (IOException)
            {
                // 外部エディター保存中の一時ロック時は旧状態を保持して短時間後に再試行する
                ScheduleReload(150);
                return;
            }
            catch
            {
                return;
            }

            lock (_stateLock)
            {
                _latest = next;
                if (next.IsValid) _lastValidModel = next.Model;
            }

            var payload = string.IsNullOrEmpty(sourceClient)
                ? "{}"
                : JsonSerializer.Serialize(new { sourceClient }, JsonOptions);
            foreach (var ch in _clients.Values)
            {
                ch.Writer.TryWrite(payload);
            }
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
        <p>YAML を修正して保存すると自動で再読み込みされます。</p>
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
        _disposed = true;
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
        lock (_reloadLock) { }

        await _shutdownCts.CancelAsync();
        foreach (var ch in _clients.Values) ch.Writer.TryComplete();
        _clients.Clear();

        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        _shutdownCts.Dispose();
    }
}
