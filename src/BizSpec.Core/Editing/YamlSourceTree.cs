using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace BizSpec.Core.Editing;

internal abstract class YamlSourceNode
{
    public int StartIndex { get; init; }
    public int EndIndex { get; set; }
    public int StartColumn { get; init; }
    public string? Anchor { get; init; }
    public string? Tag { get; init; }
    public int AnchorTokenStart { get; init; } = -1;
    public int AnchorTokenEnd { get; init; } = -1;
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
    public required string AliasName { get; init; }
    public required YamlSourceNode Target { get; init; }
}

internal sealed class YamlSourceDocument
{
    public required YamlSourceNode Root { get; init; }
    public required Dictionary<string, YamlSourceNode> Anchors { get; init; }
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
internal static class YamlSourceTree
{
    private static readonly HashSet<string> YamlReservedScalars = new(StringComparer.OrdinalIgnoreCase)
    {
        "true", "false", "null", "~", "yes", "no", "on", "off",
        ".nan", ".inf", "+.inf", "-.inf",
    };

    private static readonly Regex YamlNumericPrefixRegex = new(
        @"^[+-]?(?:0[xXoO][0-9a-fA-F]+|[0-9]+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?|\.[0-9]+(?:[eE][+-]?[0-9]+)?)\z",
        RegexOptions.Compiled);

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
            Anchors = anchors,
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
                AliasName = aliasName,
                Target = target,
            };
            aliases.Add(aliasNode);
            return aliasNode;
        }

        if (ev is Scalar scalarEv)
        {
            var anchor = scalarEv.Anchor.IsEmpty ? null : scalarEv.Anchor.Value;
            var tag = scalarEv.Tag.IsEmpty ? null : scalarEv.Tag.Value;
            var (ancStart, ancEnd) = LocateAnchorToken(yamlText, (int)scalarEv.Start.Index, anchor);
            var node = new YamlSourceScalar
            {
                StartIndex = (int)scalarEv.Start.Index,
                EndIndex = (int)scalarEv.End.Index,
                StartColumn = (int)scalarEv.Start.Column,
                Anchor = anchor,
                Tag = tag,
                AnchorTokenStart = ancStart,
                AnchorTokenEnd = ancEnd,
                Value = scalarEv.Value,
                Style = scalarEv.Style,
            };
            if (anchor is not null) anchors[anchor] = node;
            return node;
        }

        if (ev is MappingStart mapEv)
        {
            var anchor = mapEv.Anchor.IsEmpty ? null : mapEv.Anchor.Value;
            var tag = mapEv.Tag.IsEmpty ? null : mapEv.Tag.Value;
            var (ancStart, ancEnd) = LocateAnchorToken(yamlText, (int)mapEv.Start.Index, anchor);
            var map = new YamlSourceMapping
            {
                StartIndex = (int)mapEv.Start.Index,
                EndIndex = (int)mapEv.End.Index,
                StartColumn = (int)mapEv.Start.Column,
                Anchor = anchor,
                Tag = tag,
                AnchorTokenStart = ancStart,
                AnchorTokenEnd = ancEnd,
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
            var anchor = seqEv.Anchor.IsEmpty ? null : seqEv.Anchor.Value;
            var tag = seqEv.Tag.IsEmpty ? null : seqEv.Tag.Value;
            var (ancStart, ancEnd) = LocateAnchorToken(yamlText, (int)seqEv.Start.Index, anchor);
            var seq = new YamlSourceSequence
            {
                StartIndex = (int)seqEv.Start.Index,
                EndIndex = (int)seqEv.End.Index,
                StartColumn = (int)seqEv.Start.Column,
                Anchor = anchor,
                Tag = tag,
                AnchorTokenStart = ancStart,
                AnchorTokenEnd = ancEnd,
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

        throw new InvalidOperationException($"想定外の YAML イベントです: {ev.GetType().Name}");
    }

    private static (int Start, int End) LocateAnchorToken(string yamlText, int nodeStart, string? anchor)
    {
        if (string.IsNullOrEmpty(anchor)) return (-1, -1);
        var token = "&" + anchor;
        var limit = Math.Clamp(nodeStart, 0, yamlText.Length);

        // YamlDotNet の Start.Index がアンカー直前を指す場合と値先頭を指す場合の双方に対応
        if (limit + token.Length <= yamlText.Length
            && string.Compare(yamlText, limit, token, 0, token.Length, StringComparison.Ordinal) == 0
            && (limit + token.Length == yamlText.Length || IsYamlTokenDelimiter(yamlText[limit + token.Length])))
        {
            return (limit, limit + token.Length);
        }

        var searchStart = Math.Max(0, limit - 256);
        var pos = limit;
        while (pos > searchStart)
        {
            var idx = yamlText.LastIndexOf(token, pos - 1, pos - searchStart, StringComparison.Ordinal);
            if (idx < 0) break;
            var after = idx + token.Length;
            var okBefore = idx == 0 || IsYamlTokenDelimiter(yamlText[idx - 1]) || yamlText[idx - 1] is ':' or '[' or '{' or ',' or '-';
            var okAfter = after == yamlText.Length || IsYamlTokenDelimiter(yamlText[after]);
            if (okBefore && okAfter)
                return (idx, after);
            pos = idx;
        }
        return (-1, -1);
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
        var ancestors = new List<YamlSourceNode>();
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

    /// <summary>
    /// 指定されたアンカー定義ノード群を参照するエイリアスのうち、指定範囲外にあるものを実体値（フロー YAML）へ展開する。
    /// アンカー名文字列ではなく参照同一性で照合するため、同名アンカーの再定義（shadowing）でも誤展開しない。
    /// </summary>
    public static string DetachExternalAliases(
        string yamlText,
        YamlSourceDocument doc,
        HashSet<YamlSourceNode> anchoredNodes,
        int editRangeStart,
        int editRangeEnd)
    {
        if (anchoredNodes.Count == 0) return yamlText;

        var toReplace = doc.Aliases
            .Where(a => anchoredNodes.Contains(a.Target)
                && (a.EndIndex <= editRangeStart || a.StartIndex >= editRangeEnd))
            .OrderByDescending(a => a.StartIndex)
            .ToList();

        if (toReplace.Count == 0) return yamlText;

        var result = yamlText;
        foreach (var alias in toReplace)
        {
            var expanded = SerializeFlow(alias.Target, new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance));
            result = string.Concat(result.AsSpan(0, alias.StartIndex), expanded, result.AsSpan(alias.EndIndex));
        }
        return result;
    }

    public static void CollectAnchoredNodes(YamlSourceNode node, HashSet<YamlSourceNode> result)
    {
        if (!string.IsNullOrEmpty(node.Anchor)) result.Add(node);
        if (node is YamlSourceMapping map)
        {
            foreach (var (k, v) in map.Entries)
            {
                CollectAnchoredNodes(k, result);
                CollectAnchoredNodes(v, result);
            }
        }
        else if (node is YamlSourceSequence seq)
        {
            foreach (var item in seq.Items)
            {
                CollectAnchoredNodes(item, result);
            }
        }
    }

    /// <summary>
    /// ノードをクローンして指定パスに文字列スカラー値を適用（既存置換または任意キー新規挿入）し、フロー YAML 文字列を返す。
    /// </summary>
    public static string? CloneAndPatchScalarToFlow(
        YamlSourceNode root,
        IReadOnlyList<string> relativePath,
        string newValue,
        bool allowInsert,
        out string? error)
    {
        error = null;
        try
        {
            var cloned = CloneValue(root, new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance));
            if (relativePath.Count == 0)
            {
                return FormatScalar(newValue, "");
            }
            if (!ApplyScalarPatch(cloned, relativePath, 0, newValue, allowInsert, out error))
            {
                return null;
            }
            return SerializeClonedFlow(cloned);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// ノードをクローンして指定パスにフロー YAML 断片（または null による削除）を適用し、フロー YAML 文字列を返す。
    /// </summary>
    public static string CloneAndPatchFlowValue(
        YamlSourceNode root,
        IReadOnlyList<string> relativePath,
        string? flowValue)
    {
        var cloned = CloneValue(root, new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance));
        if (relativePath.Count == 0)
        {
            return flowValue ?? "{}";
        }
        var replacement = flowValue is null ? null : new RawFlowValue(flowValue);
        ApplyRawPatch(cloned, relativePath, 0, replacement);
        return SerializeClonedFlow(cloned);
    }

    public static int ComputeEnd(string text, YamlSourceNode node)
    {
        if (node is YamlSourceAlias) return node.EndIndex;
        if (node is YamlSourceMapping { Style: MappingStyle.Flow })
            return YamlMappingPatcher.FindMatchingFlowEnd(text, node.StartIndex, '{', '}');
        if (node is YamlSourceSequence { Style: SequenceStyle.Flow })
            return YamlMappingPatcher.FindMatchingFlowEnd(text, node.StartIndex, '[', ']');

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
        return node.EndIndex;
    }

    public static string FormatScalar(string value, string originalSlice)
    {
        var singleLine = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var forceQuotes = originalSlice.Length >= 2 && (originalSlice[0] == '"' || originalSlice[0] == '\'');

        if (!forceQuotes && CanBePlainScalar(singleLine))
        {
            return singleLine;
        }
        return FormatDoubleQuoted(singleLine);
    }

    public static bool CanBePlainScalar(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        if (s.Contains('\n') || s.Contains('\t')) return false;
        if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1])) return false;
        foreach (var ch in s)
        {
            if (char.IsControl(ch) || ch is '\u0085' or '\u2028' or '\u2029') return false;
        }
        if (YamlReservedScalars.Contains(s)) return false;
        if (s is "..." or "---") return false;
        if (YamlNumericPrefixRegex.IsMatch(s)) return false;
        if (double.TryParse(s, CultureInfo.InvariantCulture, out _)) return false;

        if ("-?:,[]{}#&*!|>'\"%@`".Contains(s[0])) return false;
        if (s.Contains(": ") || s.EndsWith(':') || s.Contains(" #") || s.Contains(',') || s.Contains('[') || s.Contains(']') || s.Contains('{') || s.Contains('}'))
        {
            return false;
        }
        return true;
    }

    public static string FormatDoubleQuoted(string singleLine)
    {
        var sb = new StringBuilder(singleLine.Length + 4);
        sb.Append('"');
        foreach (var ch in singleLine)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                case '\u0085': sb.Append("\\N"); break;
                case '\u2028': sb.Append("\\L"); break;
                case '\u2029': sb.Append("\\P"); break;
                default:
                    if (ch < 0x20 || ch == 0x7F)
                        sb.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private sealed record ClonedScalar(string Value, ScalarStyle Style, string? Tag);
    private sealed record RawFlowValue(string FlowText);

    private static object CloneValue(YamlSourceNode node, HashSet<YamlSourceNode> ancestors)
    {
        var actual = Unwrap(node);
        if (!ancestors.Add(actual))
            throw new InvalidOperationException("循環参照する YAML エイリアスは編集できません。");
        try
        {
            if (actual is YamlSourceScalar sc)
                return new ClonedScalar(sc.Value, sc.Style, sc.Tag);
            if (actual is YamlSourceMapping map)
            {
                var entries = new List<(string Key, object Value)>();
                foreach (var (k, v) in map.Entries)
                {
                    if (Unwrap(k) is not YamlSourceScalar ks)
                        throw new InvalidOperationException("YAML マッピングのキーは文字列である必要があります。");
                    entries.Add((ks.Value, CloneValue(v, ancestors)));
                }
                return entries;
            }
            if (actual is YamlSourceSequence seq)
            {
                var items = new List<object>();
                foreach (var item in seq.Items)
                    items.Add(CloneValue(item, ancestors));
                return items;
            }
            throw new InvalidOperationException("未対応の YAML ノードです。");
        }
        finally
        {
            ancestors.Remove(actual);
        }
    }

    private static bool ApplyScalarPatch(
        object current,
        IReadOnlyList<string> path,
        int index,
        string newValue,
        bool allowInsert,
        out string? error)
    {
        error = null;
        var seg = path[index];
        var isLast = index == path.Count - 1;

        if (seg.StartsWith("id=", StringComparison.Ordinal))
        {
            var targetId = seg[3..];
            if (current is not List<object> list)
            {
                error = $"セグメント '{seg}' に対して配列が見つかりません。";
                return false;
            }
            foreach (var item in list)
            {
                if (item is List<(string Key, object Value)> map
                    && map.Any(e => e.Key == "id" && e.Value is ClonedScalar cs && string.Equals(cs.Value, targetId, StringComparison.Ordinal)))
                {
                    if (isLast)
                    {
                        error = "編集対象がスカラー文字列ではありません。";
                        return false;
                    }
                    return ApplyScalarPatch(map, path, index + 1, newValue, allowInsert, out error);
                }
            }
            error = $"配列内に id='{targetId}' の要素が見つかりません。";
            return false;
        }

        if (int.TryParse(seg, out var arrIdx))
        {
            if (current is not List<object> list || arrIdx < 0 || arrIdx >= list.Count)
            {
                error = $"配列インデックス '{arrIdx}' が範囲外です。";
                return false;
            }
            if (isLast)
            {
                if (list[arrIdx] is not ClonedScalar)
                {
                    error = "編集対象がスカラー文字列ではありません。";
                    return false;
                }
                list[arrIdx] = new ClonedScalar(newValue, ScalarStyle.DoubleQuoted, "tag:yaml.org,2002:str");
                return true;
            }
            return ApplyScalarPatch(list[arrIdx], path, index + 1, newValue, allowInsert, out error);
        }

        if (current is not List<(string Key, object Value)> entries)
        {
            error = $"キー '{seg}' が見つかりません。";
            return false;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Key, seg, StringComparison.Ordinal))
            {
                if (isLast)
                {
                    if (entries[i].Value is not ClonedScalar)
                    {
                        error = "編集対象がスカラー文字列ではありません。";
                        return false;
                    }
                    entries[i] = (entries[i].Key, new ClonedScalar(newValue, ScalarStyle.DoubleQuoted, "tag:yaml.org,2002:str"));
                    return true;
                }
                return ApplyScalarPatch(entries[i].Value, path, index + 1, newValue, allowInsert, out error);
            }
        }

        if (isLast && allowInsert)
        {
            entries.Add((seg, new ClonedScalar(newValue, ScalarStyle.DoubleQuoted, "tag:yaml.org,2002:str")));
            return true;
        }

        error = $"キー '{seg}' が見つかりません。";
        return false;
    }

    private static void ApplyRawPatch(object current, IReadOnlyList<string> path, int index, RawFlowValue? replacement)
    {
        var seg = path[index];
        var isLast = index == path.Count - 1;

        if (current is List<object> seq)
        {
            if (!int.TryParse(seg, out var idx) || idx < 0 || idx >= seq.Count)
                throw new InvalidOperationException($"配列インデックス '{seg}' が範囲外です。");
            if (isLast)
            {
                if (replacement is null) seq.RemoveAt(idx);
                else seq[idx] = replacement;
            }
            else
            {
                ApplyRawPatch(seq[idx], path, index + 1, replacement);
            }
            return;
        }

        if (current is not List<(string Key, object Value)> entries)
            throw new InvalidOperationException($"マッピングパス '{seg}' を解決できませんでした。");

        var foundIdx = entries.FindIndex(e => string.Equals(e.Key, seg, StringComparison.Ordinal));
        if (isLast)
        {
            if (replacement is null)
            {
                if (foundIdx >= 0) entries.RemoveAt(foundIdx);
            }
            else if (foundIdx >= 0)
            {
                entries[foundIdx] = (seg, replacement);
            }
            else
            {
                entries.Add((seg, replacement));
            }
            return;
        }

        if (foundIdx < 0)
        {
            if (replacement is null) return;
            var created = new List<(string Key, object Value)>();
            entries.Add((seg, created));
            ApplyRawPatch(created, path, index + 1, replacement);
            return;
        }

        ApplyRawPatch(entries[foundIdx].Value, path, index + 1, replacement);
    }

    private static string SerializeFlow(YamlSourceNode node, HashSet<YamlSourceNode> ancestors)
    {
        var cloned = CloneValue(node, ancestors);
        return SerializeClonedFlow(cloned);
    }

    private static string SerializeClonedFlow(object value)
    {
        if (value is RawFlowValue raw) return raw.FlowText;
        if (value is ClonedScalar cs) return SerializeClonedScalar(cs);
        if (value is List<(string Key, object Value)> entries)
        {
            if (entries.Count == 0) return "{}";
            var sb = new StringBuilder("{");
            for (var i = 0; i < entries.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var keyText = CanBePlainScalar(entries[i].Key) ? entries[i].Key : FormatDoubleQuoted(entries[i].Key);
                sb.Append(keyText).Append(": ").Append(SerializeClonedFlow(entries[i].Value));
            }
            sb.Append('}');
            return sb.ToString();
        }
        if (value is List<object> items)
        {
            if (items.Count == 0) return "[]";
            var sb = new StringBuilder("[");
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(SerializeClonedFlow(items[i]));
            }
            sb.Append(']');
            return sb.ToString();
        }
        throw new InvalidOperationException("YAML フロー形式へシリアライズできません。");
    }

    private static string SerializeClonedScalar(ClonedScalar cs)
    {
        if (cs.Tag == "tag:yaml.org,2002:str")
            return FormatScalar(cs.Value, "");

        if (cs.Style is ScalarStyle.Plain or ScalarStyle.Any)
        {
            if (string.IsNullOrEmpty(cs.Value)) return "null";
            if (YamlReservedScalars.Contains(cs.Value)
                || YamlNumericPrefixRegex.IsMatch(cs.Value)
                || double.TryParse(cs.Value, CultureInfo.InvariantCulture, out _))
            {
                return cs.Value;
            }
        }
        return FormatScalar(cs.Value, "");
    }
}
