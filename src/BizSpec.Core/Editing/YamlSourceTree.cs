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
    private static readonly HashSet<string> YamlReservedScalars = new(StringComparer.OrdinalIgnoreCase)
    {
        "true", "false", "null", "~", "yes", "no", "on", "off",
        ".nan", ".inf", "+.inf", "-.inf",
    };

    [GeneratedRegex(@"^[+-]?(?:0[xXoO][0-9a-fA-F]+|[0-9]+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?|\.[0-9]+(?:[eE][+-]?[0-9]+)?)\z")]
    private static partial Regex YamlNumericPrefixRegex();

    public static string DetectNewline(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    public static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n").Replace('\r', '\n');

    public static string FormatKey(string key) =>
        !key.Contains(':') && CanBePlainScalar(key) ? key : FormatDoubleQuoted(key);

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

    /// <summary>
    /// 祖先および対象ノード群からアンカー定義を収集し、指定範囲外にある外部エイリアスを展開したテキストを返す。
    /// </summary>
    public static string DetachAffectedExternalAliases(
        string yamlText,
        YamlSourceDocument doc,
        IEnumerable<YamlSourceNode> ancestors,
        int editRangeStart,
        int editRangeEnd,
        params YamlSourceNode?[] extraSubtrees)
    {
        if (doc.Aliases.Count == 0) return yamlText;

        var affected = new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance);
        foreach (var anc in ancestors)
        {
            if (!string.IsNullOrEmpty(anc.Anchor)) affected.Add(anc);
        }
        foreach (var subtree in extraSubtrees)
        {
            if (subtree is not null) CollectAnchoredNodes(subtree, affected);
        }
        return DetachExternalAliases(yamlText, doc, affected, editRangeStart, editRangeEnd);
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
        if (anchoredNodes.Count == 0 || doc.Aliases.Count == 0) return yamlText;

        var toReplace = new List<YamlSourceAlias>();
        foreach (var a in doc.Aliases)
        {
            if (anchoredNodes.Contains(a.Target) && (a.EndIndex <= editRangeStart || a.StartIndex >= editRangeEnd))
                toReplace.Add(a);
        }
        if (toReplace.Count == 0) return yamlText;

        toReplace.Sort((a, b) => a.StartIndex.CompareTo(b.StartIndex));
        var serializedCache = new Dictionary<YamlSourceNode, string>(ReferenceEqualityComparer.Instance);
        var sb = new StringBuilder(yamlText.Length + 64);
        var cursor = 0;
        foreach (var alias in toReplace)
        {
            if (!serializedCache.TryGetValue(alias.Target, out var expanded))
            {
                expanded = SerializeFlow(alias.Target, new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance));
                serializedCache[alias.Target] = expanded;
            }
            sb.Append(yamlText, cursor, alias.StartIndex - cursor);
            sb.Append(expanded);
            cursor = alias.EndIndex;
        }
        sb.Append(yamlText, cursor, yamlText.Length - cursor);
        return sb.ToString();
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
    /// 既存マッピング（Flow / Block）の末尾へ新しいエントリ（formattedKey: formattedValue）を最小差分で挿入する。
    /// </summary>
    public static string InsertMappingEntry(
        string yamlText,
        YamlSourceMapping parentMap,
        string formattedKey,
        string formattedValue,
        string newline,
        bool padEmptyFlow = false)
    {
        if (parentMap.Style == MappingStyle.Flow)
        {
            var closeBrace = FindMatchingFlowEnd(yamlText, parentMap.StartIndex, '{', '}') - 1;
            var insertPos = closeBrace;
            while (insertPos > 0 && (yamlText[insertPos - 1] == ' ' || yamlText[insertPos - 1] == '\t'))
            {
                insertPos--;
            }
            var prevNonWs = insertPos - 1;
            while (prevNonWs >= 0 && char.IsWhiteSpace(yamlText[prevNonWs]))
            {
                prevNonWs--;
            }
            string insertion;
            if (parentMap.Entries.Count == 0)
            {
                insertion = padEmptyFlow
                    ? $" {formattedKey}: {formattedValue} "
                    : $"{formattedKey}: {formattedValue}";
            }
            else if (prevNonWs >= 0 && yamlText[prevNonWs] == ',')
            {
                insertion = $" {formattedKey}: {formattedValue}";
            }
            else
            {
                insertion = $", {formattedKey}: {formattedValue}";
            }
            return string.Concat(yamlText.AsSpan(0, insertPos), insertion, yamlText.AsSpan(insertPos));
        }

        // Block mapping
        var position = Math.Clamp(ComputeEnd(yamlText, parentMap), 0, yamlText.Length);
        var indentCol = parentMap.Entries.Count > 0 ? parentMap.Entries[0].Key.StartColumn : parentMap.StartColumn;
        var indentation = new string(' ', Math.Max(0, indentCol - 1));

        if (!(position > 0 && yamlText[position - 1] == '\n'))
        {
            var lineEnd = yamlText.IndexOf('\n', position);
            position = lineEnd >= 0 ? lineEnd + 1 : yamlText.Length;
        }
        var leadingNewline = position > 0 && yamlText[position - 1] != '\n' ? newline : "";
        var sb = new StringBuilder(yamlText.Length + indentation.Length + formattedKey.Length + formattedValue.Length + 8);
        sb.Append(yamlText, 0, position);
        sb.Append(leadingNewline).Append(indentation).Append(formattedKey).Append(": ").Append(formattedValue).Append(newline);
        sb.Append(yamlText, position, yamlText.Length - position);
        return sb.ToString();
    }

    public static int FindMatchingFlowEnd(string text, int startIndex, char open, char close)
    {
        var depth = 0;
        var inSingle = false;
        var inDouble = false;
        var escaped = false;
        for (var i = Math.Clamp(startIndex, 0, text.Length); i < text.Length; i++)
        {
            var ch = text[i];
            if (inSingle)
            {
                if (ch == '\'')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\'') i++;
                    else inSingle = false;
                }
                continue;
            }
            if (inDouble)
            {
                if (escaped) { escaped = false; continue; }
                if (ch == '\\') { escaped = true; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (ch == '\'') { inSingle = true; continue; }
            if (ch == '"') { inDouble = true; continue; }
            if (ch == '#' && (i == 0 || text[i - 1] is ' ' or '\t' or '\r' or '\n'))
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (ch == open) depth++;
            else if (ch == close && --depth == 0) return i + 1;
        }
        throw new InvalidOperationException($"フロー構造 '{open}...{close}' の終端を特定できませんでした。");
    }

    public static string ExtractHeaderInlineComment(string text, int startIndex)
    {
        var lineEnd = text.IndexOf('\n', Math.Clamp(startIndex, 0, text.Length));
        if (lineEnd < 0) lineEnd = text.Length;
        if (lineEnd > startIndex && text[lineEnd - 1] == '\r') lineEnd--;
        var slice = text.AsSpan(startIndex, lineEnd - startIndex);
        var hash = FindCommentHash(slice);
        if (hash < 0) return "";
        var ws = hash;
        while (ws > 0 && (slice[ws - 1] == ' ' || slice[ws - 1] == '\t')) ws--;
        return slice[ws..].ToString();
    }

    public static int FindCommentHash(ReadOnlySpan<char> slice)
    {
        for (var i = 0; i < slice.Length; i++)
        {
            if (slice[i] == '#' && (i == 0 || slice[i - 1] is ' ' or '\t')) return i;
        }
        return -1;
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

    public static string FormatScalar(string value, string originalSlice)
    {
        var singleLine = NormalizeLineEndings(value);
        var forceQuotes = originalSlice.Length >= 2 && (originalSlice[0] == '"' || originalSlice[0] == '\'');

        if (!forceQuotes && CanBePlainScalar(singleLine))
        {
            return singleLine;
        }
        return FormatDoubleQuoted(singleLine);
    }

    private static bool IsReservedOrNumericScalar(string s) =>
        YamlReservedScalars.Contains(s)
        || YamlNumericPrefixRegex().IsMatch(s)
        || double.TryParse(s, CultureInfo.InvariantCulture, out _);

    public static bool CanBePlainScalar(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        if (s.Contains('\n') || s.Contains('\t')) return false;
        if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1])) return false;
        foreach (var ch in s)
        {
            if (char.IsControl(ch) || ch is '\u0085' or '\u2028' or '\u2029') return false;
        }
        if (s is "..." or "---") return false;
        if (IsReservedOrNumericScalar(s)) return false;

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
                var entries = new List<(string Key, object Value)>(map.Entries.Count);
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
                var items = new List<object>(seq.Items.Count);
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
                sb.Append(FormatKey(entries[i].Key)).Append(": ").Append(SerializeClonedFlow(entries[i].Value));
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

        if (!string.IsNullOrEmpty(cs.Tag))
        {
            var tagPrefix = cs.Tag.StartsWith("tag:yaml.org,2002:", StringComparison.Ordinal)
                ? "!!" + cs.Tag["tag:yaml.org,2002:".Length..]
                : $"!<{cs.Tag}>";
            return $"{tagPrefix} {FormatScalar(cs.Value, "")}";
        }

        if (cs.Style is ScalarStyle.Plain or ScalarStyle.Any)
        {
            if (string.IsNullOrEmpty(cs.Value)) return "null";
            if (IsReservedOrNumericScalar(cs.Value))
            {
                return cs.Value;
            }
        }
        return FormatScalar(cs.Value, "");
    }
}
