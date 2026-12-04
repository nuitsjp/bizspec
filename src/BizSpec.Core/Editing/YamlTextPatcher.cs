using System.Globalization;
using System.Text;
using BizSpec.Core.Loading;
using BizSpec.Core.Validation;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace BizSpec.Core.Editing;

public sealed record YamlEditRequest(
    string File,
    IReadOnlyList<string> Path,
    string Value,
    string? ExpectedVersion = null);

public sealed record YamlEditResult(
    bool Success,
    string? ErrorMessage = null,
    bool IsConflict = false,
    string? NewVersion = null);

/// <summary>
/// 分割 YAML ファイルの対象スカラー値だけを最小差分で書き戻すパッチャー。
/// コメント・他行のインデント・フロースタイル書式・アンカーとエイリアスを壊さない。
/// </summary>
public sealed class YamlTextPatcher
{
    public YamlEditResult ApplyEdit(string modelRootDir, YamlEditRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.File) || request.Path is null || request.Path.Count == 0)
        {
            return new YamlEditResult(false, "ファイルパスまたは編集パスが空です。");
        }

        // Security boundary: allow edits only to existing known model .yaml files inside modelRootDir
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

        var relative = Path.GetRelativePath(fullRoot, candidate).Replace('\\', '/');
        if (!YamlSchemaValidator.IsKnownModelFile(relative))
        {
            return new YamlEditResult(false, $"編集対象のモデルファイルではありません: {relative}");
        }

        if (!FileRevision.TryReadText(candidate, out var original, out var readError) || original is null)
        {
            return new YamlEditResult(false, readError ?? $"対象 YAML ファイルが見つかりません: {request.File}");
        }
        if (request.ExpectedVersion is null || FileRevision.Hash(original) != request.ExpectedVersion)
            return new YamlEditResult(false, "外部でファイルが変更されています。再読み込みして変更内容を確認してください。", IsConflict: true);
        var patched = PatchText(original, request.Path, request.Value, out var error);
        if (patched is null)
        {
            return new YamlEditResult(false, error);
        }

        var errors = string.Equals(relative, "layouts/class-diagram.yaml", StringComparison.Ordinal)
            ? YamlSchemaValidator.Validate(relative, patched).Where(d => d.Severity == DiagnosticSeverity.Error).ToList()
            : new ModelValidator().LoadAndValidate(fullRoot, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [relative] = patched }).Errors.ToList();
        if (errors.Count > 0)
            return new YamlEditResult(false, string.Join("\n", errors.Select(d => $"{d.FilePath} ({d.Element}): {d.Message}")));
        var (saveError, isConflict, newVersion) = FileRevision.Commit(candidate, request.ExpectedVersion, patched);
        return new YamlEditResult(saveError is null, saveError, isConflict, newVersion);
    }

    public string? PatchText(string yamlText, IReadOnlyList<string> pathSegments, string newValue, out string? error)
    {
        error = null;
        YamlSourceDocument doc;
        try
        {
            doc = YamlSourceTree.Parse(yamlText);
        }
        catch (Exception ex)
        {
            error = $"YAML の解析に失敗しました: {ex.Message}";
            return null;
        }

        var workingText = yamlText;
        var resolved = YamlSourceTree.Resolve(doc.Root, pathSegments);

        string result;
        if (resolved.FirstAlias is not null)
        {
            // パス上にエイリアス (*anchor) がある場合は参照先アンカーを触らず、エイリアス自身の位置だけを実体化・更新する
            var alias = resolved.FirstAlias;
            var allowInsert = resolved.Target is null
                && IsInsertableMappingKey(pathSegments[^1])
                && resolved.Parent is YamlSourceMapping;
            if (resolved.Target is not null && resolved.Target is not YamlSourceScalar)
            {
                error = "編集対象がスカラー文字列ではありません。";
                return null;
            }
            if (resolved.Target is null && !allowInsert)
            {
                error = resolved.Error ?? "編集対象が見つかりません。";
                return null;
            }

            var replacement = resolved.RemainingAfterAlias.Count == 0
                ? FormatScalar(newValue, "")
                : YamlSourceTree.CloneAndPatchScalarToFlow(alias.Target, resolved.RemainingAfterAlias, newValue, allowInsert, out error);
            if (replacement is null)
            {
                return null;
            }
            result = string.Concat(workingText.AsSpan(0, alias.StartIndex), replacement, workingText.AsSpan(alias.EndIndex));
        }
        else
        {
            // 編集対象またはその祖先に外部から参照されているアンカーがある場合、外部エイリアスを先に展開して保護する
            var affectedAnchors = new HashSet<YamlSourceNode>(ReferenceEqualityComparer.Instance);
            foreach (var anc in resolved.Ancestors)
            {
                if (!string.IsNullOrEmpty(anc.Anchor)) affectedAnchors.Add(anc);
            }
            if (resolved.Target is not null && !string.IsNullOrEmpty(resolved.Target.Anchor))
            {
                affectedAnchors.Add(resolved.Target);
            }

            if (affectedAnchors.Count > 0)
            {
                var rangeNode = resolved.Target ?? resolved.Parent ?? doc.Root;
                var rangeStart = rangeNode.AnchorTokenStart >= 0 ? Math.Min(rangeNode.AnchorTokenStart, rangeNode.StartIndex) : rangeNode.StartIndex;
                var rangeEnd = YamlSourceTree.ComputeEnd(workingText, rangeNode);
                var detached = YamlSourceTree.DetachExternalAliases(workingText, doc, affectedAnchors, rangeStart, rangeEnd);
                if (!string.Equals(detached, workingText, StringComparison.Ordinal))
                {
                    workingText = detached;
                    doc = YamlSourceTree.Parse(workingText);
                    resolved = YamlSourceTree.Resolve(doc.Root, pathSegments);
                }
            }

            if (resolved.Target is null)
            {
                // 省略された任意項目（summary / description / expected 等）への書き戻し時は
                // 親マッピングが存在すれば最小差分でキーを新規挿入する。
                var lastSeg = pathSegments[^1];
                if (IsInsertableMappingKey(lastSeg))
                {
                    var parentRes = pathSegments.Count == 1
                        ? new YamlResolveResult(doc.Root, null, null, [], [], null)
                        : YamlSourceTree.Resolve(doc.Root, pathSegments.Take(pathSegments.Count - 1).ToList());
                    if (parentRes.Target is YamlSourceMapping parentMap)
                    {
                        var inserted = InsertMappingKey(workingText, parentMap, lastSeg, newValue, out error);
                        if (inserted is null)
                        {
                            return null;
                        }
                        result = inserted;
                    }
                    else
                    {
                        error = resolved.Error;
                        return null;
                    }
                }
                else
                {
                    error = resolved.Error;
                    return null;
                }
            }
            else
            {
                if (resolved.Target is not YamlSourceScalar scalar)
                {
                    error = "編集対象がスカラー文字列ではありません。";
                    return null;
                }

                var start = SkipScalarProperties(workingText, scalar);
                var end = scalar.EndIndex;
                if (start < 0 || end < start || end > workingText.Length)
                {
                    error = "YAML ノードの位置を特定できませんでした。";
                    return null;
                }

                if (scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded)
                {
                    var patchedBlock = PatchBlockScalar(workingText, scalar, start, end, newValue, out error);
                    if (patchedBlock is null)
                    {
                        return null;
                    }
                    result = patchedBlock;
                }
                else
                {
                    // Preserve any trailing newline or whitespace outside the scalar value
                    while (end > start && (workingText[end - 1] == '\n' || workingText[end - 1] == '\r'))
                    {
                        end--;
                    }

                    // Reject accidental trailing comment capture on plain scalars
                    var originalSlice = workingText[start..end];
                    var trimmedEnd = end;
                    while (trimmedEnd > start && (workingText[trimmedEnd - 1] == ' ' || workingText[trimmedEnd - 1] == '\t'))
                    {
                        trimmedEnd--;
                    }
                    end = trimmedEnd;

                    var formatted = FormatScalar(newValue, originalSlice);
                    // タグ・アンカーのみで値本体が空のスカラー（例: "summary: !!str"）では区切り空白を補う
                    var needsSepSpace = start == end && start > 0 && !char.IsWhiteSpace(workingText[start - 1]);
                    result = string.Concat(workingText.AsSpan(0, start), needsSepSpace ? " " : "", formatted, workingText.AsSpan(end));
                }
            }
        }

        // Verify round-trip parse before committing
        try
        {
            var verifyDoc = YamlSourceTree.Parse(result);
            var verifiedRes = YamlSourceTree.Resolve(verifyDoc.Root, pathSegments);
            var verifiedNode = verifiedRes.Target as YamlSourceScalar;
            var expectedNormalized = newValue.Replace("\r\n", "\n").Replace('\r', '\n');
            var actualNormalized = (verifiedNode?.Value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            if (verifiedNode is null || !string.Equals(actualNormalized, expectedNormalized, StringComparison.Ordinal))
            {
                error = $"書き戻し検証に失敗しました: {verifiedRes.Error ?? "値が一致しません"}";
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

    private static int SkipScalarProperties(string yamlText, YamlSourceScalar scalar)
    {
        var needAnchor = !string.IsNullOrEmpty(scalar.Anchor);
        var needTag = !string.IsNullOrEmpty(scalar.Tag);
        var i = Math.Clamp(scalar.StartIndex, 0, yamlText.Length);
        if (!needAnchor && !needTag) return i;

        var limit = Math.Clamp(scalar.EndIndex, i, yamlText.Length);

        void SkipTrivia()
        {
            while (i < limit)
            {
                if (yamlText[i] is ' ' or '\t' or '\r' or '\n')
                {
                    i++;
                    continue;
                }
                if (yamlText[i] == '#' && (i == 0 || yamlText[i - 1] is ' ' or '\t' or '\r' or '\n'))
                {
                    while (i < limit && yamlText[i] != '\n') i++;
                    continue;
                }
                break;
            }
        }

        while (i < limit && (needAnchor || needTag))
        {
            SkipTrivia();
            if (needAnchor && i < limit && yamlText[i] == '&')
            {
                while (i < limit && !char.IsWhiteSpace(yamlText[i])) i++;
                needAnchor = false;
                continue;
            }
            if (needTag && i < limit && yamlText[i] == '!')
            {
                if (i + 1 < limit && yamlText[i + 1] == '<')
                {
                    var close = yamlText.IndexOf('>', i + 2);
                    i = close >= 0 && close < limit ? close + 1 : limit;
                }
                else
                {
                    while (i < limit && !char.IsWhiteSpace(yamlText[i])) i++;
                }
                needTag = false;
                continue;
            }
            break;
        }

        var afterProps = i;
        SkipTrivia();
        // プロパティの後ろに値トークンが無い（空スカラー: 例 "summary: !!str\n"）場合は改行の手前に留める
        return i >= limit ? afterProps : i;
    }

    private static bool IsInsertableMappingKey(string segment) =>
        !string.IsNullOrWhiteSpace(segment)
        && !segment.StartsWith("id=", StringComparison.Ordinal)
        && !int.TryParse(segment, out _);

    private static string? InsertMappingKey(
        string yamlText,
        YamlSourceMapping parentMap,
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
            int closeBrace;
            try
            {
                closeBrace = YamlMappingPatcher.FindMatchingFlowEnd(yamlText, parentMap.StartIndex, '{', '}') - 1;
            }
            catch (InvalidOperationException)
            {
                error = $"キー '{key}' の挿入位置（フローマッピング終端）を特定できませんでした。";
                return null;
            }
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
                insertion = $" {formattedKey}: {formattedVal} ";
            }
            else if (prevNonWs >= 0 && yamlText[prevNonWs] == ',')
            {
                insertion = $" {formattedKey}: {formattedVal}";
            }
            else
            {
                insertion = $", {formattedKey}: {formattedVal}";
            }
            return string.Concat(yamlText.AsSpan(0, insertPos), insertion, yamlText.AsSpan(insertPos));
        }

        // Block mapping
        var indent = 0;
        var lastEnd = YamlSourceTree.ComputeEnd(yamlText, parentMap);
        if (parentMap.Entries.Count > 0)
        {
            var firstKey = parentMap.Entries[0].Key;
            indent = Math.Max(0, firstKey.StartColumn - 1);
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

    private static string? PatchBlockScalar(
        string yamlText,
        YamlSourceScalar scalar,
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
        var parentAnchorPos = Math.Clamp(scalar.StartIndex, 0, yamlText.Length);
        var lineStart = yamlText.LastIndexOf('\n', Math.Max(0, parentAnchorPos - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var parentIndent = 0;
        while (lineStart + parentIndent < parentAnchorPos && yamlText[lineStart + parentIndent] == ' ')
        {
            parentIndent++;
        }
        // Account for sequence item prefix like "  - |" or "  -  name: |"
        if (lineStart + parentIndent + 1 < parentAnchorPos
            && yamlText[lineStart + parentIndent] == '-'
            && yamlText[lineStart + parentIndent + 1] == ' ')
        {
            parentIndent++;
            while (lineStart + parentIndent < parentAnchorPos && yamlText[lineStart + parentIndent] == ' ')
            {
                parentIndent++;
            }
        }

        var end = Math.Clamp(rawEnd, start, yamlText.Length);
        var hadTrailingNewline = end > start && (yamlText[end - 1] == '\n' || yamlText[end - 1] == '\r');
        var needsTerminatingNewline = hadTrailingNewline || end < yamlText.Length;

        var contentEnd = end;
        while (contentEnd > start && (yamlText[contentEnd - 1] == '\n' || yamlText[contentEnd - 1] == '\r'))
        {
            contentEnd--;
        }

        var contentIndent = parentIndent + 2;
        if (headerNl >= 0 && headerNl + 1 < contentEnd)
        {
            var bodySlice = yamlText[(headerNl + 1)..contentEnd];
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

        var contentPart = trailingNewlines > 0 ? normalized[..^trailingNewlines] : normalized;
        var candidateLines = contentPart.Length == 0 ? Array.Empty<string>() : contentPart.Split('\n');
        var hasSpaceOnlyLine = candidateLines.Any(l => l.Length > 0 && l.All(c => c == ' '));

        // 改行・空白のみの文字列、スペースのみの行、制御文字・Unicode 行区切りを含む場合はダブルクォートスカラーで安全に往復する
        if ((normalized.Length > 0 && normalized.All(c => c is '\n' or ' '))
            || hasSpaceOnlyLine
            || normalized.Any(c => (char.IsControl(c) && c != '\n' && c != '\t') || c is '\u0085' or '\u2028' or '\u2029'))
        {
            var quoted = FormatScalar(normalized, "\"\"") + commentSuffix + (needsTerminatingNewline ? newline : "");
            return string.Concat(yamlText.AsSpan(0, start), quoted, yamlText.AsSpan(end));
        }

        string chomp;
        string[] bodyLines;
        int trailingNewlineCountToEmit;
        if (normalized.Length == 0)
        {
            chomp = "-";
            bodyLines = [];
            trailingNewlineCountToEmit = needsTerminatingNewline ? 1 : 0;
        }
        else if (trailingNewlines == 0)
        {
            chomp = "-";
            bodyLines = candidateLines;
            trailingNewlineCountToEmit = needsTerminatingNewline ? 1 : 0;
        }
        else if (trailingNewlines == 1)
        {
            chomp = "";
            bodyLines = candidateLines;
            trailingNewlineCountToEmit = 1;
        }
        else
        {
            chomp = "+";
            bodyLines = candidateLines;
            trailingNewlineCountToEmit = trailingNewlines;
        }

        // Preserve folded style (>) when single-line; use literal style (|) for multi-line to round-trip newlines exactly
        var styleChar = scalar.Style == ScalarStyle.Folded && bodyLines.Length <= 1 ? '>' : '|';

        // YAML block scalar auto-indentation inspects the first non-empty line, so leading empty lines
        // followed by a space-prefixed line also require an explicit indentation indicator.
        var firstNonEmpty = bodyLines.FirstOrDefault(l => l.Length > 0);
        var needsExplicitIndent = firstNonEmpty is not null && firstNonEmpty[0] == ' ';
        var relIndent = Math.Clamp(contentIndent - parentIndent, 1, 9);
        if (needsExplicitIndent)
        {
            contentIndent = parentIndent + relIndent;
        }
        var indentIndicator = needsExplicitIndent ? relIndent.ToString(CultureInfo.InvariantCulture) : "";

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
        for (var i = 0; i < trailingNewlineCountToEmit; i++)
        {
            sb.Append(newline);
        }

        return string.Concat(yamlText.AsSpan(0, start), sb.ToString(), yamlText.AsSpan(end));
    }

    private static string FormatScalar(string value, string originalSlice) =>
        YamlSourceTree.FormatScalar(value, originalSlice);

    private static bool CanBePlainScalar(string s) =>
        YamlSourceTree.CanBePlainScalar(s);
}
