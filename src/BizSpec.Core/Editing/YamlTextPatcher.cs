using System.Text;
using BizSpec.Core.Validation;
using BizSpec.Core.Loading;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Core.Editing;

public sealed record YamlEditRequest(
    string File,
    IReadOnlyList<string> Path,
    string Value,
    string? ExpectedVersion = null);

public sealed record YamlEditResult(
    bool Success,
    string? ErrorMessage = null,
    bool IsConflict = false);

/// <summary>
/// 分割 YAML ファイルの対象スカラー値だけを最小差分で書き戻すパッチャー。
/// コメント・他行のインデント・フロースタイル書式を壊さない。
/// </summary>
public sealed class YamlTextPatcher
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly HashSet<string> YamlReservedScalars = new(StringComparer.OrdinalIgnoreCase)
    {
        "true", "false", "null", "~", "yes", "no", "on", "off",
    };

    public YamlEditResult ApplyEdit(string modelRootDir, YamlEditRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.File) || request.Path is null || request.Path.Count == 0)
        {
            return new YamlEditResult(false, "ファイルパスまたは編集パスが空です。");
        }

        // Security boundary: allow edits only to existing .yaml files inside modelRootDir
        var fullRoot = Path.GetFullPath(modelRootDir);
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(fullRoot, request.File.Replace('/', Path.DirectorySeparatorChar)));

        if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return new YamlEditResult(false, "モデルディレクトリー外のファイルは編集できません。");
        }
        if (!candidate.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
        {
            return new YamlEditResult(false, $"対象 YAML ファイルが見つかりません: {request.File}");
        }

        var original = File.ReadAllText(candidate, Encoding.UTF8);
        if (request.ExpectedVersion is null || FileRevision.Hash(original) != request.ExpectedVersion)
            return new YamlEditResult(false, "外部でファイルが変更されています。再読み込みして変更内容を確認してください。", IsConflict: true);
        var patched = PatchText(original, request.Path, request.Value, out var error);
        if (patched is null)
        {
            return new YamlEditResult(false, error);
        }

        var relative = Path.GetRelativePath(fullRoot, candidate).Replace('\\', '/');
        var errors = relative == "layouts/class-diagram.yaml"
            ? YamlSchemaValidator.Validate(relative, patched).Where(d => d.Severity == DiagnosticSeverity.Error).ToList()
            : new ModelValidator().LoadAndValidate(fullRoot, new Dictionary<string, string> { [relative] = patched }).Errors.ToList();
        if (errors.Count > 0)
            return new YamlEditResult(false, string.Join("\n", errors.Select(d => $"{d.FilePath} ({d.Element}): {d.Message}")));
        var (saveError, isConflict) = FileRevision.Commit(candidate, request.ExpectedVersion, patched);
        return new YamlEditResult(saveError is null, saveError, isConflict);
    }

    public string? PatchText(string yamlText, IReadOnlyList<string> pathSegments, string newValue, out string? error)
    {
        error = null;
        YamlStream stream;
        try
        {
            stream = new YamlStream();
            stream.Load(new StringReader(yamlText));
        }
        catch (Exception ex)
        {
            error = $"YAML の解析に失敗しました: {ex.Message}";
            return null;
        }

        if (stream.Documents.Count == 0)
        {
            error = "YAML ドキュメントが空です。";
            return null;
        }

        string result;
        var target = ResolveNode(stream.Documents[0].RootNode, pathSegments, out var resolveError);
        if (target is null)
        {
            // 省略された任意項目（summary / description / expected 等）への書き戻し時は
            // 親マッピングが存在すれば最小差分でキーを新規挿入する。
            var lastSeg = pathSegments[^1];
            if (IsInsertableMappingKey(lastSeg))
            {
                var parent = pathSegments.Count == 1
                    ? stream.Documents[0].RootNode
                    : ResolveNode(stream.Documents[0].RootNode, pathSegments.Take(pathSegments.Count - 1).ToList(), out _);
                if (parent is YamlMappingNode parentMap)
                {
                    var inserted = InsertMappingKey(yamlText, parentMap, lastSeg, newValue, out error);
                    if (inserted is null)
                    {
                        return null;
                    }
                    result = inserted;
                }
                else
                {
                    error = resolveError;
                    return null;
                }
            }
            else
            {
                error = resolveError;
                return null;
            }
        }
        else
        {
            if (target is not YamlScalarNode scalar)
            {
                error = "編集対象がスカラー文字列ではありません。";
                return null;
            }

            var start = (int)scalar.Start.Index;
            var end = (int)scalar.End.Index;
            if (start < 0 || end < start || end > yamlText.Length)
            {
                error = "YAML ノードの位置を特定できませんでした。";
                return null;
            }

            if (scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded)
            {
                var patchedBlock = PatchBlockScalar(yamlText, scalar, start, end, newValue, out error);
                if (patchedBlock is null)
                {
                    return null;
                }
                result = patchedBlock;
            }
            else
            {
                // Preserve any trailing newline or whitespace outside the scalar value
                while (end > start && (yamlText[end - 1] == '\n' || yamlText[end - 1] == '\r'))
                {
                    end--;
                }

                // Reject accidental trailing comment capture on plain scalars
                var originalSlice = yamlText[start..end];
                var trimmedEnd = end;
                while (trimmedEnd > start && (yamlText[trimmedEnd - 1] == ' ' || yamlText[trimmedEnd - 1] == '\t'))
                {
                    trimmedEnd--;
                }
                end = trimmedEnd;

                var formatted = FormatScalar(newValue, originalSlice);
                result = string.Concat(yamlText.AsSpan(0, start), formatted, yamlText.AsSpan(end));
            }
        }

        // Verify round-trip parse before committing
        try
        {
            var verify = new YamlStream();
            verify.Load(new StringReader(result));
            var verifiedNode = ResolveNode(verify.Documents[0].RootNode, pathSegments, out var verifyErr) as YamlScalarNode;
            var expectedNormalized = newValue.Replace("\r\n", "\n").Replace('\r', '\n');
            var actualNormalized = (verifiedNode?.Value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            if (verifiedNode is null || !string.Equals(actualNormalized, expectedNormalized, StringComparison.Ordinal))
            {
                error = $"書き戻し検証に失敗しました: {verifyErr ?? "値が一致しません"}";
                return null;
            }
        }
        catch (Exception ex)
        {
            error = $"書き戻し後の YAML 検証に失敗しました: {ex.Message}";
            return null;
        }

        return result;
    }

    private static bool IsInsertableMappingKey(string segment) =>
        !string.IsNullOrWhiteSpace(segment)
        && !segment.StartsWith("id=", StringComparison.Ordinal)
        && !int.TryParse(segment, out _);

    private static string? InsertMappingKey(
        string yamlText,
        YamlMappingNode parentMap,
        string key,
        string newValue,
        out string? error)
    {
        error = null;
        var newline = yamlText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var formattedKey = CanBePlainScalar(key) ? key : FormatScalar(key, "\"\"");
        var formattedVal = FormatScalar(newValue, "");

        if (parentMap.Style == MappingStyle.Flow)
        {
            var searchStart = parentMap.Children.Count > 0
                ? GetSubtreeMaxEndIndex(parentMap)
                : (int)parentMap.Start.Index;
            searchStart = Math.Clamp(searchStart, 0, yamlText.Length);
            var closeBrace = yamlText.IndexOf('}', searchStart);
            if (closeBrace < 0)
            {
                error = $"キー '{key}' の挿入位置（フローマッピング終端）を特定できませんでした。";
                return null;
            }
            var insertPos = closeBrace;
            while (insertPos > 0 && (yamlText[insertPos - 1] == ' ' || yamlText[insertPos - 1] == '\t'))
            {
                insertPos--;
            }
            var insertion = parentMap.Children.Count == 0
                ? $" {formattedKey}: {formattedVal} "
                : $", {formattedKey}: {formattedVal}";
            return string.Concat(yamlText.AsSpan(0, insertPos), insertion, yamlText.AsSpan(insertPos));
        }

        // Block mapping
        var indent = 0;
        var lastEnd = GetSubtreeMaxEndIndex(parentMap);
        if (parentMap.Children.Count > 0)
        {
            var firstKey = parentMap.Children.Keys.First();
            indent = Math.Max(0, (int)firstKey.Start.Column - 1);
        }
        lastEnd = Math.Clamp(lastEnd, 0, yamlText.Length);

        var linePrefix = new string(' ', indent) + $"{formattedKey}: {formattedVal}";

        // Insert right after the line containing the last entry of parentMap
        int insertAt;
        if (lastEnd > 0 && yamlText[lastEnd - 1] == '\n')
        {
            insertAt = lastEnd;
            return string.Concat(yamlText.AsSpan(0, insertAt), linePrefix, newline, yamlText.AsSpan(insertAt));
        }

        var nextNl = yamlText.IndexOf('\n', lastEnd);
        if (nextNl >= 0)
        {
            insertAt = nextNl + 1;
            return string.Concat(yamlText.AsSpan(0, insertAt), linePrefix, newline, yamlText.AsSpan(insertAt));
        }

        // End of file without trailing newline
        return string.Concat(yamlText, newline, linePrefix, newline);
    }

    private static int GetSubtreeMaxEndIndex(YamlNode node)
    {
        var max = (int)node.End.Index;
        if (node is YamlMappingNode map)
        {
            foreach (var kv in map.Children)
            {
                max = Math.Max(max, GetSubtreeMaxEndIndex(kv.Key));
                max = Math.Max(max, GetSubtreeMaxEndIndex(kv.Value));
            }
        }
        else if (node is YamlSequenceNode seq)
        {
            foreach (var child in seq.Children)
            {
                max = Math.Max(max, GetSubtreeMaxEndIndex(child));
            }
        }
        return max;
    }

    private static string? PatchBlockScalar(
        string yamlText,
        YamlScalarNode scalar,
        int start,
        int rawEnd,
        string newValue,
        out string? error)
    {
        error = null;
        var newline = yamlText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var headerNl = yamlText.IndexOf('\n', start);
        var headerLineEnd = headerNl >= 0
            ? (headerNl > start && yamlText[headerNl - 1] == '\r' ? headerNl - 1 : headerNl)
            : Math.Min(rawEnd, yamlText.Length);
        var headerLine = yamlText[start..headerLineEnd];

        // Preserve any inline comment on the block header line (e.g., "| # 説明コメント", ">- # comment")
        var commentSuffix = "";
        var hashIdx = headerLine.IndexOf('#');
        if (hashIdx >= 0)
        {
            var commentStart = hashIdx;
            while (commentStart > 0 && (headerLine[commentStart - 1] == ' ' || headerLine[commentStart - 1] == '\t'))
            {
                commentStart--;
            }
            commentSuffix = headerLine[commentStart..];
        }

        // Determine parent line indentation and existing content indentation
        var lineStart = yamlText.LastIndexOf('\n', Math.Max(0, start - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var parentIndent = 0;
        while (lineStart + parentIndent < start && yamlText[lineStart + parentIndent] == ' ')
        {
            parentIndent++;
        }
        // Account for sequence item prefix like "  - |"
        if (lineStart + parentIndent + 1 < start && yamlText[lineStart + parentIndent] == '-' && yamlText[lineStart + parentIndent + 1] == ' ')
        {
            parentIndent += 2;
        }

        var end = rawEnd;
        while (end > start && (yamlText[end - 1] == '\n' || yamlText[end - 1] == '\r'))
        {
            end--;
        }

        var contentIndent = parentIndent + 2;
        if (headerNl >= 0 && headerNl + 1 < end)
        {
            var bodySlice = yamlText[(headerNl + 1)..end];
            foreach (var rawLine in bodySlice.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.Length == 0 || line.All(c => c == ' ')) continue;
                var leading = 0;
                while (leading < line.Length && line[leading] == ' ') leading++;
                if (leading > parentIndent)
                {
                    contentIndent = leading;
                }
                break;
            }
        }

        var normalized = newValue.Replace("\r\n", "\n").Replace('\r', '\n');
        var trailingNewlines = 0;
        for (var i = normalized.Length - 1; i >= 0 && normalized[i] == '\n'; i--)
        {
            trailingNewlines++;
        }

        string chomp;
        string[] bodyLines;
        if (normalized.Length == 0)
        {
            chomp = "-";
            bodyLines = [];
        }
        else if (trailingNewlines == 0)
        {
            chomp = "-";
            bodyLines = normalized.Split('\n');
        }
        else if (trailingNewlines == 1)
        {
            chomp = "";
            bodyLines = normalized[..^1].Split('\n');
        }
        else
        {
            chomp = "+";
            bodyLines = normalized[..^1].Split('\n');
        }

        // Preserve folded style (>) when single-line; use literal style (|) for multi-line to round-trip newlines exactly
        var styleChar = scalar.Style == ScalarStyle.Folded && bodyLines.Length <= 1 ? '>' : '|';

        var needsExplicitIndent = bodyLines.Length > 0 && bodyLines[0].Length > 0 && bodyLines[0][0] == ' ';
        var relIndent = Math.Clamp(contentIndent - parentIndent, 1, 9);
        var indentIndicator = needsExplicitIndent ? relIndent.ToString() : "";

        var sb = new StringBuilder();
        sb.Append(styleChar);
        sb.Append(indentIndicator);
        sb.Append(chomp);
        sb.Append(commentSuffix);

        if (bodyLines.Length > 0)
        {
            var indentStr = new string(' ', contentIndent);
            foreach (var line in bodyLines)
            {
                sb.Append(newline);
                if (line.Length > 0)
                {
                    sb.Append(indentStr);
                    sb.Append(line);
                }
            }
        }

        return string.Concat(yamlText.AsSpan(0, start), sb.ToString(), yamlText.AsSpan(end));
    }

    private static YamlNode? ResolveNode(YamlNode root, IReadOnlyList<string> segments, out string? error)
    {
        error = null;
        var current = root;

        foreach (var seg in segments)
        {
            if (seg.StartsWith("id=", StringComparison.Ordinal))
            {
                var targetId = seg[3..];
                if (current is not YamlSequenceNode seq)
                {
                    error = $"セグメント '{seg}' に対して配列が見つかりません。";
                    return null;
                }
                YamlNode? matched = null;
                foreach (var child in seq.Children)
                {
                    if (child is YamlMappingNode map &&
                        map.Children.TryGetValue(new YamlScalarNode("id"), out var idNode) &&
                        idNode is YamlScalarNode idScalar &&
                        string.Equals(idScalar.Value, targetId, StringComparison.Ordinal))
                    {
                        matched = map;
                        break;
                    }
                }
                if (matched is null)
                {
                    error = $"配列内に id='{targetId}' の要素が見つかりません。";
                    return null;
                }
                current = matched;
            }
            else if (int.TryParse(seg, out var idx))
            {
                if (current is not YamlSequenceNode seq || idx < 0 || idx >= seq.Children.Count)
                {
                    error = $"配列インデックス '{idx}' が範囲外です。";
                    return null;
                }
                current = seq.Children[idx];
            }
            else
            {
                if (current is not YamlMappingNode map ||
                    !map.Children.TryGetValue(new YamlScalarNode(seg), out var next))
                {
                    error = $"キー '{seg}' が見つかりません。";
                    return null;
                }
                current = next;
            }
        }

        return current;
    }

    private static string FormatScalar(string value, string originalSlice)
    {
        var singleLine = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var forceQuotes = originalSlice.Length >= 2 && (originalSlice[0] == '"' || originalSlice[0] == '\'');

        if (!forceQuotes && CanBePlainScalar(singleLine))
        {
            return singleLine;
        }

        // Safe YAML double-quoted string
        var sb = new StringBuilder(singleLine.Length + 4);
        sb.Append('"');
        foreach (var ch in singleLine)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(ch); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static bool CanBePlainScalar(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        if (s.Contains('\n') || s.Contains('\t')) return false;
        if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1])) return false;
        if (YamlReservedScalars.Contains(s)) return false;
        if (double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out _)) return false;

        // Disallow leading YAML indicators
        if ("-?:,[]{}#&*!|>'\"%@`".Contains(s[0])) return false;
        // Disallow flow/mapping/comment constructs inside plain scalar
        if (s.Contains(": ") || s.EndsWith(':') || s.Contains(" #") || s.Contains(',') || s.Contains('[') || s.Contains(']') || s.Contains('{') || s.Contains('}'))
        {
            return false;
        }
        return true;
    }
}
