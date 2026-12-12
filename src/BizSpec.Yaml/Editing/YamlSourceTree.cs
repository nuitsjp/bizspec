using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace BizSpec.Yaml.Editing;

internal abstract class YamlSourceNode
{
    public int StartIndex { get; init; }
    public int EndIndex { get; set; }
    public int StartColumn { get; init; }
    public string? Anchor { get; init; }
    public string? Tag { get; init; }
    public int AnchorTokenStart { get; init; } = -1;
}

internal sealed class YamlSourceScalar : YamlSourceNode
{
    public required string Value { get; init; }
    public required ScalarStyle Style { get; init; }
}

internal sealed class YamlSourceMapping : YamlSourceNode
{
    public required MappingStyle Style { get; init; }
    public List<(YamlSourceNode Key, YamlSourceNode Value)> Entries { get; } = [];
}

internal sealed class YamlSourceSequence : YamlSourceNode
{
    public required SequenceStyle Style { get; init; }
    public List<YamlSourceNode> Items { get; } = [];
}

internal sealed class YamlSourceAlias : YamlSourceNode
{
    public required YamlSourceNode Target { get; init; }
}

internal sealed class YamlSourceDocument
{
    public required YamlSourceNode Root { get; init; }
    public required List<YamlSourceAlias> Aliases { get; init; }
}

internal sealed record YamlResolveResult(
    YamlSourceNode? Target,
    YamlSourceNode? Parent,
    YamlSourceAlias? FirstAlias,
    IReadOnlyList<string> RemainingAfterAlias,
    IReadOnlyList<YamlSourceNode> Ancestors,
    string? Error);

