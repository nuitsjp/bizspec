using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;

namespace BizSpec.Yaml.Editing;

internal static partial class YamlSourceTree
{
    private static readonly HashSet<string> YamlReservedScalars = new(StringComparer.OrdinalIgnoreCase)
    {
        "true", "false", "null", "~", "yes", "no", "on", "off",
        ".nan", ".inf", "+.inf", "-.inf",
    };

    [GeneratedRegex(@"^[+-]?(?:0[xXoO][0-9a-fA-F]+|[0-9]+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?|\.[0-9]+(?:[eE][+-]?[0-9]+)?)\z")]
    private static partial Regex YamlNumericPrefixRegex();

    public static string FormatKey(string key) =>
        !key.Contains(':') && CanBePlainScalar(key) ? key : FormatDoubleQuoted(key);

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
