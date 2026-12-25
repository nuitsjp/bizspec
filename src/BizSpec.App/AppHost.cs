using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace BizSpec.App;

/// <summary>仕様書のサーバーに、アプリだけが使える実行の API を加える。</summary>
internal sealed class AppHost(TestProcess test, string runs)
{
    public const string Cookie = "bizspec-app";

    /// <summary>起動ごとに作る合言葉。アプリの画面だけが Cookie で送る。</summary>
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public void Map(WebApplication app)
    {
        var expected = Encoding.UTF8.GetBytes(Token);
        app.Use(async (context, next) =>
        {
            var actual = Encoding.UTF8.GetBytes(context.Request.Cookies[Cookie] ?? "");
            if (CryptographicOperations.FixedTimeEquals(actual, expected)) await next();
            else context.Response.StatusCode = StatusCodes.Status403Forbidden;
        });

        app.MapGet("/run", () => Results.Stream(
            typeof(AppHost).Assembly.GetManifestResourceStream("run.html")!, "text/html; charset=utf-8"));

        app.MapGet("/api/tests/runs/current", () => Answer(test.Current is { } record ? new(200, record) : new(204, null)));
        app.MapGet("/api/tests/{**path}", async (string path) => Answer(await test.Send("GET", path, null)));
        app.MapPost("/api/tests/{**path}", async (string path, HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            return Answer(path == "runs" ? await test.Start(body) : await test.Send("POST", path, body));
        });

        app.MapGet("/api/evidence/{run}/{file}", (string run, string file) =>
        {
            var type = Path.GetExtension(file) switch { ".png" => "image/png", ".webm" => "video/webm", _ => null };
            if (type == null || Path.GetFileName(run) != run || Path.GetFileName(file) != file) return Results.NotFound();
            var path = Path.GetFullPath(Path.Combine(runs, run, file));
            return path.StartsWith(runs + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path)
                ? Results.File(path, type, enableRangeProcessing: true)
                : Results.NotFound();
        });
    }

    private static IResult Answer(Reply reply) => reply.Text == null
        ? Results.StatusCode(reply.Status)
        : Results.Text(reply.Text, reply.Status == 200 ? "application/json" : "text/plain", Encoding.UTF8, reply.Status);
}
