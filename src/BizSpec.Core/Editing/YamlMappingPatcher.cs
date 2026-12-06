using System.Text;
using YamlDotNet.Core.Events;

namespace BizSpec.Core.Editing;

internal static class YamlMappingPatcher
{
    internal readonly record struct BatchEdit(IReadOnlyList<string> Path, string? FlowValue);

    /// <summary>
    /// 複数フィールドの置換を可能な限り 1 回の YAML パースと 1 パスの文字列構築で一括適用する。
    /// 構造変更（新規キー挿入・削除・エイリアス展開・アンカー保護が必要な置換）は逐次 Set へ切り替える。
    /// </summary>
    public static string ApplyBatch(string text, IReadOnlyList<BatchEdit> edits)
    {
        if (edits.Count == 0) return text;
        if (edits.Count == 1) return Set(text, edits[0].Path, edits[0].FlowValue);

        var newline = YamlSourceTree.DetectNewline(text);
        var doc = YamlSourceTree.Parse(text);
        var spans = new List<(int Start, int End, string Replacement)>(edits.Count);
        var deferred = new List<BatchEdit>();

        foreach (var edit in edits)
        {
            if (edit.FlowValue is null || !TryBuildDirectReplacement(text, doc, newline, edit.Path, edit.FlowValue, out var span))
            {
                deferred.Add(edit);
                continue;
            }
            spans.Add(span);
        }

        if (spans.Count > 0)
        {
            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            var nonOverlapping = true;
            for (var i = 1; i < spans.Count; i++)
            {
                if (spans[i].Start < spans[i - 1].End)
                {
                    nonOverlapping = false;
                    break;
                }
            }

            if (nonOverlapping)
            {
                var sb = new StringBuilder(text.Length + 128);
                var cursor = 0;
                foreach (var (start, end, replacement) in spans)
                {
                    sb.Append(text, cursor, start - cursor);
                    sb.Append(replacement);
                    cursor = end;
                }
                sb.Append(text, cursor, text.Length - cursor);
                text = sb.ToString();
            }
            else
            {
                foreach (var edit in edits)
                {
                    text = Set(text, edit.Path, edit.FlowValue);
                }
                return text;
            }
        }

        foreach (var edit in deferred)
        {
            text = Set(text, edit.Path, edit.FlowValue);
        }
        return text;
    }

    private static bool TryBuildDirectReplacement(
        string text,
        YamlSourceDocument doc,
        string newline,
        IReadOnlyList<string> path,
        string flowValue,
        out (int Start, int End, string Replacement) span)
    {
        span = default;
        if (path.Count == 0 || doc.Aliases.Count > 0) return false;

        var resolved = YamlSourceTree.Resolve(doc.Root, path);
        if (resolved.FirstAlias is not null || resolved.Target is null || resolved.Parent is not YamlSourceMapping parentMap)
            return false;
        if (!YamlSourceTree.TryGetEntry(parentMap, path[^1], out var entryKey, out var entryValue))
            return false;

        // アンカーを含むノードは外部参照保護の可能性があるため安全に Set へ委ねる
        foreach (var anc in resolved.Ancestors)
        {
            if (!string.IsNullOrEmpty(anc.Anchor)) return false;
        }
        if (!string.IsNullOrEmpty(entryKey.Anchor) || !string.IsNullOrEmpty(entryValue.Anchor))
            return false;

        span = BuildValueReplacementSpan(text, newline, entryKey, entryValue, flowValue);
        return true;
    }

    private static (int Start, int End, string Replacement) BuildValueReplacementSpan(
        string text,
        string newline,
        YamlSourceNode entryKey,
        YamlSourceNode entryValue,
        string flowValue)
    {
        var start = entryValue.AnchorTokenStart >= 0 && entryValue.AnchorTokenStart < entryValue.StartIndex
            ? entryValue.AnchorTokenStart
            : entryValue.StartIndex;
        var end = YamlSourceTree.ComputeEnd(text, entryValue);

        if (entryValue is YamlSourceMapping { Style: MappingStyle.Block }
            || entryValue is YamlSourceSequence { Style: SequenceStyle.Block })
        {
            // A block value starts on the following line; locate the actual ':' after the key
            // and preserve any inline comment on the key line.
            var colon = FindColonAfter(text, entryKey.EndIndex);
            if (colon < 0)
                throw new InvalidOperationException("ブロック値のコロン位置を特定できませんでした。");
            var headerComment = YamlSourceTree.ExtractHeaderInlineComment(text, colon + 1);
            if (end < text.Length && text[end] == '\r') end++;
            if (end < text.Length && text[end] == '\n') end++;
            return (colon + 1, end, " " + flowValue + headerComment + newline);
        }
        return (start, end, flowValue);
    }

