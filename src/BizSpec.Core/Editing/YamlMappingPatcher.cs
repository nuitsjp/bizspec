using System.Text.Json;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Core.Editing;

internal static class YamlMappingPatcher
{
    // Replace only one mapping entry, keeping the surrounding source and comments.
    public static string Set(string text, IReadOnlyList<string> path, string? flowValue)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        var mapping = (YamlMappingNode)stream.Documents.Single().RootNode;
        for (var i = 0; i < path.Count - 1; i++)
        {
            var key = new YamlScalarNode(path[i]);
            if (!mapping.Children.TryGetValue(key, out var child))
            {
                if (flowValue is null) return text;
                var nested = flowValue;
                for (var j = path.Count - 1; j > i; j--)
                    nested = "{" + JsonSerializer.Serialize(path[j]) + ": " + nested + "}";
                return Set(text, path.Take(i + 1).ToArray(), nested);
            }
            mapping = (YamlMappingNode)child;
        }
        var entry = mapping.Children.FirstOrDefault(p => p.Key is YamlScalarNode s && s.Value == path[^1]);
        if (entry.Key is not null)
        {
            var start = (int)entry.Value.Start.Index;
            var end = End(text, entry.Value);
            if (flowValue is not null)
            {
                if (entry.Value is YamlMappingNode { Style: MappingStyle.Block })
                {
                    // A block value starts on the following line; locate the actual ':' after the key
                    // and preserve any inline comment on the key line.
                    var colon = FindColonAfter(text, (int)entry.Key.End.Index);
                    if (colon < 0)
                        throw new InvalidOperationException("ブロックマッピングのコロン位置を特定できませんでした。");
                    var headerComment = ExtractHeaderInlineComment(text, colon + 1);
                    if (end < text.Length && text[end] == '\r') end++;
                    if (end < text.Length && text[end] == '\n') end++;
                    return text[..(colon + 1)] + " " + flowValue + headerComment + newline + text[end..];
                }
                return text[..start] + flowValue + text[end..];
            }
            start = (int)entry.Key.Start.Index;
            if (mapping.Children.Count == 1 && path.Count > 1)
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
            var check = new YamlStream();
            check.Load(new StringReader(result));
            var parent = (YamlMappingNode)check.Documents[0].RootNode;
            foreach (var segment in path.Take(path.Count - 1))
                parent = (YamlMappingNode)parent.Children[new YamlScalarNode(segment)];
            return parent.Children.Count == 0 ? Set(text, path.Take(path.Count - 1).ToArray(), "{}") : result;
        }
        if (flowValue is null) return text;
        var name = JsonSerializer.Serialize(path[^1]);
        if (mapping.Style == MappingStyle.Flow)
        {
            var closeBrace = End(text, mapping) - 1;
            var insert = closeBrace;
            while (insert > 0 && (text[insert - 1] == ' ' || text[insert - 1] == '\t')) insert--;
            var prevNonWs = insert - 1;
            while (prevNonWs >= 0 && char.IsWhiteSpace(text[prevNonWs])) prevNonWs--;
            var needsComma = mapping.Children.Count > 0 && prevNonWs >= 0 && text[prevNonWs] != ',' && text[prevNonWs] != '{';
            var prefix = mapping.Children.Count == 0 ? "" : (needsComma ? ", " : " ");
            return text[..insert] + prefix + name + ": " + flowValue + text[insert..];
        }
        var position = End(text, mapping);
        // If End already points at the start of the next line, insert directly there;
        // otherwise advance past the current line (including any inline comment).
        if (!(position > 0 && text[position - 1] == '\n'))
        {
            var lineEnd = text.IndexOf('\n', position);
            position = lineEnd >= 0 ? lineEnd + 1 : text.Length;
        }
        var indentation = new string(' ', Math.Max(0, (int)mapping.Start.Column - 1));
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

    internal static int End(string text, YamlNode node)
    {
        if (node is YamlMappingNode { Style: MappingStyle.Flow })
            return FindMatchingFlowEnd(text, (int)node.Start.Index, '{', '}');
        if (node is YamlSequenceNode { Style: SequenceStyle.Flow })
            return FindMatchingFlowEnd(text, (int)node.Start.Index, '[', ']');

        var end = (int)node.End.Index;
        if (node is YamlMappingNode map)
        {
            foreach (var pair in map.Children)
                end = Math.Max(end, Math.Max(End(text, pair.Key), End(text, pair.Value)));
        }
        else if (node is YamlSequenceNode sequence)
        {
            foreach (var child in sequence.Children)
                end = Math.Max(end, End(text, child));
        }
        return end;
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
