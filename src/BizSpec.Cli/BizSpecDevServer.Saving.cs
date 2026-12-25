using System.Text.Json;
using BizSpec.Yaml.Editing;
using BizSpec.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace BizSpec.Cli;

public sealed partial class BizSpecDevServer
{
    // 書き込み、検証した結果の反映、外部変更の読み込みを同じ順序で処理する。
    private void MapSaveEndpoints(WebApplication app)
    {
        app.MapPost("/api/edit", async (HttpContext ctx) =>
        {
            var (req, parseError) = await TryReadJsonBodyAsync<YamlEditRequest>(ctx);
            if (parseError is not null) return parseError;

            await _reloadLock.WaitAsync();
            try
            {
                string? trackedPath = TryResolveModelPath(req!.File);
                if (trackedPath is not null) BeginSelfWrite(trackedPath);
                try
                {
                    var (editResult, validation, fullPath) = _patcher.ApplyEditWithValidation(_modelDir, req, cache: _validatedFiles);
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
                        ApplyStateAndNotify(LoadTests(validation), sourceClient);
                    }
                    else
                    {
                        ReloadAndNotifyCore(sourceClient);
                    }
                    return Results.Json(new { ok = true, version = newVersion }, JsonOptions);
                }
                catch
                {
                    if (trackedPath is not null) CancelSelfWrite(trackedPath);
                    throw;
                }
            }
            finally
            {
                _reloadLock.Release();
            }
        });

        app.MapPost("/api/layout/class-diagram", async (HttpContext ctx) =>
        {
            var (req, parseError) = await TryReadJsonBodyAsync<ClassDiagramLayoutUpdateRequest>(ctx);
            if (parseError is not null) return parseError;

            await _reloadLock.WaitAsync();
            try
            {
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
                        ReloadAndNotifyCore(sourceClient);
                    }
                    return Results.Json(new { ok = true, version = newVersion }, JsonOptions);
                }
                catch
                {
                    CancelSelfWrite(layoutPath);
                    throw;
                }
            }
            finally
            {
                _reloadLock.Release();
            }
        });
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

            updatedResult.Analysis!.Concrete = _latest.Analysis!.Concrete;
            CommitStateLocked(updatedResult);
        }

        BroadcastReload(sourceClient);
        return true;
    }
}
