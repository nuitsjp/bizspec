using System.Globalization;
using System.Text.Json;
using BizSpec.Core.Loading;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace BizSpec.Core.Editing;

public sealed record ClassDiagramLayoutUpdateRequest(
    string View,
    Dictionary<string, NodeLayoutUpdate>? Nodes,
    bool Reset = false,
    string? ExpectedVersion = null);

public sealed record NodeLayoutUpdate(double X, double Y, double? W = null, double? H = null);

public sealed record LayoutWriteResult(bool Success, string? ErrorMessage = null, bool IsConflict = false, string? NewVersion = null);

/// <summary>
/// layouts/class-diagram.yaml に対して、既存の edges / inheritances / 他ビュー・コメントを保ったまま
/// 指定ビューのノード座標を更新（またはビューをリセット）して書き出す。
/// </summary>
public sealed class ClassDiagramLayoutPatcher
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    public LayoutWriteResult ApplyUpdate(string modelRootDir, ClassDiagramLayoutUpdateRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.View))
        {
            return new LayoutWriteResult(false, "ビュー名が空です。");
        }
        var nodesInput = req.Nodes;
        if (!req.Reset && nodesInput is null)
        {
            return new LayoutWriteResult(false, "ノード配置情報が指定されていません。");
        }
        nodesInput ??= [];

        var fullRoot = Path.GetFullPath(modelRootDir);
        var layoutPath = Path.Combine(fullRoot, "layouts", "class-diagram.yaml");
        if (!FileRevision.TryReadText(layoutPath, out var original, out var readError))
        {
            return new LayoutWriteResult(false, readError);
        }
        var version = original is null ? FileRevision.Missing : FileRevision.Hash(original);
        if (req.ExpectedVersion is null || req.ExpectedVersion != version)
            return new LayoutWriteResult(false, "外部で配置ファイルが変更されています。再読み込みして変更内容を確認してください。", IsConflict: true);
        if (original is not null)
        {
            var existingErrors = YamlSchemaValidator.Validate("layouts/class-diagram.yaml", original)
                .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (existingErrors.Count > 0)
                return new LayoutWriteResult(false, string.Join("\n", existingErrors.Select(d => d.Message)));
        }
        if (nodesInput.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null ||
            !double.IsFinite(p.Value.X) || !double.IsFinite(p.Value.Y) ||
            (p.Value.W.HasValue && (!double.IsFinite(p.Value.W.Value) || p.Value.W.Value <= 0)) ||
            (p.Value.H.HasValue && (!double.IsFinite(p.Value.H.Value) || p.Value.H.Value <= 0))))
            return new LayoutWriteResult(false, "座標は有限の数値、幅と高さは正の数値で指定してください。");

        // レイアウトファイル未存在時のリセットまたは空ノード更新では空ファイルを作成しない
        if (original is null && (req.Reset || nodesInput.Count == 0))
        {
            return new LayoutWriteResult(true, NewVersion: FileRevision.Missing);
        }

        ClassDiagramLayout layout;
        if (original is not null)
        {
            try
            {
                layout = Deserializer.Deserialize<ClassDiagramLayout>(original) ?? new ClassDiagramLayout();
            }
            catch (Exception ex)
            {
                return new LayoutWriteResult(false, $"既存レイアウトの読み込みに失敗しました: {ex.Message}");
            }
        }
        else
        {
            layout = new ClassDiagramLayout();
        }

        var existingViewNodes = layout.Views.TryGetValue(req.View, out var existingView)
            ? existingView.Nodes.ToDictionary(
                p => p.Key,
                p => new NodeLayout { X = p.Value.X, Y = p.Value.Y, W = p.Value.W, H = p.Value.H },
                StringComparer.Ordinal)
            : new Dictionary<string, NodeLayout>(StringComparer.Ordinal);

        if (req.Reset)
        {
            layout.Views.Remove(req.View);
        }
        else
        {
            if (!layout.Views.TryGetValue(req.View, out var view))
            {
                view = new ClassDiagramViewLayout();
                layout.Views[req.View] = view;
            }

            foreach (var (id, pos) in nodesInput)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                var existingNode = view.Nodes.GetValueOrDefault(id);
                view.Nodes[id] = new NodeLayout
                {
                    X = NormalizeCoord(pos.X),
                    Y = NormalizeCoord(pos.Y),
                    W = pos.W.HasValue ? NormalizeSize(pos.W.Value) : existingNode?.W,
                    H = pos.H.HasValue ? NormalizeSize(pos.H.Value) : existingNode?.H,
                };
            }
        }

        var serialized = original ?? "views: {}\n";
        try
        {
            if (req.Reset)
            {
                serialized = YamlMappingPatcher.Set(serialized, ["views", req.View], null);
            }
            else
            {
                var existingKeys = ReadExistingNodeKeys(serialized, req.View);
                foreach (var (id, _) in nodesInput)
                {
                    var node = layout.Views[req.View].Nodes[id];
                    if (existingKeys.Contains(id) && existingViewNodes.TryGetValue(id, out var prev))
                    {
                        // Patch only changed scalar fields individually so comments and untouched decimal coords survive.
                        if (NormalizeCoord(prev.X) != node.X)
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "x"],
                                node.X.ToString(CultureInfo.InvariantCulture));
                        if (NormalizeCoord(prev.Y) != node.Y)
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "y"],
                                node.Y.ToString(CultureInfo.InvariantCulture));
                        if (node.W.HasValue && (!prev.W.HasValue || NormalizeSize(prev.W.Value) != node.W.Value))
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "w"],
                                node.W.Value.ToString(CultureInfo.InvariantCulture));
                        if (node.H.HasValue && (!prev.H.HasValue || NormalizeSize(prev.H.Value) != node.H.Value))
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "h"],
                                node.H.Value.ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        var values = new Dictionary<string, double> { ["x"] = node.X, ["y"] = node.Y };
                        if (node.W.HasValue) values["w"] = node.W.Value;
                        if (node.H.HasValue) values["h"] = node.H.Value;
                        serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id], JsonSerializer.Serialize(values));
                        existingKeys.Add(id);
                    }
                }
            }
            var errors = YamlSchemaValidator.Validate("layouts/class-diagram.yaml", serialized)
                .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0)
                return new LayoutWriteResult(false, string.Join("\n", errors.Select(d => d.Message)));
            var verified = Deserializer.Deserialize<ClassDiagramLayout>(serialized);
            if (verified is null)
            {
                return new LayoutWriteResult(false, "書き出し前検証に失敗しました: レイアウトが空として解析されました。");
            }
        }
        catch (Exception ex)
        {
            return new LayoutWriteResult(false, $"書き出し前検証に失敗しました: {ex.Message}");
        }

        if (original is not null && string.Equals(serialized, original, StringComparison.Ordinal))
        {
            return new LayoutWriteResult(true, NewVersion: version);
        }

        var (saveError, isConflict, newVersion) = FileRevision.Commit(layoutPath, req.ExpectedVersion, serialized);
        return new LayoutWriteResult(saveError is null, saveError, isConflict, newVersion);
    }

    private static double NormalizeCoord(double value)
    {
        var rounded = Math.Round(value);
        return rounded == 0 ? 0.0 : rounded;
    }

    private static double NormalizeSize(double value) => Math.Max(1.0, Math.Round(value));

    private static HashSet<string> ReadExistingNodeKeys(string yaml, string viewKey)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return keys;
        if (root.Children.TryGetValue(new YamlScalarNode("views"), out var viewsNode)
            && viewsNode is YamlMappingNode views
            && views.Children.TryGetValue(new YamlScalarNode(viewKey), out var viewNode)
            && viewNode is YamlMappingNode viewMap
            && viewMap.Children.TryGetValue(new YamlScalarNode("nodes"), out var nodesNode)
            && nodesNode is YamlMappingNode nodesMap)
        {
            foreach (var key in nodesMap.Children.Keys)
            {
                if (key is YamlScalarNode s && s.Value is not null)
                    keys.Add(s.Value);
            }
        }
        return keys;
    }
}
