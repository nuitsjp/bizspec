using System.Text.Json;
using YamlDotNet.Core.Events;

namespace BizSpec.Core.Editing;

internal static class YamlMappingPatcher
{
    // Replace only one mapping entry, keeping the surrounding source, comments, and anchors intact.
    public static string Set(string text, IReadOnlyList<string> path, string? flowValue)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var doc = YamlSourceTree.Parse(text);
        if (doc.Root is YamlSourceAlias rootAlias)
        {
            if (flowValue is null && YamlSourceTree.Resolve(doc.Root, path).Target is null) return text;
            var replaced = YamlSourceTree.CloneAndPatchFlowValue(rootAlias.Target, path, flowValue);
            return text[..rootAlias.StartIndex] + replaced + text[rootAlias.EndIndex..];
        }

        var mapping = (YamlSourceMapping)doc.Root;
        var ancestors = new List<YamlSourceNode> { mapping };

        for (var i = 0; i < path.Count - 1; i++)
        {
            var seg = path[i];
            if (!YamlSourceTree.TryGetEntry(mapping, seg, out _, out var child))
            {
                if (flowValue is null) return text;
                var nested = flowValue;
                for (var j = path.Count - 1; j > i; j--)
                    nested = "{" + JsonSerializer.Serialize(path[j]) + ": " + nested + "}";
                return Set(text, path.Take(i + 1).ToArray(), nested);
            }

            if (child is YamlSourceAlias childAlias)
            {
                var remaining = path.Skip(i + 1).ToArray();
                if (flowValue is null && YamlSourceTree.Resolve(childAlias.Target, remaining).Target is null)
                    return text;
                var replaced = YamlSourceTree.CloneAndPatchFlowValue(childAlias.Target, remaining, flowValue);
                return text[..childAlias.StartIndex] + replaced + text[childAlias.EndIndex..];
            }

            if (child is YamlSourceSequence seq)
            {
                if (i + 1 >= path.Count - 1 || !int.TryParse(path[i + 1], out var idx) || idx < 0 || idx >= seq.Items.Count)
                    throw new InvalidOperationException($"配列パス '{seg}[{(i + 1 < path.Count ? path[i + 1] : "")}]' を解決できませんでした。");
                ancestors.Add(seq);
                var elem = seq.Items[idx];
                if (elem is YamlSourceAlias elemAlias)
                {
                    var remaining = path.Skip(i + 2).ToArray();
                    if (flowValue is null && YamlSourceTree.Resolve(elemAlias.Target, remaining).Target is null)
                        return text;
                    var replaced = YamlSourceTree.CloneAndPatchFlowValue(elemAlias.Target, remaining, flowValue);
                    return text[..elemAlias.StartIndex] + replaced + text[elemAlias.EndIndex..];
                }
                mapping = (YamlSourceMapping)elem;
                ancestors.Add(mapping);
                i++;
                continue;
            }

            mapping = (YamlSourceMapping)child;
            ancestors.Add(mapping);
        }

        if (YamlSourceTree.TryGetEntry(mapping, path[^1], out var entryKey, out var entryValue))
        {
            if (flowValue is not null && entryValue is YamlSourceAlias valAlias)
            {
                // 参照先アンカーは触らず、エイリアス自身の位置だけを置換する
                return text[..valAlias.StartIndex] + flowValue + text[valAlias.EndIndex..];
            }

            // 変更・削除で影響するアンカーが外部から参照されている場合は、先に外部エイリアスを展開する
            var affectedAnchors = new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance);
            foreach (var anc in ancestors)
            {
                if (!string.IsNullOrEmpty(anc.Anchor)) affectedAnchors.Add(anc);
            }
            YamlSourceTree.CollectAnchoredNodes(entryKey, affectedAnchors);
            YamlSourceTree.CollectAnchoredNodes(entryValue, affectedAnchors);
            if (affectedAnchors.Count > 0)
            {
                var rangeStart = Math.Min(entryKey.StartIndex, entryValue.StartIndex);
                if (entryValue.AnchorTokenStart >= 0) rangeStart = Math.Min(rangeStart, entryValue.AnchorTokenStart);
                var rangeEnd = YamlSourceTree.ComputeEnd(text, entryValue);
                var detached = YamlSourceTree.DetachExternalAliases(text, doc, affectedAnchors, rangeStart, rangeEnd);
                if (!string.Equals(detached, text, StringComparison.Ordinal))
                    return Set(detached, path, flowValue);
            }

            var start = entryValue.AnchorTokenStart >= 0 && entryValue.AnchorTokenStart < entryValue.StartIndex
                ? entryValue.AnchorTokenStart
                : entryValue.StartIndex;
            var end = YamlSourceTree.ComputeEnd(text, entryValue);
            if (flowValue is not null)
            {
                if (entryValue is YamlSourceMapping { Style: MappingStyle.Block }
                    || entryValue is YamlSourceSequence { Style: SequenceStyle.Block })
                {
                    // A block value starts on the following line; locate the actual ':' after the key
                    // and preserve any inline comment on the key line.
                    var colon = FindColonAfter(text, entryKey.EndIndex);
                    if (colon < 0)
                        throw new InvalidOperationException("ブロック値のコロン位置を特定できませんでした。");
                    var headerComment = ExtractHeaderInlineComment(text, colon + 1);
                    if (end < text.Length && text[end] == '\r') end++;
                    if (end < text.Length && text[end] == '\n') end++;
                    return text[..(colon + 1)] + " " + flowValue + headerComment + newline + text[end..];
                }
                return text[..start] + flowValue + text[end..];
            }

