using System.Globalization;
using System.Text;
using BizSpec.Core.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace BizSpec.Core.Editing;

public sealed record ClassDiagramLayoutUpdateRequest(
    string View,
    Dictionary<string, NodeLayoutUpdate> Nodes,
    bool Reset = false);

public sealed record NodeLayoutUpdate(double X, double Y, double? W = null, double? H = null);

public sealed record LayoutWriteResult(bool Success, string? ErrorMessage = null);

/// <summary>
/// layouts/class-diagram.yaml に対して、既存の edges / inheritances / 他ビューを保ったまま
/// 指定ビューのノード座標を更新（またはビューをリセット）して書き出す。
/// </summary>
public sealed class ClassDiagramLayoutPatcher
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    public LayoutWriteResult ApplyUpdate(string modelRootDir, ClassDiagramLayoutUpdateRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.View))
        {
            return new LayoutWriteResult(false, "ビュー名が空です。");
        }

        var fullRoot = Path.GetFullPath(modelRootDir);
        var layoutPath = Path.Combine(fullRoot, "layouts", "class-diagram.yaml");

        ClassDiagramLayout layout;
        if (File.Exists(layoutPath))
        {
            try
            {
                var existing = File.ReadAllText(layoutPath);
                layout = _deserializer.Deserialize<ClassDiagramLayout>(existing) ?? new ClassDiagramLayout();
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

        var serialized = SerializeLayout(layout);
        try
        {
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

        var dir = Path.GetDirectoryName(layoutPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(layoutPath, serialized, Utf8NoBom);
        return new LayoutWriteResult(true);
    }

    public static string SerializeLayout(ClassDiagramLayout layout)
    {
        var sb = new StringBuilder();
        sb.Append("# クラス図の手動レイアウト定義（論理モデル SSOT から分離されたビュー設定）\n");
        sb.Append("views:\n");
        if (layout.Views.Count == 0)
        {
            sb.Append("  {}\n");
            return sb.ToString();
        }

        foreach (var (viewKey, view) in layout.Views)
        {
            sb.Append($"  {QuoteKey(viewKey)}:\n");

            if (view.Bands.Count > 0)
            {
                sb.Append("    bands:\n");
                foreach (var (bKey, b) in view.Bands)
                {
                    sb.Append($"      {QuoteKey(bKey)}: {{ x: {N(b.X)}, y: {N(b.Y)}, w: {N(b.W)}, h: {N(b.H)} }}\n");
                }
            }

            if (view.Nodes.Count > 0)
            {
                sb.Append("    nodes:\n");
                foreach (var (id, n) in view.Nodes)
                {
                    var parts = new List<string> { $"x: {N(n.X)}", $"y: {N(n.Y)}" };
                    if (n.W.HasValue) parts.Add($"w: {N(n.W.Value)}");
                    if (n.H.HasValue) parts.Add($"h: {N(n.H.Value)}");
                    sb.Append($"      {QuoteKey(id)}: {{ {string.Join(", ", parts)} }}\n");
                }
            }

            if (view.Inheritances.Count > 0)
            {
                sb.Append("    inheritances:\n");
                foreach (var (pid, inh) in view.Inheritances)
                {
                    sb.Append($"      {QuoteKey(pid)}:\n");
                    if (!string.IsNullOrWhiteSpace(inh.Side)) sb.Append($"        side: {QuoteScalar(inh.Side)}\n");
                    if (inh.Anchor.HasValue) sb.Append($"        anchor: {N(inh.Anchor.Value)}\n");
                    if (inh.Bus.HasValue) sb.Append($"        bus: {N(inh.Bus.Value)}\n");
                    if (inh.BusX.HasValue) sb.Append($"        bus_x: {N(inh.BusX.Value)}\n");
                    if (!string.IsNullOrWhiteSpace(inh.ChildSide)) sb.Append($"        child_side: {QuoteScalar(inh.ChildSide)}\n");
                    if (inh.ChildSides is { Count: > 0 })
                    {
                        sb.Append("        child_sides:\n");
                        foreach (var (ck, cv) in inh.ChildSides) sb.Append($"          {QuoteKey(ck)}: {QuoteScalar(cv)}\n");
                    }
                    if (inh.ChildAnchors is { Count: > 0 })
                    {
                        sb.Append("        child_anchors:\n");
                        foreach (var (ck, cv) in inh.ChildAnchors) sb.Append($"          {QuoteKey(ck)}: {N(cv)}\n");
                    }
                    if (!string.IsNullOrWhiteSpace(inh.Label)) sb.Append($"        label: {QuoteScalar(inh.Label)}\n");
                    if (inh.LabelPos is { Count: 2 }) sb.Append($"        label_pos: [{N(inh.LabelPos[0])}, {N(inh.LabelPos[1])}]\n");
                }
            }

            if (view.Edges.Count > 0)
            {
                sb.Append("    edges:\n");
                foreach (var e in view.Edges)
                {
                    sb.Append($"      - from: {QuoteScalar(e.From)}\n");
                    sb.Append($"        to: {QuoteScalar(e.To)}\n");
                    if (!string.IsNullOrWhiteSpace(e.Label)) sb.Append($"        label: {QuoteScalar(e.Label)}\n");
                    if (!string.IsNullOrWhiteSpace(e.FromSide)) sb.Append($"        from_side: {QuoteScalar(e.FromSide)}\n");
                    if (!string.IsNullOrWhiteSpace(e.ToSide)) sb.Append($"        to_side: {QuoteScalar(e.ToSide)}\n");
                    if (e.FromPos.HasValue) sb.Append($"        from_pos: {N(e.FromPos.Value)}\n");
                    if (e.ToPos.HasValue) sb.Append($"        to_pos: {N(e.ToPos.Value)}\n");
                    if (e.Points.Count > 0)
                    {
                        var pts = string.Join(", ", e.Points.Where(p => p.Count >= 2).Select(p => $"[{N(p[0])}, {N(p[1])}]"));
                        sb.Append($"        points: [{pts}]\n");
                    }
                    if (e.LabelPos is { Count: 2 }) sb.Append($"        label_pos: [{N(e.LabelPos[0])}, {N(e.LabelPos[1])}]\n");
                    if (e.Hide) sb.Append("        hide: true\n");
                }
            }
        }

        return sb.ToString();
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string QuoteKey(string key) =>
        key.Length > 0 && IsSafeUnquotedToken(key)
            ? key
            : DoubleQuoteYaml(key);

    private static string QuoteScalar(string val) =>
        val.Length > 0 && IsSafeUnquotedToken(val)
            ? val
            : DoubleQuoteYaml(val);

    private static bool IsSafeUnquotedToken(string s) =>
        s.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '-' or '_')
        && !s.Equals("true", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("false", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("null", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("yes", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("no", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("on", StringComparison.OrdinalIgnoreCase)
        && !s.Equals("off", StringComparison.OrdinalIgnoreCase);

    private static string DoubleQuoteYaml(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (char.IsControl(ch))
                    {
                        sb.Append($"\\u{(int)ch:X4}");
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