    // Replace only one mapping entry, keeping the surrounding source, comments, and anchors intact.
    public static string Set(string text, IReadOnlyList<string> path, string? flowValue)
    {
        var newline = YamlSourceTree.DetectNewline(text);
        var doc = YamlSourceTree.Parse(text);
        if (doc.Root is YamlSourceAlias rootAlias)
        {
            if (flowValue is null && YamlSourceTree.Resolve(doc.Root, path).Target is null) return text;
            var replaced = YamlSourceTree.CloneAndPatchFlowValue(rootAlias.Target, path, flowValue);
            return string.Concat(text.AsSpan(0, rootAlias.StartIndex), replaced, text.AsSpan(rootAlias.EndIndex));
        }

        if (doc.Root is not YamlSourceMapping mapping)
            throw new InvalidOperationException("YAML ドキュメントのルートがマッピングではありません。");
        var ancestors = new List<YamlSourceNode> { mapping };

        for (var i = 0; i < path.Count - 1; i++)
        {
            var seg = path[i];
            if (!YamlSourceTree.TryGetEntry(mapping, seg, out _, out var child))
            {
                if (flowValue is null) return text;
                var nested = flowValue;
                for (var j = path.Count - 1; j > i; j--)
                    nested = "{" + YamlSourceTree.FormatKey(path[j]) + ": " + nested + "}";
                return Set(text, path.Take(i + 1).ToArray(), nested);
            }

            if (child is YamlSourceAlias childAlias)
            {
                var remaining = path.Skip(i + 1).ToArray();
                if (flowValue is null && YamlSourceTree.Resolve(childAlias.Target, remaining).Target is null)
                    return text;
                var replaced = YamlSourceTree.CloneAndPatchFlowValue(childAlias.Target, remaining, flowValue);
                return string.Concat(text.AsSpan(0, childAlias.StartIndex), replaced, text.AsSpan(childAlias.EndIndex));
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
                    return string.Concat(text.AsSpan(0, elemAlias.StartIndex), replaced, text.AsSpan(elemAlias.EndIndex));
                }
                if (elem is not YamlSourceMapping elemMap)
                    throw new InvalidOperationException($"配列要素 '{seg}[{idx}]' がマッピングではありません。");
                mapping = elemMap;
                ancestors.Add(mapping);
                i++;
                continue;
            }

            if (child is not YamlSourceMapping childMap)
                throw new InvalidOperationException($"パス '{seg}' の値がマッピングではありません。");
            mapping = childMap;
            ancestors.Add(mapping);
        }

        if (YamlSourceTree.TryGetEntry(mapping, path[^1], out var entryKey, out var entryValue))
        {
            if (flowValue is not null && entryValue is YamlSourceAlias valAlias)
            {
                // 参照先アンカーは触らず、エイリアス自身の位置だけを置換する
                return string.Concat(text.AsSpan(0, valAlias.StartIndex), flowValue, text.AsSpan(valAlias.EndIndex));
            }

            // 変更・削除で影響するアンカーが外部から参照されている場合は、先に外部エイリアスを展開する
            var rangeEnd = YamlSourceTree.ComputeEnd(text, entryValue);
            var rangeStart = Math.Min(entryKey.StartIndex, entryValue.StartIndex);
            if (entryKey.AnchorTokenStart >= 0) rangeStart = Math.Min(rangeStart, entryKey.AnchorTokenStart);
            if (entryValue.AnchorTokenStart >= 0) rangeStart = Math.Min(rangeStart, entryValue.AnchorTokenStart);
            var detached = YamlSourceTree.DetachAffectedExternalAliases(text, doc, ancestors, rangeStart, rangeEnd, entryKey, entryValue);
            if (!string.Equals(detached, text, StringComparison.Ordinal))
                return Set(detached, path, flowValue);

            if (flowValue is not null)
            {
                var (s, e, rep) = BuildValueReplacementSpan(text, newline, entryKey, entryValue, flowValue);
                return string.Concat(text.AsSpan(0, s), rep, text.AsSpan(e));
            }

            var start = entryKey.AnchorTokenStart >= 0 && entryKey.AnchorTokenStart < entryKey.StartIndex
                ? entryKey.AnchorTokenStart
                : entryKey.StartIndex;
            var end = rangeEnd;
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
                return string.Concat(text.AsSpan(0, start), text.AsSpan(end));
            }
            if (text.AsSpan(lineStart, start - lineStart).Trim().IsEmpty) start = lineStart;
            // Keep any trailing inline comment as a standalone comment.
            if (end < text.Length && text[end] == '\r') end++;
            if (end < text.Length && text[end] == '\n') end++;
            var result = string.Concat(text.AsSpan(0, start), text.AsSpan(end));
            var checkDoc = YamlSourceTree.Parse(result);
            var parentRes = YamlSourceTree.Resolve(checkDoc.Root, path.Take(path.Count - 1).ToArray());
            if (parentRes.Target is YamlSourceMapping parentMap && parentMap.Entries.Count == 0)
                return Set(text, path.Take(path.Count - 1).ToArray(), "{}");
            return result;
        }

        if (flowValue is null) return text;

        // 新規キー挿入で祖先アンカーが外部参照されている場合も外部エイリアスを先に展開する
        var mapEnd = YamlSourceTree.ComputeEnd(text, mapping);
        var detachedInsert = YamlSourceTree.DetachAffectedExternalAliases(text, doc, ancestors, mapping.StartIndex, mapEnd);
        if (!string.Equals(detachedInsert, text, StringComparison.Ordinal))
            return Set(detachedInsert, path, flowValue);

        var name = YamlSourceTree.FormatKey(path[^1]);
        return YamlSourceTree.InsertMappingEntry(text, mapping, name, flowValue, newline, padEmptyFlow: false);
    }

    private static int FindColonAfter(string text, int startIndex)
    {
        for (var i = Math.Clamp(startIndex, 0, text.Length); i < text.Length; i++)
        {
            if (text[i] == ':') return i;
            if (text[i] == '\n') break;
        }
        return -1;
    }
}
