using BizSpec.Yaml.Loading;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using BizSpec.Yaml.Editing;
using BizSpec.Document;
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

/// <summary>テスト一覧での分類と、仕様書でテストを開くリンク。</summary>
public sealed record TestLocation(string[] Group, string Link);

public sealed partial class BizSpecDevServer : IAsyncDisposable
{
    private const long MaxRequestBodyBytes = 2 * 1024 * 1024;
    private const int MaxIoRetries = 5;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    // スナップショットは application/json で直接返す。HTML に埋め込む診断には使わない。
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonOptions) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly record struct SelfWriteEntry(bool InProgress, string? Version, DateTime ExpireUtc);
    private readonly record struct SseClient(Channel<string> Channel, string? ClientId);

    private readonly string _modelDir;
    private readonly bool _primePaths;
    private readonly string? _definitions;
    private readonly string? _results;
    private readonly Action<WebApplication>? _extend;
    private readonly Func<byte[], string?>? _describe;
    private readonly List<FileSystemWatcher> _testWatchers = [];
    private HashSet<string> _testWatchTargets = [];
    private readonly YamlTextPatcher _patcher = new();
    private readonly ClassDiagramLayoutPatcher _layoutPatcher = new();

    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private readonly Dictionary<string, ValidatedYaml> _validatedFiles = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, SseClient> _clients = new();
    private readonly ConcurrentDictionary<string, SelfWriteEntry> _selfWrites = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _pendingWatcherPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdownCts = new();

    private ValidationResult _latest;
    private BizSpecModel? _lastValidModel;
    private ModelAnalysisContext? _lastValidAnalysis;
    private readonly Lock _renderLock = new();
    private string _revision = Guid.NewGuid().ToString("N");
    private sealed record Rendered(string Revision, ViewerDocument Document);
    private readonly PageCache _standard;
    private readonly PageCache _extended;

    private WebApplication? _app;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private int _started;
    private int _disposed;
    private int _forceWatcherReload;
    private int _ioRetryCount;

    public string Url { get; private set; } = "";

    /// <param name="describe">
    /// テストのひな形を受け取り、具体的なテスト定義のファイルを返す。指定すると <paramref name="definitions"/> の代わりに使い、
    /// テストを読み込めないときも警告を付けて仕様書を表示する。定義と結果の変更は監視しないので、<see cref="ReloadAndNotify"/> で知らせる。
    /// </param>
    /// <param name="testPage">具体的なテスト仕様から開く実行画面のアドレス。後ろにテスト ID を付ける。</param>
    public BizSpecDevServer(string modelDir, bool primePaths = false, string? definitions = null, string? results = null,
        Action<WebApplication>? extend = null, Func<byte[], string?>? describe = null, string? testPage = null)
    {
        _standard = new(false, testPage);
        _extended = new(true, testPage);
        _describe = describe;
        _extend = extend;
        _primePaths = primePaths;
        _modelDir = Path.GetFullPath(modelDir);
        _definitions = definitions == null ? null : Path.GetFullPath(definitions);
        _results = results == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(results));
        _latest = LoadTests(YamlModelValidator.LoadAndValidate(_modelDir, null, cache: _validatedFiles));
        if (_latest.IsValid)
        {
            _latest.Analysis!.GetCoverageReview();
            _lastValidModel = _latest.Model;
            _lastValidAnalysis = _latest.Analysis;
        }
    }

    /// <summary>テストケース ID ごとの、テスト一覧での分類と、仕様書でテストを開くリンク。</summary>
    public IReadOnlyDictionary<string, TestLocation> TestLocations() =>
        GetState().LastValidAnalysis?.Tests.Suites.SelectMany(suite => suite.Cases.Select(test => (test.Id, new TestLocation(
            suite switch
            {
                BusinessTests => ["業務", suite.Name],
                ManualTests => ["マニュアル作業", suite.Name],
                _ => [((SystemTests)suite).System.Name, suite.Name]
            },
            $"/#{suite.Route}?case={Uri.EscapeDataString(test.Scenario.Id)}")))).ToDictionary() ?? [];

    public async Task StartAsync(int port = 0, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("開発サーバーは既に起動しています。");
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddResponseCompression(options => options.MimeTypes = ["text/html", "application/json"]);
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
            o.Listen(IPAddress.Loopback, port);
        });

        var app = builder.Build();
        app.UseResponseCompression();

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
        _extend?.Invoke(app);

        PageCache Mode(HttpRequest request) =>
            _primePaths || request.Query["prime-paths"] == "1" ? _extended : _standard;
        app.MapGet("/", (HttpRequest request) => HtmlResponse(GetOrBuildDevDocument(Mode(request))));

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

        app.MapGet("/api/snapshot", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var jsonBytes = GetOrBuildSnapshotBytes(Mode(ctx.Request), ctx.Request.Query["since"].FirstOrDefault(), ctx.Response);
            return Results.Bytes(jsonBytes, "application/json; charset=utf-8");
        });

        app.MapGet("/api/export", async (HttpRequest request, CancellationToken ct) =>
        {
            var result = LoadTests(await ReadForExportAsync(ct));
            if (!result.IsValid || result.Model is null)
            {
                return Results.Problem("単一 HTML を書き出せません。" + result.Errors.FirstOrDefault()?.Message, statusCode: 400);
            }
            var target = result.Model;
            var parts = Mode(request).Builder.ExportParts(target, result.Analysis, result.Analysis!.Concrete?.Report);
            var safeName = new string(target.Manifest.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            return HtmlResponse(parts, $"{safeName}-spec.html");
        });

        app.MapGet("/api/export-tests", async (CancellationToken ct) =>
        {
            var result = await ReadForExportAsync(ct, loadImages: false);
            if (!result.IsValid || result.Model is null)
            {
                return Results.Problem("有効な論理モデルがないためテストケース CSV を書き出せません。", statusCode: 400);
            }
            var target = result.Model;
            var safeName = new string(target.Manifest.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            return Results.Stream(async stream =>
            {
                await using var writer = new StreamWriter(stream, Encoding.UTF8, bufferSize: 16 * 1024, leaveOpen: true);
                foreach (var part in TestCaseCsvBuilder.Parts(result.Analysis!)) await writer.WriteAsync(part);
            }, "text/csv; charset=utf-8", $"{safeName}-test-cases.csv");
        });

        MapSaveEndpoints(app);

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
                await ctx.Response.WriteAsync($"event: ready\ndata: {GetState().Revision}\n\n", linkedCts.Token);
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
        WatchTests(_latest);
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

    // Keep the current and previous revision. A client that missed an update receives a complete
    // document, never a patch against a different set of pages.
    private sealed class PageCache(bool primePaths, string? testPage)
    {
        public SingleFileHtmlBuilder Builder { get; } = new(primePaths, testPage);
        private Rendered? _current;
        private Rendered? _previous;

        public ViewerDocument Pages(BizSpecModel model, ModelAnalysisContext analysis, string revision)
        {
            if (_current?.Revision == revision) return _current.Document;
            var pages = Builder.BuildPages(model, isDevMode: true, analysis, analysis.Concrete?.Report, previous: _current?.Document);
            _previous = _current;
            _current = new(revision, pages);
            return pages;
        }

        public ViewerDocument? Find(string? revision) =>
            revision == _current?.Revision ? _current?.Document :
            revision == _previous?.Revision ? _previous?.Document : null;
    }

    private static IResult HtmlResponse(IEnumerable<string> parts, string? fileName = null) =>
        Results.Stream(async stream =>
        {
            await using var writer = new StreamWriter(stream, Utf8NoBom, bufferSize: 16 * 1024, leaveOpen: true);
            foreach (var part in parts) await writer.WriteAsync(part);
        }, "text/html; charset=utf-8", fileName);

    private IEnumerable<string> GetOrBuildDevDocument(PageCache cache)
    {
        lock (_renderLock)
        {
            var (result, model, analysis, revision) = GetState();
            if (model is null) return [BuildErrorOnlyPage(result, revision)];
            var pages = cache.Pages(model, analysis!, revision);
            return SingleFileHtmlBuilder.WrapShell(model.Manifest.Name, pages, true, result, model, revision);
        }
    }

    private byte[] GetOrBuildSnapshotBytes(PageCache cache, string? since, HttpResponse response)
    {
        lock (_renderLock)
        {
            var (result, model, analysis, revision) = GetState();
            var start = Stopwatch.GetTimestamp();
            var pages = result.IsValid ? cache.Pages(model!, analysis!, revision) : null;
            var rendered = Stopwatch.GetTimestamp();
            var previous = cache.Find(since);
            var diagModel = result.Model ?? model;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                ok = result.IsValid,
                revision,
                appHtml = pages?.Markup(previous),
                routes = pages?.RouteOrderSince(previous),
                errors = result.Errors.Select(d => SingleFileHtmlBuilder.ProjectDiagnosticForUi(d, diagModel)),
                warnings = result.Warnings.Select(d => SingleFileHtmlBuilder.ProjectDiagnosticForUi(d, diagModel)),
                infos = result.Infos.Select(d => SingleFileHtmlBuilder.ProjectDiagnosticForUi(d, diagModel)),
            }, SnapshotOptions);
            var renderMs = Stopwatch.GetElapsedTime(start, rendered).TotalMilliseconds;
            var snapshotMs = Stopwatch.GetElapsedTime(rendered).TotalMilliseconds;
            response.Headers["Server-Timing"] = FormattableString.Invariant($"pages;dur={renderMs:F2}, snapshot;dur={snapshotMs:F2}");
            return bytes;
        }
    }

    private void ApplyStateAndNotify(ValidationResult next, string? sourceClient)
    {
        WatchTests(next);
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
            // 並行して配信する前に、検証時にまだ使っていない網羅率のキャッシュを埋める。
            next.Analysis!.GetCoverageReview();
            _lastValidModel = next.Model;
            _lastValidAnalysis = next.Analysis;
        }
        _revision = Guid.NewGuid().ToString("N");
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

    // 外部編集直後はファイル監視の通知自体が届いていない場合がある。
    // 画面を更新せず、保存と排他して取得した検証済みの内容から書き出す。
    private async Task<ValidationResult> ReadForExportAsync(CancellationToken ct, bool loadImages = true)
    {
        await _reloadLock.WaitAsync(ct);
        try { return YamlModelValidator.LoadAndValidate(_modelDir, null, loadImages: loadImages, cache: _validatedFiles); }
        finally { _reloadLock.Release(); }
    }

    private (ValidationResult Result, BizSpecModel? LastValid, ModelAnalysisContext? LastValidAnalysis, string Revision) GetState()
    {
        lock (_stateLock) return (_latest, _lastValidModel, _lastValidAnalysis, _revision);
    }

    private static string BuildErrorOnlyPage(ValidationResult result, string revision)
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
        es.addEventListener('ready', function(e){ if (e.data !== "{{revision}}") location.reload(); });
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

        // Wait for any in-flight reload or save to finish before callers delete temporary model directories.
        await _reloadLock.WaitAsync();
        _reloadLock.Release();
        _reloadLock.Dispose();
        foreach (var watcher in _testWatchers) watcher.Dispose();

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
