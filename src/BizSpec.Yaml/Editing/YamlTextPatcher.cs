using System.Globalization;
using System.Text;
using BizSpec.Yaml.Loading;
using BizSpec.Core.Validation;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Yaml.Editing;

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
    public YamlEditResult ApplyEdit(string modelRootDir, YamlEditRequest request) =>
        ApplyEditWithValidation(modelRootDir, request, loadImages: false).Result;

    internal (YamlEditResult Result, ValidationResult? Validation, string? FullPath) ApplyEditWithValidation(
        string modelRootDir,
        YamlEditRequest request,
        bool loadImages = true,
        Dictionary<string, ValidatedYaml>? cache = null)
    {
        if (string.IsNullOrWhiteSpace(request.File) || request.Path is null || request.Path.Count == 0)
        {
            return (new YamlEditResult(false, "ファイルパスまたは編集パスが空です。"), null, null);
        }

        // Security boundary: allow edits only to existing known model .yaml files inside modelRootDir
        var fullRoot = Path.GetFullPath(modelRootDir);
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(fullRoot, request.File.Replace('/', Path.DirectorySeparatorChar)));

        if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return (new YamlEditResult(false, "モデルディレクトリー外のファイルは編集できません。"), null, null);
        }
        if (!candidate.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
        {
            return (new YamlEditResult(false, $"対象 YAML ファイルが見つかりません: {request.File}"), null, null);
        }

        var relative = Path.GetRelativePath(fullRoot, candidate).Replace('\\', '/');
        if (!YamlSchemaValidator.IsKnownModelFile(relative))
        {
            return (new YamlEditResult(false, $"編集対象のモデルファイルではありません: {relative}"), null, null);
        }

        if (!FileRevision.TryReadText(candidate, out var original, out var readError) || original is null)
        {
            return (new YamlEditResult(false, readError ?? $"対象 YAML ファイルが見つかりません: {request.File}"), null, null);
        }
        if (request.ExpectedVersion is null || FileRevision.Hash(original) != request.ExpectedVersion)
            return (new YamlEditResult(false, "外部でファイルが変更されています。再読み込みして変更内容を確認してください。", IsConflict: true), null, null);

        if (PatchAndVerify(original, request.Path, request.Value, out var error) is not { } patch)
        {
            return (new YamlEditResult(false, error), null, null);
        }

        ValidationResult? validation = null;
        if (string.Equals(relative, "layouts/class-diagram.yaml", StringComparison.Ordinal))
        {
            var (_, diagnostics) = YamlSchemaValidator.ValidateAndParse(relative, patch.Text, parsed: patch.Document);
            var layoutErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (layoutErrors.Count > 0)
            {
                return (new YamlEditResult(false, string.Join("\n", layoutErrors.Select(d => $"{d.FilePath} ({d.Element}): {d.Message}"))), null, null);
            }
        }
        else
        {
            validation = YamlModelValidator.LoadAndValidate(
                fullRoot,
                new PendingYaml(relative, patch.Text, patch.Document),
                loadImages: loadImages, cache: cache);
            if (!validation.IsValid)
            {
                return (new YamlEditResult(false, string.Join("\n", validation.Errors.Select(d => $"{d.FilePath} ({d.Element}): {d.Message}"))), null, null);
            }
        }

        var (saveError, isConflict, newVersion) = FileRevision.Commit(candidate, request.ExpectedVersion, patch.Text);
        return (new YamlEditResult(saveError is null, saveError, isConflict, newVersion), saveError is null ? validation : null, candidate);
    }

    public string? PatchText(string yamlText, IReadOnlyList<string> pathSegments, string newValue, out string? error) =>
        PatchAndVerify(yamlText, pathSegments, newValue, out error)?.Text;

    private static (string Text, YamlDocument Document)? PatchAndVerify(
        string yamlText, IReadOnlyList<string> pathSegments, string newValue, out string? error)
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
                && resolved.Ancestors.Count == pathSegments.Count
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
                ? YamlSourceTree.FormatScalar(newValue, "")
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
            var rangeNode = resolved.Target ?? resolved.Parent ?? doc.Root;
            var rangeStart = rangeNode.AnchorTokenStart >= 0 ? Math.Min(rangeNode.AnchorTokenStart, rangeNode.StartIndex) : rangeNode.StartIndex;
            var rangeEnd = YamlSourceTree.ComputeEnd(workingText, rangeNode);
            var detached = YamlSourceTree.DetachAffectedExternalAliases(workingText, doc, resolved.Ancestors, rangeStart, rangeEnd, resolved.Target);
            if (!string.Equals(detached, workingText, StringComparison.Ordinal))
            {
                workingText = detached;
                doc = YamlSourceTree.Parse(workingText);
                resolved = YamlSourceTree.Resolve(doc.Root, pathSegments);
            }

            if (resolved.Target is null)
            {
                // 省略された任意項目（summary / description / expected 等）への書き戻し時は
                // 親マッピングが存在すれば最小差分でキーを新規挿入する。
                var lastSeg = pathSegments[^1];
                if (IsInsertableMappingKey(lastSeg)
                    && resolved.Ancestors.Count == pathSegments.Count
                    && resolved.Parent is YamlSourceMapping parentMap)
                {
                    try
                    {
                        var newline = YamlSourceTree.DetectNewline(workingText);
                        var formattedKey = YamlSourceTree.FormatKey(lastSeg);
                        var formattedVal = YamlSourceTree.FormatScalar(newValue, "");
                        result = YamlSourceTree.InsertMappingEntry(workingText, parentMap, formattedKey, formattedVal, newline, padEmptyFlow: true);
                    }
                    catch (InvalidOperationException)
                    {
                        error = $"キー '{lastSeg}' の挿入位置（フローマッピング終端）を特定できませんでした。";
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
                    result = PatchBlockScalar(workingText, scalar, start, end, newValue);
                }
                else
                {
                    // Preserve any trailing newline or whitespace outside the scalar value
                    while (end > start && (workingText[end - 1] == '\n' || workingText[end - 1] == '\r'))
                    {
                        end--;
                    }

                    // 空のタグ/アンカー付きスカラーの後ろに行末コメントが続く場合（例: "summary: !!str # comment"）はコメントを保持する
                    if (string.IsNullOrEmpty(scalar.Value)
                        && (!string.IsNullOrEmpty(scalar.Tag) || !string.IsNullOrEmpty(scalar.Anchor)))
                    {
                        var commentStart = start;
                        while (commentStart < end && workingText[commentStart] is ' ' or '\t') commentStart++;
                        if (commentStart < end && workingText[commentStart] == '#')
                        {
                            end = start;
                        }
                    }

                    // Reject accidental trailing comment capture on plain scalars
                    var originalSlice = workingText[start..end];
                    var trimmedEnd = end;
                    while (trimmedEnd > start && (workingText[trimmedEnd - 1] == ' ' || workingText[trimmedEnd - 1] == '\t'))
                    {
                        trimmedEnd--;
                    }
                    end = trimmedEnd;

                    var formatted = YamlSourceTree.FormatScalar(newValue, originalSlice);
                    // タグ・アンカーのみで値本体が空のスカラー（例: "summary: !!str"）では区切り空白を補う
                    var needsSepSpace = start == end && start > 0 && !char.IsWhiteSpace(workingText[start - 1]);
                    result = string.Concat(workingText.AsSpan(0, start), needsSepSpace ? " " : "", formatted, workingText.AsSpan(end));
                }
            }
        }

        // 書き戻した値と、保存前のスキーマ検証で同じ解析結果を使う。
        try
        {
            var parsed = YamlSchemaValidator.ParseDocument(result);
            var verifiedNode = FindScalar(parsed.RootNode, pathSegments);
            var expectedNormalized = YamlSourceTree.NormalizeLineEndings(newValue);
            var actualNormalized = YamlSourceTree.NormalizeLineEndings(verifiedNode?.Value ?? "");
            if (verifiedNode is null || !string.Equals(actualNormalized, expectedNormalized, StringComparison.Ordinal))
            {
                error = "書き戻し検証に失敗しました: 値が一致しません";
                return null;
            }
            return (result, parsed);
        }
        catch (Exception ex)
        {
            error = $"書き戻し後の YAML 検証に失敗しました: {ex.Message}";
            return null;
        }
    }

    private static YamlScalarNode? FindScalar(YamlNode root, IReadOnlyList<string> path)
    {
        // スキーマ検証と同じく、明示タグが付いたキーも文字列の値で照合する。
        static YamlNode? Value(YamlMappingNode map, string key)
        {
            foreach (var (name, value) in map.Children)
                if (name is YamlScalarNode scalar && scalar.Value == key) return value;
            return null;
        }

        YamlNode? node = root;
        foreach (var part in path)
        {
            node = node switch
            {
                YamlMappingNode map => Value(map, part),
                YamlSequenceNode seq when part.StartsWith("id=", StringComparison.Ordinal) =>
                    seq.Children.OfType<YamlMappingNode>().FirstOrDefault(item =>
                        Value(item, "id") is YamlScalarNode id && part.AsSpan(3).SequenceEqual(id.Value)),
                YamlSequenceNode seq when int.TryParse(part, out var i) => seq.Children.ElementAtOrDefault(i),
                _ => null,
            };
            if (node is null) return null;
        }
        return node as YamlScalarNode;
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

    private static string PatchBlockScalar(
        string yamlText,
        YamlSourceScalar scalar,
        int start,
        int rawEnd,
        string newValue)
    {
        var newline = YamlSourceTree.DetectNewline(yamlText);
        var headerNl = yamlText.IndexOf('\n', start);
        var commentSuffix = YamlSourceTree.ExtractHeaderInlineComment(yamlText, start);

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

        var normalized = YamlSourceTree.NormalizeLineEndings(newValue);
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
            var quoted = YamlSourceTree.FormatScalar(normalized, "\"\"") + commentSuffix + (needsTerminatingNewline ? newline : "");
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
}
