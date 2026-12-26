using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BizSpec.Core.Validation;

namespace BizSpec.App;

/// <summary>履歴の一覧に表示する、実行記録の要約。</summary>
/// <param name="Reason">停止した理由。なければ最初に不合格になった手順。</param>
/// <param name="Movie">実行全体の動画があるか。</param>
internal sealed record RunSummary(string Id, string Scenario, string Title, string Status, string Mode,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string? Reason, string? User, string? Commit, bool Modified, bool Movie);

/// <summary>
/// 終了した実行の記録を保存先へ移し、テストごとの最新の記録を手元に写す。
/// 仕様書は手元の写しから表示するので、保存先に接続できない間も開ける。
/// </summary>
internal sealed class ResultStore(string data, string product, UserData user, TestDefinitions definitions)
{
    private readonly Lock gate = new();
    private readonly string runs = Directory.CreateDirectory(Path.Combine(data, "runs")).FullName;
    // 保存した記録は変わらないので、一度読んだ要約を使い回す。
    private readonly ConcurrentDictionary<string, RunSummary> summaries = new();

    /// <summary>結果の保存先。同じ製品を開いた別のウィンドウで選び直した場合も、次に使うときから従う。</summary>
    public string Folder => user.ResultsOf(product);

    /// <summary>テストごとの最新の記録の写し。</summary>
    public string Latest { get; } = Directory.CreateDirectory(Path.Combine(data, "latest")).FullName;

    public void Choose(string chosen) => user.ChooseResults(product, chosen);

    private static string ProductFolder(UserData user, string product) => Path.Combine(user.ResultsOf(product), UserData.NameOf(product));

    /// <summary>手元に残っている、終了した実行の記録。</summary>
    public static string[] Unsaved(string data) => Path.Combine(data, "runs") is var runs && Directory.Exists(runs)
        ? [.. Directory.EnumerateDirectories(runs).Where(RecordFolder.HasRecord)] : [];

    /// <summary>手元に残っている記録を、製品の保存先へ移す。</summary>
    /// <returns>製品の保存先。</returns>
    public static string Save(string data, UserData user, string product)
    {
        var target = Directory.CreateDirectory(ProductFolder(user, product)).FullName;
        foreach (var run in Unsaved(data)) Store(run, target);
        return target;
    }

    /// <returns>最新の記録が変わったか。</returns>
    public bool Update()
    {
        lock (gate)
        {
            var saved = Save(data, user, product);

            bool changed = false;
            foreach (var test in definitions.Tests)
            {
                var mirror = Directory.CreateDirectory(Path.Combine(Latest, test.Id)).FullName;
                var latest = RecordFolder.Latest(saved, test);
                var target = latest == null ? null : Path.Combine(mirror, Path.GetFileName(latest));
                if (target != null && !RecordFolder.HasRecord(target))
                {
                    Copy(latest!, target);
                    changed = true;
                }
                foreach (var old in Directory.GetDirectories(mirror).Where(d => d != target))
                {
                    Remove(old);
                    changed = true;
                }
            }
            return changed;
        }
    }

    /// <summary>この製品のすべての記録。新しい順に並べる。保存先に接続できない間は、手元に残っている記録だけを返す。</summary>
    public RunSummary[] History() =>
        [.. Unsaved(data).Concat(Stored()).AsParallel().WithDegreeOfParallelism(8).Select(Summarize).OfType<RunSummary>()
            .DistinctBy(r => r.Id).OrderByDescending(r => r.FinishedAt).ThenByDescending(r => r.Id, StringComparer.Ordinal)];

    /// <returns>記録の JSON。削除されていれば null。</returns>
    public string? Read(string id)
    {
        using var stream = Open(id, "record.json");
        return stream == null ? null : new StreamReader(stream).ReadToEnd();
    }

