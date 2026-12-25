using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace BizSpec.Testing;

/// <summary>
/// アプリが作った名前付きパイプに接続し、画面からの要求に応える。1行に1件の JSON を送受信する。
/// 接続が切れたら実行を中断し、事後処理を終えてから戻る。
/// </summary>
internal static class Connection
{
    /// <summary>送受信の形式を変えたら上げる。アプリは同じ番号のテストだけを実行する。</summary>
    private const int Protocol = 1;

    public static int Serve(IStudio studio, string title, string pipeName, Func<string>? definitions)
    {
        using var idle = new ManualResetEventSlim(true);
        studio.Running += running => { if (running) idle.Reset(); else idle.Set(); };

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        pipe.Connect(10_000);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var reader = new StreamReader(pipe, utf8);
        var writer = new StreamWriter(pipe, utf8) { AutoFlush = true };
        try
        {
            writer.WriteLine(JsonSerializer.Serialize(new { protocol = Protocol, title }, JsonSerializerOptions.Web));
            while (reader.ReadLine() is { } line)
            {
                Reply reply;
                try
                {
                    var request = JsonSerializer.Deserialize<Request>(line, JsonSerializerOptions.Web)!;
                    reply = request is { Method: "GET", Path: "definitions" }
                        ? definitions == null ? new(404) : new(200, definitions())
                        : studio.Handle(request.Method, request.Path, request.Body);
                }
                catch (Exception error) { reply = new(500, error.Message); }
                writer.WriteLine(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
            }
        }
        catch (IOException) { }

        studio.Stop();
        while (studio.IsRunning) Thread.Sleep(50);
        idle.Wait();
        return 0;
    }

    private sealed record Request(string Method, string Path, string? Body);
}
