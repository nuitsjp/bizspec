using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BizSpec.App;

internal sealed record Reply(int Status, string? Text);

/// <summary>
/// テスト用 exe を別プロセスで起動し、名前付きパイプで要求を送る。exe は要求があるときに起動し、終了していれば起動し直す。
/// 実行中に exe が終了したら、最後に受け取った状態を「エラー」の記録として保存する。
/// </summary>
internal sealed class TestProcess(string exe, string data) : IDisposable
{
    private const int Protocol = 2;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string template = Path.Combine(data, "template.json");
    private readonly SemaphoreSlim turn = new(1, 1);
    private Connected? connected;
    private volatile string? current;
    private volatile bool running, disposed;

    private sealed record Connected(Process Process, IntPtr Job, NamedPipeServerStream Pipe, StreamReader Reader, StreamWriter Writer);

    /// <summary>実行中または最後の実行の記録（JSON）。</summary>
    public string? Current => current;

    public bool IsRunning => running;

    /// <summary>実行の開始（true）と終了（false）。開始は、テストに実行を指示する前に通知する。</summary>
    public event Action<bool>? Running;

    public async Task<Reply> Send(string method, string path, string? body)
    {
        await turn.WaitAsync();
        try { return await Request(method, path, body); }
        finally { turn.Release(); }
    }

    /// <summary>
    /// テストプロジェクトの bizspec.testing.json を変える要求を送る。exe はこのファイルを起動時にだけ読むので、起動し直してから送る。
    /// 同じ exe を使う別のセットのウィンドウで保存した内容を、古い内容で上書きしないため。
    /// </summary>
    public async Task<Reply> SendChange(string path, string? body)
    {
        await turn.WaitAsync();
        try
        {
            if (!running) Release();
            return await Request("POST", path, body);
        }
        finally { turn.Release(); }
    }

    /// <summary>
    /// モデルから作ったひな形を渡して、具体的なテスト定義を受け取る。その後 exe を終了させ、テストを作り直せるようにする。
    /// </summary>
    public async Task<Reply> Describe(byte[] current)
    {
        await turn.WaitAsync();
        try
        {
            if (running) return new(409, null);
            Release();
            await File.WriteAllBytesAsync(template, current);
            var reply = await Request("GET", "definitions", null);
            Release();
            return reply;
        }
        finally { turn.Release(); }
    }

    // 接続を切ると、exe は自分で終了する。
    private void Release()
    {
        if (connected is not { } idle) return;
        connected = null;
        idle.Pipe.Dispose();
        CloseHandle(idle.Job);
        idle.Process.Dispose();
    }

    private async Task<Reply> Request(string method, string path, string? body)
    {
        try
        {
            if (disposed) throw new ObjectDisposedException(nameof(TestProcess));
            connected ??= await Launch();
            await connected.Writer.WriteLineAsync(JsonSerializer.Serialize(new { method, path, body }, JsonSerializerOptions.Web));
            await connected.Writer.FlushAsync();
            var line = await connected.Reader.ReadLineAsync() ?? throw new EndOfStreamException();
            return JsonSerializer.Deserialize<Reply>(line, JsonSerializerOptions.Web)!;
        }
        // アプリを閉じたときは、exe が事後処理を終えられるように、プロセスには手を出さない。
        catch (Exception) when (disposed) { throw new ObjectDisposedException(nameof(TestProcess)); }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
        {
            return new(503, connected == null ? error.Message : Discard(connected));
        }
    }

    public async Task<Reply> Start(string body)
    {
        if (running) return new(409, "別のシナリオを実行中です。");
        running = true;
        Running?.Invoke(true);
        var reply = await Send("POST", "runs", body);
        if (reply.Status == 200)
        {
            // 応答を受け取った画面が、前の実行の記録を今回のものと取り違えないようにする。
            var started = await Send("GET", "runs/current", null) is { Status: 200, Text: var text } ? text : null;
            if (started != null) current = started;
            _ = Task.Run(() => Watch(started));
        }
        else Finish();
        return reply;
    }

