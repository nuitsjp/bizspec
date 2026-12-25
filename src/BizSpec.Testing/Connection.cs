using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace BizSpec.Testing;

/// <summary>
/// アプリが作った名前付きパイプに接続し、アプリからの要求に応える。1行に1件の JSON を送受信する。
/// 接続が切れたら実行を中断し、事後処理を終えてから戻る。
/// </summary>
internal static class Connection
{
    /// <summary>送受信の形式を変えたら上げる。アプリは同じ番号のテストだけを実行する。</summary>
    private const int Protocol = 2;

    public static int Serve<TSystem>(TestService<TSystem> service, string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        pipe.Connect(10_000);
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var reader = new StreamReader(pipe, utf8);
        var writer = new StreamWriter(pipe, utf8) { AutoFlush = true };
        try
        {
            writer.WriteLine(JsonSerializer.Serialize(new { protocol = Protocol }, JsonSerializerOptions.Web));
            while (reader.ReadLine() is { } line)
            {
                Reply reply;
                try
                {
                    var request = JsonSerializer.Deserialize<Request>(line, JsonSerializerOptions.Web)!;
                    reply = service.Handle(request.Method, request.Path, request.Body);
                }
                catch (Exception error) { reply = new(500, error.Message); }
                writer.WriteLine(JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));
            }
        }
        catch (IOException) { }
        service.Finish();
        return 0;
    }

    private sealed record Request(string Method, string Path, string? Body);
}
