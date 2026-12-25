using System.Text.Encodings.Web;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace BizSpec.App;

/// <summary>
/// 仕様とテスト用プログラムのセット。製品のリポジトリーに置く .bizspec ファイルに、このファイルからの相対パスで書く。
/// </summary>
/// <param name="File">.bizspec ファイルのフルパス。</param>
/// <param name="Model">仕様（モデル）のフォルダーのフルパス。</param>
/// <param name="Tests">テスト用プログラムのフルパス。</param>
/// <param name="Product">製品名。モデルの bizspec.yaml の name を読み、ウィンドウを閉じるまで使う。</param>
internal sealed record SpecSet(string File, string Model, string Tests, string Product)
{
    private const string Manifest = "bizspec.yaml";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record Content(string? Model, string? Tests);

    public static SpecSet Read(string file)
    {
        if (!System.IO.File.Exists(file))
            throw new InvalidDataException($"セットのファイルが見つかりません。\n{file}\n移動した場合は「セットのファイルを開く…」で移動先を選択してください。使わない場合は「一覧から外す」を選択してください。");
        Content? content;
        try { content = JsonSerializer.Deserialize<Content>(System.IO.File.ReadAllBytes(file), Json); }
        catch (JsonException error) { throw new InvalidDataException($"セットのファイルを読み込めません。\n{file}\n{error.Message}"); }
        if (content is not { Model: { } model, Tests: { } tests })
            throw new InvalidDataException($"セットのファイルに model と tests を指定してください。\n{file}");
        var folder = Path.GetDirectoryName(file)!;
        return Create(file, Path.GetFullPath(model, folder), Path.GetFullPath(tests, folder));
    }

    public static SpecSet Create(string file, string model, string tests) => new(file, model, tests, ProductOf(model));

    public static string ProductOf(string model)
    {
        var manifest = Path.Combine(model, Manifest);
        if (!System.IO.File.Exists(manifest)) throw new InvalidDataException($"仕様が見つかりません。\n{manifest}");
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(System.IO.File.ReadAllText(manifest)));
            if (yaml.Documents is [{ RootNode: YamlMappingNode root }, ..] && root.Children.TryGetValue("name", out var name)
                && name is YamlScalarNode { Value: { } product } && !string.IsNullOrWhiteSpace(product)) return product;
        }
        catch (YamlException error) { throw new InvalidDataException($"仕様を読み込めません。\n{manifest}\n{error.Message}"); }
        throw new InvalidDataException($"仕様に製品名（name）を指定してください。\n{manifest}");
    }

    public void Write()
    {
        string Relative(string path) => Path.GetRelativePath(Path.GetDirectoryName(File)!, path).Replace('\\', '/');
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(new Content(Relative(Model), Relative(Tests)), Json) + "\n");
    }
}
