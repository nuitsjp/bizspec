using System.Text;
using System.Text.Json;

namespace BizSpec;

/// <summary>アプリとテスト用 exe の両方に組み込む。名前付きパイプでは UTF-8 の JSON を1行ずつ送る。</summary>
internal static class TestProtocol
{
    // 送受信の形式を変えたら上げる。アプリは同じ番号のテストだけを実行する。
    public const int Version = 2;
    public const string AppVersion = "BIZSPEC_APP_VERSION";
    public static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public readonly record struct Hello(int Protocol);
    public readonly record struct Request(string Method, string Path, string? Body);
    public readonly record struct Reply(int Status, string? Text = null);

    public static string Encode<T>(T message) => JsonSerializer.Serialize(message, JsonSerializerOptions.Web);
    public static T Decode<T>(string line) where T : struct => JsonSerializer.Deserialize<T>(line, JsonSerializerOptions.Web);
}
