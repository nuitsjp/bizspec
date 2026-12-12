using BizSpec.Yaml.Loading;
using BizSpec.Yaml.Editing;
using BizSpec.Core.Validation;

namespace BizSpec.Cli;

public sealed partial class BizSpecDevServer
{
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
        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) return true;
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

    private void ReloadAndNotifyCore(string? sourceClient)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        ValidationResult next;
        try
        {
            next = YamlModelValidator.LoadAndValidate(_modelDir, rethrowIoErrors: true);
            _ioRetryCount = 0;
        }
        catch (IOException ex)
        {
            var attempt = ++_ioRetryCount;
            if (attempt <= MaxIoRetries)
            {
                var backoffMs = 150 * (1 << Math.Min(attempt - 1, 3));
                Volatile.Write(ref _forceWatcherReload, 1);
                ScheduleReload(backoffMs);
                return;
            }

            _ioRetryCount = 0;
            next = new ValidationResult(
                null,
                [new Diagnostic(DiagnosticSeverity.Error, "", "", $"モデルの再読み込みに失敗しました: {ex.Message}")]);
        }
        catch (Exception ex)
        {
            _ioRetryCount = 0;
            next = new ValidationResult(
                null,
                [new Diagnostic(DiagnosticSeverity.Error, "", "", $"モデルの再読み込み中に予期しないエラーが発生しました: {ex.Message}")]);
        }

        ApplyStateAndNotify(next, sourceClient);
    }

    public void ReloadAndNotify(string? sourceClient = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _reloadLock.Wait();
        try
        {
            ReloadAndNotifyCore(sourceClient);
        }
        finally
        {
            _reloadLock.Release();
        }
    }
}