    // 画面が問い合わせない間に exe が終了しても記録を残せるように、アプリが状態を受け取り続ける。
    private async Task Watch(string? started)
    {
        var last = started == null ? null : JsonNode.Parse(started);
        try
        {
            while (true)
            {
                var reply = await Send("GET", "runs/current", null);
                if (reply.Status != 200)
                {
                    if (last != null && !disposed) current = Abandon(last, reply.Text);
                    return;
                }
                last = JsonNode.Parse(reply.Text!)!;
                current = reply.Text;
                if (last["finishedAt"] != null) return;
                await Task.Delay(200);
            }
        }
        catch (ObjectDisposedException) { }
        finally { Finish(); }
    }

    private void Finish()
    {
        running = false;
        Running?.Invoke(false);
    }

    private string Abandon(JsonNode record, string? reason)
    {
        record["status"] = "エラー";
        record["failure"] = reason;
        record["waiting"] = null;
        record["paused"] = false;
        record["finishedAt"] = DateTimeOffset.Now;
        var text = record.ToJsonString(Indented);
        File.WriteAllText(Path.Combine(data, "runs", record["id"]!.GetValue<string>(), "record.json"), text);
        return text;
    }

    private async Task<Connected> Launch()
    {
        var name = "bizspec-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var info = new ProcessStartInfo(exe) { WorkingDirectory = data, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "connect", name, template }) info.ArgumentList.Add(argument);
        // 実行記録に残す（BizSpec.Testing の RunEnvironment.AppVersion）。
        info.Environment["BIZSPEC_APP_VERSION"] = typeof(TestProcess).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Process process;
        if (!File.Exists(exe))
        {
            pipe.Dispose();
            throw new InvalidOperationException($"テスト用プログラムがありません。ビルドしてから「結果を更新」を選択してください。\n{exe}");
        }
        try { process = Process.Start(info)!; }
        catch (Exception error)
        {
            pipe.Dispose();
            throw new InvalidOperationException($"テストを起動できませんでした。{exe}\n{error.Message}");
        }
        // 対象アプリと録画のプロセスも、同じジョブに入る。
        var job = CreateJobObject(IntPtr.Zero, null);
        AssignProcessToJobObject(job, process.Handle);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var started = new Connected(process, job, pipe, new(pipe, utf8), new(pipe, utf8));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var connecting = pipe.WaitForConnectionAsync(timeout.Token);
            if (await Task.WhenAny(connecting, process.WaitForExitAsync(timeout.Token)) != connecting) throw new EndOfStreamException();
            await connecting;
            var hello = JsonNode.Parse(await started.Reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException())!;
            var protocol = hello["protocol"]!.GetValue<int>();
            if (protocol == Protocol) return started;
            Discard(started);
            throw new InvalidOperationException(protocol < Protocol
                ? "テストプロジェクトが古いため実行できません。BizSpec.Testing を更新してください。"
                : "アプリが古いため実行できません。bizspec を更新してください。");
        }
        catch (Exception error) when (error is EndOfStreamException or OperationCanceledException)
        {
            throw new InvalidOperationException(Discard(started));
        }
    }

    // exe が終了したか応答しなくなった。残った対象アプリと録画も終わらせる。
    private string Discard(Connected ended)
    {
        connected = null;
        bool exited = ended.Process.WaitForExit(1000);
        var reason = exited
            ? $"テストのプログラムが途中で終了しました（終了コード {ended.Process.ExitCode}）。"
            : "テストのプログラムが応答しなくなったため、終了しました。";
        TerminateJobObject(ended.Job, 1);
        CloseHandle(ended.Job);
        ended.Pipe.Dispose();
        ended.Process.Dispose();
        return reason;
    }

    /// <summary>接続を切る。実行中なら、exe が中断と事後処理を済ませて記録を保存し、自分で終了する。</summary>
    public void Dispose()
    {
        disposed = true;
        connected?.Pipe.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(IntPtr job, uint code);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
