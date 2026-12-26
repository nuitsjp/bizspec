using System.Text.Json;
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

    private ValidationResult LoadTests(ValidationResult result, bool retryIo = false)
    {
        if (!result.IsValid) return result;
        try
        {
            if (_describe == null) ConcreteResults.ForDisplay(result.Analysis!, _definitions, _results);
            else
            {
                var definitions = _describe(JsonSerializer.SerializeToUtf8Bytes(TestTemplate.From(result.Analysis!)));
                ConcreteResults.ForDisplay(result.Analysis!, definitions, definitions == null ? null : _results);
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException && !retryIo || ex is FileNotFoundException or
            DirectoryNotFoundException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or JsonException or InvalidDataException)
        {
            var file = result.Analysis!.Concrete == null ? _definitions : _results;
            if (_describe != null) result.Analysis.Concrete = null;
            return new ValidationResult(result.Model,
                [.. result.Diagnostics, new Diagnostic(_describe == null ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                    file ?? "", "", $"テストの読み込みに失敗しました。{ex.Message}")],
                result.Analysis);
        }
    }

    private void WatchTests(ValidationResult result)
    {
        // 定義を渡す側が、結果を変えた後に再読み込みする。変えている途中の結果は読まない。
        if (_describe != null) return;
        HashSet<string> files = [.. result.Analysis?.Concrete?.ResultFiles ?? []];
        if (_definitions != null) files.Add(_definitions);
        if (_results != null)
        {
            files.Add(_results);
            // 共有先には動画などのコピーが終わってから record.json が置かれる。
            if (Directory.Exists(_results)) files.Add(Path.Combine(_results, "record.json"));
        }
        // A partial read may stop before the rest of the records have been discovered.
        if (!result.IsValid) files.UnionWith(_testWatchTargets);
        HashSet<string> targets = [];
        foreach (var file in files)
        {
            // Watch the next path component until the output directory exists.
            var target = file;
            while (Path.GetDirectoryName(target) is { } parent)
            {
                if (Directory.Exists(parent))
                {
                    targets.Add(target);
                    break;
                }
                target = parent;
            }
        }
        if (_testWatchTargets.SetEquals(targets)) return;

        void Changed(object sender, EventArgs e)
        {
            Volatile.Write(ref _forceWatcherReload, 1);
            ScheduleReload();
        }

        foreach (var watcher in _testWatchers) watcher.Dispose();
        _testWatchers.Clear();
        foreach (var group in targets.GroupBy(file => Path.GetDirectoryName(file)!))
        {
            var watcher = new FileSystemWatcher(group.Key) { IncludeSubdirectories = group.Key == _results };
            foreach (var file in group) watcher.Filters.Add(Path.GetFileName(file));
            watcher.Changed += Changed;
            watcher.Created += Changed;
            watcher.Deleted += Changed;
            watcher.Renamed += Changed;
            watcher.Error += Changed;
            watcher.EnableRaisingEvents = true;
            _testWatchers.Add(watcher);
        }
        _testWatchTargets = targets;
        if (!result.IsValid) ScheduleReload();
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
        // Windows ではファイルの置き換えで親フォルダーの更新も届く。
        // フォルダーは作成・削除・名前変更だけを扱い、自分の保存を二重に通知しない。
        watcher.Changed += (_, e) =>
        {
            if (Path.HasExtension(e.FullPath)) OnWatcherEvent(e.FullPath);
        };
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
            next = YamlModelValidator.LoadAndValidate(_modelDir, null, rethrowIoErrors: true, cache: _validatedFiles);
            next = LoadTests(next, retryIo: _ioRetryCount < MaxIoRetries);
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
