using System.Text;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Core.Editing;

public sealed record YamlEditRequest(
    string File,
    IReadOnlyList<string> Path,
    string Value);

public sealed record YamlEditResult(
    bool Success,
    string? ErrorMessage = null);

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
        if (string.IsNullOrWhiteSpace(request.File) || request.Path.Count == 0)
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
        var patched = PatchText(original, request.Path, request.Value, out var error);
        if (patched is null)
        {
            return new YamlEditResult(false, error);
        }

        File.WriteAllText(candidate, patched, Utf8NoBom);
        return new YamlEditResult(true);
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

        var target = ResolveNode(stream.Documents[0].RootNode, pathSegments, out error);
        if (target is null)
        {
            return null;
        }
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
        var result = string.Concat(yamlText.AsSpan(0, start), formatted, yamlText.AsSpan(end));

        // Verify round-trip parse before committing
        try
        {
            var verify = new YamlStream();
            verify.Load(new StringReader(result));
            var verifiedNode = ResolveNode(verify.Documents[0].RootNode, pathSegments, out var verifyErr) as YamlScalarNode;
            if (verifiedNode is null || !string.Equals(verifiedNode.Value ?? "", newValue, StringComparison.Ordinal))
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
