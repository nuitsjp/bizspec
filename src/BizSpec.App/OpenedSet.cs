using System.Text.Json;
using BizSpec.Cli;

namespace BizSpec.App;

/// <summary>開いているセット。仕様書のサーバー、テスト用プログラム、結果の保存をまとめて持ち、ウィンドウを閉じたら破棄する。</summary>
internal sealed class OpenedSet : IAsyncDisposable
{
    private readonly FileStream held;
    private readonly TestDefinitions definitions;
    private readonly BizSpecDevServer server;
    private readonly Lock updating = new();

    public SpecSet Set { get; }
    public TestProcess Test { get; }
    public ResultStore Store { get; }
    public string Url => server.Url;
    public string Token { get; }

    /// <summary>テスト用プログラムから定義を受け取れなかった理由。受け取れていれば null。</summary>
    public string? Failure => definitions.Failure;

    /// <summary>仕様を読み込み、テスト用プログラムを起動して定義を受け取る。時間がかかるので、画面とは別のスレッドで呼ぶ。</summary>
    /// <param name="held">このセットの鍵。破棄するときに手放す。</param>
    public OpenedSet(SpecSet set, UserData user, FileStream held)
    {
        this.held = held;
        Set = set;
        // 実行中の記録は手元に置く。リポジトリーには書き込まない。
        var data = user.FolderOf(set.File);
        Test = new TestProcess(set.Tests, data);
        definitions = new TestDefinitions(Test, Path.Combine(data, "definitions.json"));
        Store = new ResultStore(data, set.Product, user, definitions);
        var host = new AppHost(Test, definitions, Store, () => server!.TestLocations(), Update);
        Token = host.Token;
        server = new BizSpecDevServer(set.Model, results: Store.Latest, extend: host.Map, describe: definitions.Describe, testPage: "/run#");
        server.StartAsync().GetAwaiter().GetResult();
    }

    /// <summary>定義と結果を読み直す。保存できなかった記録は手元に残り、次の更新で保存する。</summary>
    /// <param name="rebuilt">テストの定義も受け取り直すか。</param>
    /// <returns>失敗した理由。</returns>
    public string? Update(bool rebuilt)
    {
        lock (updating)
        {
            if (rebuilt)
            {
                definitions.Refresh();
                server.ReloadAndNotify();
            }
            try
            {
                if (Store.Update()) server.ReloadAndNotify();
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return error.Message;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await server.DisposeAsync();
        Test.Dispose();
        held.Dispose();
    }
}