/// <summary>
/// YamlDotNet のイベントストリームから、アンカー・エイリアス・タグのソース位置を保持した構文ツリーを構築する。
/// </summary>
internal static partial class YamlSourceTree
{
    public static string DetectNewline(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    public static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n").Replace('\r', '\n');

    public static YamlSourceDocument Parse(string yamlText)
    {
        var parser = new Parser(new StringReader(yamlText));
        var anchors = new Dictionary<string, YamlSourceNode>(StringComparer.Ordinal);
        var aliases = new List<YamlSourceAlias>();

        if (!parser.MoveNext() || parser.Current is not StreamStart)
            throw new InvalidOperationException("YAML ストリームの開始を解析できませんでした。");
        if (!parser.MoveNext() || parser.Current is StreamEnd)
            throw new InvalidOperationException("YAML ドキュメントが空です。");
        if (parser.Current is not DocumentStart)
            throw new InvalidOperationException("YAML ドキュメントの開始を解析できませんでした。");
        if (!parser.MoveNext())
            throw new InvalidOperationException("YAML ドキュメントのルートノードがありません。");

        var root = ReadNode(parser, yamlText, anchors, aliases);

        if (parser.MoveNext() && parser.Current is DocumentEnd)
        {
            if (parser.MoveNext() && parser.Current is not StreamEnd)
                throw new InvalidOperationException("YAML ファイルにはちょうど 1 つのドキュメントが必要です。");
        }

        return new YamlSourceDocument
        {
            Root = root,
            Aliases = aliases,
        };
    }

    private static YamlSourceNode ReadNode(
        IParser parser,
        string yamlText,
        Dictionary<string, YamlSourceNode> anchors,
        List<YamlSourceAlias> aliases)
    {
        var ev = parser.Current ?? throw new InvalidOperationException("YAML ノードの解析が途中で終了しました。");

        if (ev is AnchorAlias aliasEv)
        {
            var aliasName = aliasEv.Value.Value;
            if (!anchors.TryGetValue(aliasName, out var target))
                throw new YamlException(aliasEv.Start, aliasEv.End, $"未定義のアンカー '*{aliasName}' を参照しています。");
            var aliasNode = new YamlSourceAlias
            {
                StartIndex = (int)aliasEv.Start.Index,
                EndIndex = (int)aliasEv.End.Index,
                StartColumn = (int)aliasEv.Start.Column,
                Target = target,
            };
            aliases.Add(aliasNode);
            return aliasNode;
        }

        if (ev is NodeEvent nodeEv)
        {
            var anchor = nodeEv.Anchor.IsEmpty ? null : nodeEv.Anchor.Value;
            var tag = nodeEv.Tag.IsEmpty ? null : nodeEv.Tag.Value;
            var startIdx = (int)nodeEv.Start.Index;
            var endIdx = (int)nodeEv.End.Index;
            var startCol = (int)nodeEv.Start.Column;
            var ancStart = LocateAnchorToken(yamlText, startIdx, anchor);

            if (ev is Scalar scalarEv)
            {
                var node = new YamlSourceScalar
                {
                    StartIndex = startIdx,
                    EndIndex = endIdx,
                    StartColumn = startCol,
                    Anchor = anchor,
                    Tag = tag,
                    AnchorTokenStart = ancStart,
                    Value = scalarEv.Value,
                    Style = scalarEv.Style,
                };
                if (anchor is not null) anchors[anchor] = node;
                return node;
            }

            if (ev is MappingStart mapEv)
            {
                var map = new YamlSourceMapping
                {
                    StartIndex = startIdx,
                    EndIndex = endIdx,
                    StartColumn = startCol,
                    Anchor = anchor,
                    Tag = tag,
                    AnchorTokenStart = ancStart,
                    Style = mapEv.Style,
                };
                if (anchor is not null) anchors[anchor] = map;

                while (parser.MoveNext())
                {
                    if (parser.Current is MappingEnd endEv)
                    {
                        map.EndIndex = (int)endEv.End.Index;
                        break;
                    }
                    var key = ReadNode(parser, yamlText, anchors, aliases);
                    if (!parser.MoveNext())
                        throw new InvalidOperationException("YAML マッピングの値が不足しています。");
                    var val = ReadNode(parser, yamlText, anchors, aliases);
                    map.Entries.Add((key, val));
                }
                return map;
            }

            if (ev is SequenceStart seqEv)
            {
                var seq = new YamlSourceSequence
                {
                    StartIndex = startIdx,
                    EndIndex = endIdx,
                    StartColumn = startCol,
                    Anchor = anchor,
                    Tag = tag,
                    AnchorTokenStart = ancStart,
                    Style = seqEv.Style,
                };
                if (anchor is not null) anchors[anchor] = seq;

                while (parser.MoveNext())
                {
                    if (parser.Current is SequenceEnd endEv)
                    {
                        seq.EndIndex = (int)endEv.End.Index;
                        break;
                    }
                    seq.Items.Add(ReadNode(parser, yamlText, anchors, aliases));
                }
                return seq;
            }
        }

        throw new InvalidOperationException($"想定外の YAML イベントです: {ev.GetType().Name}");
    }

    private static int LocateAnchorToken(string yamlText, int nodeStart, string? anchor)
    {
        if (string.IsNullOrEmpty(anchor)) return -1;
        var token = "&" + anchor;
        var limit = Math.Clamp(nodeStart, 0, yamlText.Length);

        // YamlDotNet の Start.Index がアンカー直前を指す場合と値先頭を指す場合の双方に対応
        if (limit + token.Length <= yamlText.Length
            && string.Compare(yamlText, limit, token, 0, token.Length, StringComparison.Ordinal) == 0
            && (limit + token.Length == yamlText.Length || IsYamlTokenDelimiter(yamlText[limit + token.Length])))
        {
            return limit;
        }

        var pos = limit;
        while (pos > 0)
        {
            var idx = yamlText.LastIndexOf(token, pos - 1, pos, StringComparison.Ordinal);
            if (idx < 0) break;
            var after = idx + token.Length;
            var okBefore = idx == 0 || IsYamlTokenDelimiter(yamlText[idx - 1]) || yamlText[idx - 1] is ':' or '[' or '{' or ',' or '-';
            var okAfter = after == yamlText.Length || IsYamlTokenDelimiter(yamlText[after]);
            if (okBefore && okAfter)
                return idx;
            pos = idx;
        }
        return -1;
    }

    private static bool IsYamlTokenDelimiter(char c) =>
        char.IsWhiteSpace(c) || c is ',' or ']' or '}' or '#' or '\r' or '\n';

    public static YamlSourceNode Unwrap(YamlSourceNode node)
    {
        var seen = new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance);
        var cur = node;
        while (cur is YamlSourceAlias alias)
        {
            if (!seen.Add(cur))
                throw new InvalidOperationException("循環参照する YAML エイリアスは編集できません。");
            cur = alias.Target;
        }
        return cur;
    }