    /// <summary>記録に含まれるファイルを開く。開いている間も、記録の移動や削除を妨げない。</summary>
    public FileStream? Open(string id, string file)
    {
        // 手元から保存先へ移している間は見つからないことがあるため、もう一度探す。
        for (int i = 0; i < 2; i++)
        {
            if (Find(id) is not { } run) return null;
            try { return new(Path.Combine(run, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return null;
    }

    public void Delete(IEnumerable<string> ids)
    {
        lock (gate)
        {
            var pending = ids.ToHashSet(StringComparer.Ordinal);
            if (pending.Count == 0) return;
            foreach (var (id, run) in Records())
            {
                if (!pending.Remove(id)) continue;
                Remove(run);
                summaries.TryRemove(run, out _);
                if (pending.Count == 0) break;
            }
        }
    }

    private IEnumerable<string> Stored()
    {
        var folder = ProductFolder(user, product);
        return !Directory.Exists(folder) ? [] :
            Directory.EnumerateDirectories(folder).SelectMany(Directory.EnumerateDirectories);
    }

    // 手元のフォルダー名は実行 ID で、実行中のものも含む。保存先のフォルダー名は "<終了日時>-<実行 ID>"。
    private IEnumerable<(string Id, string Run)> Records()
    {
        foreach (var run in Directory.EnumerateDirectories(runs))
            yield return (Path.GetFileName(run), run);
        foreach (var run in Stored())
            yield return (RecordFolder.RunId(Path.GetFileName(run)), run);
    }

    private string? Find(string id) => Records().FirstOrDefault(entry => entry.Id == id).Run;

    private RunSummary? Summarize(string run)
    {
        if (summaries.TryGetValue(run, out var known)) return known;
        JsonNode record;
        try { record = JsonNode.Parse(File.ReadAllBytes(Path.Combine(run, "record.json")))!; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        var failed = record["calls"]!.AsArray().SelectMany(c => c!["steps"]!.AsArray()).FirstOrDefault(s => (string?)s!["status"] == "ng");
        var environment = record["environment"];
        return summaries[run] = new((string)record["id"]!, (string)record["scenario"]!, (string)record["title"]!, (string)record["status"]!,
            (string)record["mode"]!, (DateTimeOffset)record["startedAt"]!, (DateTimeOffset)record["finishedAt"]!,
            (string?)record["failure"] ?? (failed == null ? null : $"手順 {(int)failed["number"]!}　{(string)failed["title"]!}"),
            (string?)environment?["user"], (string?)environment?["commit"], (bool?)environment?["modified"] == true, record["movie"] != null);
    }

    private static void Store(string run, string product)
    {
        var record = JsonNode.Parse(File.ReadAllBytes(Path.Combine(run, "record.json")))!;
        var target = Path.Combine(product, (string)record["scenario"]!,
            RecordFolder.Name((DateTimeOffset)record["finishedAt"]!, (string)record["id"]!));
        if (!RecordFolder.HasRecord(target)) Copy(run, target);
        Remove(run);
    }

    // 途中で失敗しても壊れた記録が残らないように、record.json から先に消す。
    // 一覧の読み込みやウイルス対策などがファイルを一時的に開いていると、削除を拒否される。閉じるまで少し待ってやり直す。
    private static void Remove(string run)
    {
        const int limitMilliseconds = 1000;
        var watch = Stopwatch.StartNew();
        while (Directory.Exists(run))
        {
            try
            {
                File.Delete(Path.Combine(run, "record.json"));
                Directory.Delete(run, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && watch.ElapsedMilliseconds < limitMilliseconds)
            {
                Thread.Sleep(20);
            }
        }
    }

    // 途中までコピーしたフォルダーを読まれないように、record.json を最後に置く。
    // フォルダーの名前を変える方法は、ウイルス対策などが中のファイルを開いている間は失敗するため使わない。
    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source).Where(f => Path.GetFileName(f) != "record.json"))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        var partial = Path.Combine(target, "record.json.partial");
        File.Copy(Path.Combine(source, "record.json"), partial, overwrite: true);
        File.Move(partial, Path.Combine(target, "record.json"));
    }
}
