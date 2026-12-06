using System.Globalization;
using System.Net;
using System.Text;

namespace BizSpec.Core.Generation;

internal static class SvgHelper
{
    private static readonly HashSet<char> BreakAfterChars = ['・', '、', '／', '/', 'の', 'と', 'を', 'に', 'へ', 'で', 'が', 'は'];
    private static readonly HashSet<char> BreakBeforeChars = ['（', '(', '「', '【'];
    private static readonly HashSet<char> NoBreakBeforeChars = ['）', ')', '」', '】', '、', '。', '・'];

    public static string Esc(string? text) => WebUtility.HtmlEncode(text ?? "");

    public static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static double EstimateTextWidth(string text, double fontSize = 12.5)
    {
        double units = 0;
        foreach (var ch in text)
        {
            units += ch <= 0x7F ? 0.56 : 1.02;
        }
        return units * fontSize;
    }

    private static double CharUnits(char ch) => ch <= 0x7F ? 0.56 : 1.0;

    private static double TextUnits(ReadOnlySpan<char> span)
    {
        double u = 0;
        foreach (var ch in span) u += CharUnits(ch);
        return u;
    }

    /// <summary>
    /// 日本語・英数字混在ラベルを自然な位置（括弧前・中黒後・助詞後、英数字塊を分断しない位置）で折り返す。
    /// 末尾の 1 文字孤立を避ける。
    /// </summary>
    public static List<string> WrapText(string text, int maxFullWidthChars = 11)
    {
        if (string.IsNullOrEmpty(text)) return [""];
        var totalUnits = TextUnits(text);
        if (totalUnits <= maxFullWidthChars) return [text];

        // Try clean 2-line balanced split first when text fits comfortably in 2 lines
        if (totalUnits <= maxFullWidthChars * 2.1)
        {
            var splitIdx = FindBestSplitIndex(text, maxFullWidthChars);
            if (splitIdx > 0 && splitIdx < text.Length)
            {
                return [text[..splitIdx], text[splitIdx..]];
            }
        }

        // General multi-line fallback respecting ASCII word runs
        var tokens = Tokenize(text);
        var lines = new List<string>();
        var current = new StringBuilder();
        double units = 0;
        foreach (var tok in tokens)
        {
            var tw = TextUnits(tok);
            if (units + tw > maxFullWidthChars && current.Length > 0)
            {
                lines.Add(current.ToString());
                current.Clear();
                units = 0;
            }
            current.Append(tok);
            units += tw;
        }
        if (current.Length > 0) lines.Add(current.ToString());
        return lines;
    }

    private static int FindBestSplitIndex(string text, int maxLineUnits)
    {
        var total = TextUnits(text);
        var ideal = total / 2.0;
        int bestIdx = -1;
        double bestScore = double.MaxValue;

        for (var i = 1; i < text.Length; i++)
        {
            var prev = text[i - 1];
            var cur = text[i];

            // Never split inside an ASCII alphanumeric run (e.g. UI, HTML, BPMN, YAML)
            if (IsAsciiWord(prev) && IsAsciiWord(cur)) continue;
            // Never start a line with closing punctuation
            if (NoBreakBeforeChars.Contains(cur)) continue;

            var left = TextUnits(text.AsSpan(0, i));
            var right = total - left;

            var score = Math.Abs(left - ideal);

            // Penalize exceeding maxLineUnits
            if (left > maxLineUnits) score += (left - maxLineUnits) * 4.0;
            if (right > maxLineUnits) score += (right - maxLineUnits) * 4.0;

            // Strongly penalize orphan 1-char lines
            if (i <= 1 || text.Length - i <= 1) score += 12.0;

            // Strong preference for breaking before '(' / '（'
            if (BreakBeforeChars.Contains(cur)) score -= 5.0;
            // Preference for breaking after '・' / particles
            else if (BreakAfterChars.Contains(prev)) score -= 2.5;
            // Avoid splitting inside katakana word runs (e.g. レイヤー)
            if (IsKatakana(prev) && IsKatakana(cur)) score += 2.5;

            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    private static List<string> Tokenize(string text)
    {
        var list = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (IsAsciiWord(text[i]))
            {
                var start = i;
                while (i < text.Length && IsAsciiWord(text[i])) i++;
                list.Add(text[start..i]);
            }
            else
            {
                list.Add(text[i].ToString());
                i++;
            }
        }
        return list;
    }

    private static bool IsAsciiWord(char ch) =>
        (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_';

    private static bool IsKatakana(char ch) =>
        (ch >= '\u30A1' && ch <= '\u30FA') || ch == '\u30FC';

    // LabelPill / LabelPillLines が描くラベルの幅と高さ
    public static (double Width, double Height) LabelPillSize(IReadOnlyList<string> lines) =>
        lines.Count == 1
            ? (EstimateTextWidth(lines[0], 11.5) + 10, 18.0)
            : (lines.Max(l => EstimateTextWidth(l, 11.0)) + 12, lines.Count * 14.5 + 6);

    public static string LabelPill(double x, double y, string text, string cssClass = "ft")
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var (w, h) = LabelPillSize([text]);
        var rx = x - w / 2.0;
        var ry = y - h / 2.0;
        return $"<g class=\"pill\"><rect x=\"{F(rx)}\" y=\"{F(ry)}\" width=\"{F(w)}\" height=\"{F(h)}\" rx=\"4\"/><text class=\"{cssClass}\" x=\"{F(x)}\" y=\"{F(y + 4)}\" text-anchor=\"middle\">{Esc(text)}</text></g>";
    }

    public static string LabelPillLines(double x, double y, IReadOnlyList<string> lines, string cssClass = "ft", string? secondaryCssClass = null)
    {
        if (lines.Count == 0 || lines.All(string.IsNullOrWhiteSpace)) return "";
        if (lines.Count == 1) return LabelPill(x, y, lines[0], cssClass);
        const double lineH = 14.5;
        var (w, h) = LabelPillSize(lines);
        var rx = x - w / 2.0;
        var ry = y - h / 2.0;
        var sb = new StringBuilder();
        sb.Append($"<g class=\"pill\"><rect x=\"{F(rx)}\" y=\"{F(ry)}\" width=\"{F(w)}\" height=\"{F(h)}\" rx=\"4\"/>");
        var firstY = ry + 13.5;
        for (var i = 0; i < lines.Count; i++)
        {
            var cls = i == 0 || string.IsNullOrEmpty(secondaryCssClass) ? cssClass : secondaryCssClass;
            sb.Append($"<text class=\"{cls}\" x=\"{F(x)}\" y=\"{F(firstY + i * lineH)}\" text-anchor=\"middle\">{Esc(lines[i])}</text>");
        }
        sb.Append("</g>");
        return sb.ToString();
    }

    public static string PolylinePath(
        IReadOnlyList<(double X, double Y)> pts,
        string cssClass,
        string markerEndId,
        string? transitionId = null)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < pts.Count; i++)
        {
            sb.Append(i == 0 ? 'M' : 'L');
            sb.Append(F(pts[i].X)).Append(' ').Append(F(pts[i].Y)).Append(' ');
        }
        var tidAttr = string.IsNullOrEmpty(transitionId) ? "" : $" data-tid=\"{Esc(transitionId)}\"";
        return $"<path class=\"{cssClass}\"{tidAttr} d=\"{sb.ToString().TrimEnd()}\" marker-end=\"url(#{markerEndId})\"/>";
    }
}