    public static YamlResolveResult Resolve(YamlSourceNode root, IReadOnlyList<string> segments)
    {
        var ancestors = new List<YamlSourceNode>(segments.Count);
        YamlSourceAlias? firstAlias = null;
        var aliasIdx = -1;
        YamlSourceNode current = root;
        YamlSourceNode? parent = null;

        if (current is YamlSourceAlias rootAlias)
        {
            firstAlias = rootAlias;
            aliasIdx = 0;
            current = Unwrap(rootAlias);
        }

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            ancestors.Add(current);
            parent = current;

            YamlSourceNode? next = null;
            if (seg.StartsWith("id=", StringComparison.Ordinal))
            {
                var targetId = seg[3..];
                if (current is not YamlSourceSequence seq)
                    return new YamlResolveResult(null, parent, firstAlias, Slice(segments, aliasIdx), ancestors, $"セグメント '{seg}' に対して配列が見つかりません。");

                foreach (var item in seq.Items)
                {
                    var unwrappedItem = Unwrap(item);
                    if (unwrappedItem is YamlSourceMapping map && TryGetEntry(map, "id", out _, out var idVal)
                        && Unwrap(idVal) is YamlSourceScalar idScalar
                        && string.Equals(idScalar.Value, targetId, StringComparison.Ordinal))
                    {
                        next = item;
                        break;
                    }
                }
                if (next is null)
                    return new YamlResolveResult(null, parent, firstAlias, Slice(segments, aliasIdx), ancestors, $"配列内に id='{targetId}' の要素が見つかりません。");
            }
            else if (int.TryParse(seg, out var idx))
            {
                if (current is not YamlSourceSequence seq || idx < 0 || idx >= seq.Items.Count)
                    return new YamlResolveResult(null, parent, firstAlias, Slice(segments, aliasIdx), ancestors, $"配列インデックス '{idx}' が範囲外です。");
                next = seq.Items[idx];
            }
            else
            {
                if (current is not YamlSourceMapping map || !TryGetEntry(map, seg, out _, out var val))
                    return new YamlResolveResult(null, parent, firstAlias, Slice(segments, aliasIdx), ancestors, $"キー '{seg}' が見つかりません。");
                next = val;
            }

            if (next is YamlSourceAlias alias)
            {
                if (firstAlias is null)
                {
                    firstAlias = alias;
                    aliasIdx = i + 1;
                }
                current = Unwrap(alias);
            }
            else
            {
                current = next;
            }
        }

        return new YamlResolveResult(current, parent, firstAlias, Slice(segments, aliasIdx), ancestors, null);
    }

    private static IReadOnlyList<string> Slice(IReadOnlyList<string> segments, int startIndex)
    {
        if (startIndex < 0 || startIndex >= segments.Count) return [];
        var list = new List<string>(segments.Count - startIndex);
        for (var i = startIndex; i < segments.Count; i++) list.Add(segments[i]);
        return list;
    }

    public static bool TryGetEntry(YamlSourceMapping map, string keyName, out YamlSourceNode keyNode, out YamlSourceNode valueNode)
    {
        foreach (var (k, v) in map.Entries)
        {
            if (Unwrap(k) is YamlSourceScalar ks && string.Equals(ks.Value, keyName, StringComparison.Ordinal))
            {
                keyNode = k;
                valueNode = v;
                return true;
            }
        }
        keyNode = null!;
        valueNode = null!;
        return false;
    }

    public static int ComputeEnd(string text, YamlSourceNode node)
    {
        if (node is YamlSourceAlias) return node.EndIndex;
        if (node is YamlSourceMapping { Style: MappingStyle.Flow })
            return FindMatchingFlowEnd(text, node.StartIndex, '{', '}');
        if (node is YamlSourceSequence { Style: SequenceStyle.Flow })
            return FindMatchingFlowEnd(text, node.StartIndex, '[', ']');

        // ブロックコレクションの MappingEnd / SequenceEnd は次の兄弟トークンの開始位置（インデント後）を
        // 指すため、子要素の終端の最大値から正確な末尾位置を求める。
        if (node is YamlSourceMapping map && map.Entries.Count > 0)
        {
            var maxEnd = map.StartIndex;
            foreach (var (k, v) in map.Entries)
                maxEnd = Math.Max(maxEnd, Math.Max(ComputeEnd(text, k), ComputeEnd(text, v)));
            return maxEnd;
        }
        if (node is YamlSourceSequence seq && seq.Items.Count > 0)
        {
            var maxEnd = seq.StartIndex;
            foreach (var item in seq.Items)
                maxEnd = Math.Max(maxEnd, ComputeEnd(text, item));
            return maxEnd;
        }
        if (node is YamlSourceScalar { Style: ScalarStyle.Literal or ScalarStyle.Folded })
        {
            var end = Math.Clamp(node.EndIndex, node.StartIndex, text.Length);
            while (end > node.StartIndex && text[end - 1] is '\n' or '\r') end--;
            return end;
        }
        return node.EndIndex;
    }
}
