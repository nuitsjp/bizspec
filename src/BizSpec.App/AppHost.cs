using System.Security.Cryptography;
using System.Text;
using BizSpec.Cli;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Reply = BizSpec.TestProtocol.Reply;

namespace BizSpec.App;

/// <summary>仕様書のサーバーに、アプリだけが使えるテストと履歴の画面と API を加える。</summary>
/// <param name="locations">テストケース ID ごとの、仕様での分類。</param>
/// <param name="update">定義と結果を読み直す。引数は、テストの定義も受け取り直すか。失敗したら理由を返す。</param>
internal sealed class AppHost(TestProcess test, TestDefinitions definitions, ResultStore store,
    Func<IReadOnlyDictionary<string, TestLocation>> locations, Func<bool, string?> update)
{
    /// <summary>Cookie の名前。Cookie はポートでは分かれないので、同時に開いた別のセットの合言葉を上書きしないように名前を分ける。</summary>
    public static string CookieOf(int port) => "bizspec-app-" + port;

    /// <summary>起動ごとに作る合言葉。アプリの画面だけが Cookie で送る。</summary>
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private sealed record DeleteRequest(string[] Ids);

    private static string? ContentType(string file) => Path.GetExtension(file) switch
    {
        ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8",
        ".png" => "image/png", ".webm" => "video/webm", _ => null
    };

    public void Map(WebApplication app)
    {
        var expected = Encoding.UTF8.GetBytes(Token);
        app.Use(async (context, next) =>
        {
            var actual = Encoding.UTF8.GetBytes(context.Request.Cookies[CookieOf(context.Connection.LocalPort)] ?? "");
            if (CryptographicOperations.FixedTimeEquals(actual, expected)) await next();
            else context.Response.StatusCode = StatusCodes.Status403Forbidden;
        });

        static IResult Asset(string file) => typeof(AppHost).Assembly.GetManifestResourceStream("wwwroot." + file) is { } content
            ? Results.Stream(content, ContentType(file)) : Results.NotFound();
        app.MapGet("/run", () => Asset("run.html"));
        app.MapGet("/run/{file}", Asset);

        app.MapGet("/api/tests/runs/current", () => Answer(test.Current is { } record ? new(200, record) : new(204, null)));
        app.MapGet("/api/tests/{**path}", async (string path) => Answer(await test.Send("GET", path, null)));
        app.MapPost("/api/tests/{**path}", async (string path, HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var reply = path switch
            {
                "runs" => await test.Start(body),
                "settings" or "groups" => await test.SendChange(path, body),
                _ => await test.Send("POST", path, body)
            };
            // 実行設定はテスト定義に含まれるので、仕様書にも反映する。
            if (path == "settings" && reply.Status == 200) await Task.Run(() => update(true));
            return Answer(reply);
        });

        // テスト ID ごとの分類と、仕様書へのリンク。
        app.MapGet("/api/cases", () =>
        {
            var found = locations();
            return definitions.Tests.Where(t => found.ContainsKey(t.CaseId)).ToDictionary(t => t.Id, t => found[t.CaseId]);
        });
        app.MapGet("/api/records", () => store.History());
        app.MapPost("/api/records/delete", async (DeleteRequest request) =>
        {
            try { await Task.Run(() => store.Delete(request.Ids)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Results.Text("記録を削除できませんでした。" + error.Message, "text/plain", Encoding.UTF8, 500);
            }
            finally { await Task.Run(() => update(false)); }
            return Results.Ok();
        });
        app.MapGet("/api/records/{id}", (string id) =>
            store.Read(id) is { } record ? Results.Text(record, "application/json", Encoding.UTF8) : Results.NotFound("この記録は削除されています。"));
        app.MapGet("/api/evidence/{run}/{file}", (string run, string file) =>
            Path.GetFileName(file) == file && ContentType(file) is { } type && store.Open(run, file) is { } content
                ? Results.File(content, type, enableRangeProcessing: true) : Results.NotFound());
    }

    private static IResult Answer(Reply reply) => reply.Text == null
        ? Results.StatusCode(reply.Status)
        : Results.Text(reply.Text, reply.Status == 200 ? "application/json" : "text/plain", Encoding.UTF8, reply.Status);
}
