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
    Dictionary<string, NodeLayoutUpdate> Nodes,
    bool Reset = false,
    string? ExpectedVersion = null);

public sealed record NodeLayoutUpdate(double X, double Y, double? W = null, double? H = null);

public sealed record LayoutWriteResult(bool Success, string? ErrorMessage = null, bool IsConflict = false);

/// <summary>
/// layouts/class-diagram.yaml に対して、既存の edges / inheritances / 他ビュー・コメントを保ったまま
/// 指定ビューのノード座標を更新（またはビューをリセット）して書き出す。
/// </summary>
public sealed class ClassDiagramLayoutPatcher
{
    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    public LayoutWriteResult ApplyUpdate(string modelRootDir, ClassDiagramLayoutUpdateRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.View) || req.Nodes is null)
        {
            return new LayoutWriteResult(false, "ビュー名が空です。");
        }

        var fullRoot = Path.GetFullPath(modelRootDir);
        var layoutPath = Path.Combine(fullRoot, "layouts", "class-diagram.yaml");
        var original = File.Exists(layoutPath) ? File.ReadAllText(layoutPath) : null;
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
        if (req.Nodes.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null ||
            !double.IsFinite(p.Value.X) || !double.IsFinite(p.Value.Y) ||
            (p.Value.W.HasValue && (!double.IsFinite(p.Value.W.Value) || p.Value.W.Value <= 0)) ||
            (p.Value.H.HasValue && (!double.IsFinite(p.Value.H.Value) || p.Value.H.Value <= 0))))
            return new LayoutWriteResult(false, "座標は有限の数値、幅と高さは正の数値で指定してください。");

        ClassDiagramLayout layout;
        if (original is not null)
        {
            try
            {
                layout = _deserializer.Deserialize<ClassDiagramLayout>(original) ?? new ClassDiagramLayout();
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

            foreach (var (id, pos) in req.Nodes)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                var existingNode = view.Nodes.GetValueOrDefault(id);
                view.Nodes[id] = new NodeLayout
                {
                    X = Math.Round(pos.X),
                    Y = Math.Round(pos.Y),
                    W = pos.W.HasValue ? Math.Round(pos.W.Value) : existingNode?.W,
                    H = pos.H.HasValue ? Math.Round(pos.H.Value) : existingNode?.H,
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
                foreach (var (id, _) in req.Nodes)
                {
                    var node = layout.Views[req.View].Nodes[id];
                    if (existingKeys.Contains(id) && existingViewNodes.TryGetValue(id, out var prev))
                    {
                        // Patch only changed scalar fields individually so comments survive and unchanged nodes stay untouched.
                        if (prev.X != node.X)
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "x"],
                                node.X.ToString(CultureInfo.InvariantCulture));
                        if (prev.Y != node.Y)
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "y"],
                                node.Y.ToString(CultureInfo.InvariantCulture));
                        if (node.W.HasValue && prev.W != node.W)
                            serialized = YamlMappingPatcher.Set(serialized, ["views", req.View, "nodes", id, "w"],
                                node.W.Value.ToString(CultureInfo.InvariantCulture));
                        if (node.H.HasValue && prev.H != node.H)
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
            var verified = _deserializer.Deserialize<ClassDiagramLayout>(serialized);
            if (verified is null)
            {
                return new LayoutWriteResult(false, "書き出し前検証に失敗しました: レイアウトが空として解析されました。");
            }
        }
        catch (Exception ex)
        {
            return new LayoutWriteResult(false, $"書き出し前検証に失敗しました: {ex.Message}");
        }

        var (saveError, isConflict) = FileRevision.Commit(layoutPath, req.ExpectedVersion, serialized);
        return new LayoutWriteResult(saveError is null, saveError, isConflict);
    }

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
