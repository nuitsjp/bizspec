using System.Text;
using YamlDotNet.Core.Events;

namespace BizSpec.Yaml.Editing;

internal static partial class YamlSourceTree
{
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
}