            start = entryKey.StartIndex;
            if (mapping.Entries.Count == 1 && path.Count > 1)
                return Set(text, path.Take(path.Count - 1).ToArray(), "{}");
            var lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
            if (mapping.Style == MappingStyle.Flow)
            {
                var after = end;
                while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
                if (after < text.Length && text[after] == ',') end = after + 1;
                else
                {
                    var before = start - 1;
                    while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
                    if (before >= 0 && text[before] == ',') start = before;
                }
                return text[..start] + text[end..];
            }
            if (text[lineStart..start].All(char.IsWhiteSpace)) start = lineStart;
            // Keep any trailing inline comment as a standalone comment.
            if (end < text.Length && text[end] == '\r') end++;
            if (end < text.Length && text[end] == '\n') end++;
            var result = text[..start] + text[end..];
            var checkDoc = YamlSourceTree.Parse(result);
            var parentRes = YamlSourceTree.Resolve(checkDoc.Root, path.Take(path.Count - 1).ToArray());
            if (parentRes.Target is YamlSourceMapping parentMap && parentMap.Entries.Count == 0)
                return Set(text, path.Take(path.Count - 1).ToArray(), "{}");
            return result;
        }

        if (flowValue is null) return text;

        // 新規キー挿入で祖先アンカーが外部参照されている場合も外部エイリアスを先に展開する
        var insertAnchors = new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance);
        foreach (var anc in ancestors)
        {
            if (!string.IsNullOrEmpty(anc.Anchor)) insertAnchors.Add(anc);
        }
        if (insertAnchors.Count > 0)
        {
            var mapEnd = YamlSourceTree.ComputeEnd(text, mapping);
            var detached = YamlSourceTree.DetachExternalAliases(text, doc, insertAnchors, mapping.StartIndex, mapEnd);
            if (!string.Equals(detached, text, StringComparison.Ordinal))
                return Set(detached, path, flowValue);
        }

        var name = JsonSerializer.Serialize(path[^1]);
        if (mapping.Style == MappingStyle.Flow)
        {
            var closeBrace = YamlSourceTree.ComputeEnd(text, mapping) - 1;
            var insert = closeBrace;
            while (insert > 0 && (text[insert - 1] == ' ' || text[insert - 1] == '\t')) insert--;
            var prevNonWs = insert - 1;
            while (prevNonWs >= 0 && char.IsWhiteSpace(text[prevNonWs])) prevNonWs--;
            var needsComma = mapping.Entries.Count > 0 && prevNonWs >= 0 && text[prevNonWs] != ',' && text[prevNonWs] != '{';
            var prefix = mapping.Entries.Count == 0 ? "" : (needsComma ? ", " : " ");
            return text[..insert] + prefix + name + ": " + flowValue + text[insert..];
        }
        var position = YamlSourceTree.ComputeEnd(text, mapping);
        // If ComputeEnd already points at the start of the next line, insert directly there;
        // otherwise advance past the current line (including any inline comment).
        if (!(position > 0 && text[position - 1] == '\n'))
        {
            var lineEnd = text.IndexOf('\n', position);
            position = lineEnd >= 0 ? lineEnd + 1 : text.Length;
        }
        var indentCol = mapping.Entries.Count > 0 ? mapping.Entries[0].Key.StartColumn : mapping.StartColumn;
        var indentation = new string(' ', Math.Max(0, indentCol - 1));
        var leadingNewline = position > 0 && text[position - 1] != '\n' ? newline : "";
        return text[..position] + leadingNewline + indentation + name + ": " + flowValue + newline + text[position..];
    }

    private static int FindColonAfter(string text, int startIndex)
    {
        for (var i = Math.Clamp(startIndex, 0, text.Length); i < text.Length; i++)
        {
            if (text[i] == ':') return i;
            if (text[i] is '\n' or '\r') break;
        }
        return -1;
    }

    private static string ExtractHeaderInlineComment(string text, int afterColon)
    {
        var lineEnd = text.IndexOf('\n', afterColon);
        var limit = lineEnd >= 0 ? lineEnd : text.Length;
        if (limit > afterColon && text[limit - 1] == '\r') limit--;
        var slice = text[afterColon..limit];
        var hash = FindCommentHash(slice);
        if (hash < 0) return "";
        var commentStart = hash;
        while (commentStart > 0 && (slice[commentStart - 1] == ' ' || slice[commentStart - 1] == '\t'))
            commentStart--;
        return slice[commentStart..];
    }

    private static int FindCommentHash(string slice)
    {
        for (var i = 0; i < slice.Length; i++)
        {
            if (slice[i] == '#' && (i == 0 || slice[i - 1] is ' ' or '\t'))
                return i;
        }
        return -1;
    }

    internal static int FindMatchingFlowEnd(string text, int startIndex, char openChar, char closeChar)
    {
        var i = Math.Clamp(startIndex, 0, text.Length);
        var depth = 0;
        var inSingle = false;
        var inDouble = false;

        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (inDouble)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (inSingle)
            {
                if (c == '\'')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\'') { i++; continue; }
                    inSingle = false;
                }
                continue;
            }
            if (c == '#' && (i == 0 || text[i - 1] is ' ' or '\t' or '\n' or '\r'))
            {
                var nl = text.IndexOf('\n', i);
                if (nl < 0) break;
                i = nl;
                continue;
            }
            if (c == '"') { inDouble = true; continue; }
            if (c == '\'') { inSingle = true; continue; }
            if (c == openChar) { depth++; continue; }
            if (c == closeChar)
            {
                depth--;
                if (depth == 0) return i + 1;
            }
        }
        throw new InvalidOperationException($"フロー構造の終端 '{closeChar}' を特定できませんでした。");
    }
}
