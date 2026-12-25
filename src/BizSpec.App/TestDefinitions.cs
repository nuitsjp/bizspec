using System.Text.Json;
using BizSpec.Core.Validation;

namespace BizSpec.App;

/// <summary>
/// テスト用 exe から、モデルに対応する具体的なテスト定義を受け取る。仕様書のサーバーがモデルを読み込むたびに呼び出す。
/// ひな形が同じ間は、受け取った定義を使い回す。
/// </summary>
internal sealed class TestDefinitions(TestProcess test, string file)
{
    private byte[]? template;
    private bool stale = true;

    /// <summary>製品名。結果の保存先のフォルダー名に使う。</summary>
    public string Product { get; private set; } = "";
    public ConcreteTest[] Tests { get; private set; } = [];

    /// <summary>テスト用 exe を作り直した場合に備えて、次の読み込みで定義を受け取り直す。</summary>
    public void Refresh() => stale = true;

    /// <returns>定義のファイル。モデルに対応していないテストプロジェクトでは null。</returns>
    public string? Describe(string product, byte[] current)
    {
        Product = product;
        bool same = template != null && current.AsSpan().SequenceEqual(template);
        if (stale || !same)
        {
            var reply = Task.Run(() => test.Describe(current)).GetAwaiter().GetResult();
            // 実行中は exe を起動し直せない。終わってから受け取り直す。
            if (reply.Status == 409 && same) return Current();
            if (reply.Status is not (200 or 404))
                throw new InvalidDataException(reply.Status == 409 ? "テストの実行が終わると、変更後の仕様で結果を表示します。" : reply.Text);
            template = current;
            stale = false;
            Tests = reply.Status == 200 ? JsonSerializer.Deserialize<ConcreteTest[]>(reply.Text!)! : [];
            if (Tests.Length > 0) File.WriteAllText(file, reply.Text);
        }
        return Current();
    }

    private string? Current() => Tests.Length > 0 ? file : null;
}
