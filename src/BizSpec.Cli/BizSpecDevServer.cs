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
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _modelDir;
    private readonly ModelValidator _validator = new();
    private readonly SingleFileHtmlBuilder _builder = new();
    private readonly YamlTextPatcher _patcher = new();
    private readonly ClassDiagramLayoutPatcher _layoutPatcher = new();

    private readonly Lock _stateLock = new();
    private readonly Lock _reloadLock = new();
    private readonly ConcurrentDictionary<Guid, Channel<string>> _clients = new();

    private ValidationResult _latest;
    private BizSpecModel? _lastValidModel;
    private WebApplication? _app;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private volatile bool _disposed;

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
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));

        var app = builder.Build();

        app.MapGet("/", (HttpContext ctx) =>
        {
            var (result, lastValid) = GetState();
            var html = lastValid is not null
                ? _builder.BuildDocument(lastValid, isDevMode: true)
                : BuildErrorOnlyPage(result);
            return Results.Content(html, "text/html; charset=utf-8");
        });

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

            ReloadAndNotify();
            return Results.Json(new { ok = true, version = FileRevision.Read(Path.Combine(_modelDir, req.File)) }, JsonOptions);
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

            ReloadAndNotify();
            return Results.Json(new { ok = true, version = FileRevision.Read(Path.Combine(_modelDir, "layouts/class-diagram.yaml")) }, JsonOptions);
        });

        app.MapGet("/events", async (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Connection = "keep-alive";
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";

            var id = Guid.NewGuid();
            var ch = Channel.CreateUnbounded<string>();
            _clients[id] = ch;

            try
            {
                await ctx.Response.WriteAsync(": connected\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);

                await foreach (var evt in ch.Reader.ReadAllAsync(ctx.RequestAborted))
                {
                    await ctx.Response.WriteAsync($"event: {evt}\ndata: {{}}\n\n", ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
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

    private (ValidationResult Result, BizSpecModel? LastValid) GetState()
    {
        lock (_stateLock) return (_latest, _lastValidModel);
    }

    private void StartFileWatcher()
    {
        if (!Directory.Exists(_modelDir)) return;
        _watcher = new FileSystemWatcher(_modelDir, "*.yaml")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler onChange = (_, _) => ScheduleReload();
        RenamedEventHandler onRename = (_, _) => ScheduleReload();
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Deleted += onChange;
        _watcher.Renamed += onRename;
    }

    private void ScheduleReload()
    {
        if (_disposed) return;
        lock (_stateLock)
        {
            if (_disposed) return;
            _debounceTimer ??= new Timer(_ => ReloadAndNotify(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(120, Timeout.Infinite);
        }
    }

    public void ReloadAndNotify()
    {
        if (_disposed) return;
        lock (_reloadLock)
        {
            if (_disposed) return;
            ValidationResult next;
            try
            {
                next = _validator.LoadAndValidate(_modelDir);
            }
            catch
            {
                // Transient file lock during editor save; wait for next event
                return;
            }

            lock (_stateLock)
            {
                _latest = next;
                if (next.IsValid) _lastValidModel = next.Model;
            }

            foreach (var ch in _clients.Values)
            {
                ch.Writer.TryWrite("reload");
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

        foreach (var ch in _clients.Values) ch.Writer.TryComplete();
        _clients.Clear();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
