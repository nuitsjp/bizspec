using System.IO.Pipes;
using static BizSpec.TestProtocol;

namespace BizSpec.Testing;

/// <summary>
/// アプリが作った名前付きパイプに接続し、アプリからの要求に応える。1行に1件の JSON を送受信する。
/// 接続が切れたら実行を中断し、事後処理を終えてから戻る。
/// </summary>
internal static class Connection
{
    public static int Serve<TSystem>(TestService<TSystem> service, string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        pipe.Connect(10_000);
        var reader = new StreamReader(pipe, Utf8);
        var writer = new StreamWriter(pipe, Utf8) { AutoFlush = true };
        try
        {
            writer.WriteLine(Encode(new Hello(TestProtocol.Version)));
            while (reader.ReadLine() is { } line)
            {
                Reply reply;
                try
                {
                    var request = Decode<Request>(line);
                    reply = service.Handle(request.Method, request.Path, request.Body);
                }
                catch (Exception error) { reply = new(500, error.Message); }
                writer.WriteLine(Encode(reply));
            }
        }
        catch (IOException) { }
        service.Finish();
        return 0;
    }
}
