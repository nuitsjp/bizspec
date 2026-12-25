using System.Globalization;
using System.Net;
using System.Text;

namespace BizSpec.Drawing;

internal static class SvgHelper
{
    private static readonly HashSet<char> BreakAfterChars = ['・', '、', '／', '/', 'の', 'と', 'を', 'に', 'へ', 'で', 'が', 'は'];
    private static readonly HashSet<char> BreakBeforeChars = ['（', '(', '「', '【'];
    private static readonly HashSet<char> NoBreakBeforeChars = ['）', ')', '」', '】', '、', '。', '・'];

    // 単一 HTML 全体で共有するマーカー ID（各 SVG 内の <defs> 重複を排除する）
    public const string SharedBpmnMarker = "m-bpmn";
    public const string SharedBpmnMarkerHi = "m-bpmn-hi";
    public const string SharedBpmnMarkerUnc = "m-bpmn-unc";
    public const string SharedOpenMarker = "m-open";
    public const string SharedOpenMarkerIn = "m-open-in";
    public const string SharedOpenMarkerOut = "m-open-out";
    public const string SharedOpenMarkerHi = "m-open-hi";
    public const string SharedOpenMarkerUnc = "m-open-unc";
    public const string SharedCdMarker = "m-cd";
    public const string SharedCdMarkerCross = "m-cd-cross";
    public const string SharedCdCompMarker = "m-cd-comp";
    public const string SharedCdAggMarker = "m-cd-agg";

    public static string Esc(string? text) => WebUtility.HtmlEncode(text ?? "");

    public static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string SanitizeId(string id)
    {
        for (var i = 0; i < id.Length; i++)
        {
            var c = id[i];
            if (!char.IsLetterOrDigit(c) && c != '-')
            {
                return string.Create(id.Length, id, static (span, src) =>
                {
                    for (var j = 0; j < src.Length; j++)
                    {
                        var ch = src[j];
                        span[j] = char.IsLetterOrDigit(ch) || ch == '-' ? ch : '_';
                    }
                });
            }
        }
        return id;
    }

    public static (string First, string Second) MakeUndirectedPair(string a, string b) =>
        StringComparer.Ordinal.Compare(a, b) <= 0 ? (a, b) : (b, a);

    public static void AppendSharedMarkerDefs(StringBuilder sb)
    {
        sb.Append("<svg class=\"svg-shared-defs\" aria-hidden=\"true\" focusable=\"false\" style=\"position:absolute;width:0;height:0;overflow:hidden\"><defs>");
        AppendFilledArrowMarker(sb, SharedBpmnMarker, "fa");
        AppendFilledArrowMarker(sb, SharedBpmnMarkerHi, "fa-hi");
        AppendFilledArrowMarker(sb, SharedBpmnMarkerUnc, "fa-unc");
        AppendOpenArrowMarker(sb, SharedOpenMarker, "fmo");
        AppendOpenArrowMarker(sb, SharedOpenMarkerIn, "fmi");
        AppendOpenArrowMarker(sb, SharedOpenMarkerOut, "fmm");
        AppendOpenArrowMarker(sb, SharedOpenMarkerHi, "fmhi");
        AppendOpenArrowMarker(sb, SharedOpenMarkerUnc, "fmunc");
        AppendClassDiagramArrowMarker(sb, SharedCdMarker, "cd-mk");
        AppendClassDiagramArrowMarker(sb, SharedCdMarkerCross, "cd-mk-cross");
        AppendClassDiagramDiamondMarker(sb, SharedCdCompMarker, "cd-dia-comp");
        AppendClassDiagramDiamondMarker(sb, SharedCdAggMarker, "cd-dia-agg");
        sb.Append("</defs></svg>");
    }

    public static void AppendClassDiagramDiamondMarker(StringBuilder sb, string id, string polygonClass) =>
        sb.Append($"<marker id=\"{id}\" viewBox=\"0 0 16 10\" refX=\"0\" refY=\"5\" markerWidth=\"13\" markerHeight=\"9\" orient=\"auto\"><polygon class=\"{polygonClass}\" points=\"0,5 8,1 16,5 8,9\"/></marker>");

    public static void AppendFilledArrowMarker(StringBuilder sb, string id, string pathClass) =>
        sb.Append($"<marker id=\"{id}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"{pathClass}\" d=\"M1 1.5 L11 6 L1 10.5 Z\"/></marker>");

    public static void AppendOpenArrowMarker(StringBuilder sb, string id, string pathClass) =>
        sb.Append($"<marker id=\"{id}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8.5\" markerHeight=\"8.5\" orient=\"auto-start-reverse\"><path class=\"{pathClass}\" d=\"M1.5 1.5 L11 6 L1.5 10.5\"/></marker>");

    public static void AppendClassDiagramArrowMarker(StringBuilder sb, string id, string pathClass) =>
        sb.Append($"<marker id=\"{id}\" viewBox=\"0 0 12 12\" refX=\"10.5\" refY=\"6\" markerWidth=\"8\" markerHeight=\"8\" orient=\"auto\"><path class=\"{pathClass}\" d=\"M1.5 1.5 L10.5 6 L1.5 10.5\"/></marker>");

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
            var splitIdx = FindBestSplitIndex(text, totalUnits, maxFullWidthChars);
            if (splitIdx > 0 && splitIdx < text.Length)
            {
                return [text[..splitIdx], text[splitIdx..]];
            }
        }

        // General multi-line fallback respecting ASCII word runs
        var lines = new List<string>();
        var current = new StringBuilder();
        double units = 0;
        var i = 0;
        while (i < text.Length)
        {
            int tokStart = i;
            if (IsAsciiWord(text[i]))
            {
                while (i < text.Length && IsAsciiWord(text[i])) i++;
            }
            else
            {
                i++;
            }
            var tok = text.AsSpan(tokStart, i - tokStart);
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

    private static int FindBestSplitIndex(string text, double total, int maxLineUnits)
    {
        var ideal = total / 2.0;
        int bestIdx = -1;
        double bestScore = double.MaxValue;
        double left = 0;

        for (var i = 1; i < text.Length; i++)
        {
            var prev = text[i - 1];
            var cur = text[i];
            left += CharUnits(prev);

            // Never split inside an ASCII alphanumeric run (e.g. UI, HTML, BPMN, YAML)
            if (IsAsciiWord(prev) && IsAsciiWord(cur)) continue;
            // Never start a line with closing punctuation
            if (NoBreakBeforeChars.Contains(cur)) continue;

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

    private static bool IsAsciiWord(char ch) =>
        (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_';

    private static bool IsKatakana(char ch) =>
        (ch >= '\u30A1' && ch <= '\u30FA') || ch == '\u30FC';

    public static void AppendCenteredTextLines(
        StringBuilder sb,
        double cx,
        double startY,
        double lineH,
        IReadOnlyList<string> lines,
        string cssClass)
    {
        var cxStr = F(cx);
        for (var i = 0; i < lines.Count; i++)
        {
            sb.Append($"<text class=\"{cssClass}\" x=\"{cxStr}\" y=\"{F(startY + i * lineH)}\" text-anchor=\"middle\">{Esc(lines[i])}</text>");
        }
    }

    // LabelPill / LabelPillLines が描くラベルの幅と高さ
    public static (double Width, double Height) LabelPillSize(string singleLine) =>
        (EstimateTextWidth(singleLine, 11.5) + 10, 18.0);

    public static (double Width, double Height) LabelPillSize(IReadOnlyList<string> lines)
    {
        if (lines.Count == 1) return LabelPillSize(lines[0]);
        double maxW = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var w = EstimateTextWidth(lines[i], 11.0);
            if (w > maxW) maxW = w;
        }
        return (maxW + 12, lines.Count * 14.5 + 6);
    }

    public static (double X1, double Y1, double X2, double Y2) LabelRect(double x, double y, string singleLine)
    {
        var (w, h) = LabelPillSize(singleLine);
        return (x - w / 2.0, y - h / 2.0, x + w / 2.0, y + h / 2.0);
    }

    public static (double X1, double Y1, double X2, double Y2) LabelRect(double x, double y, IReadOnlyList<string> lines)
    {
        var (w, h) = LabelPillSize(lines);
        return (x - w / 2.0, y - h / 2.0, x + w / 2.0, y + h / 2.0);
    }

    public static bool RectOverlaps(
        (double X1, double Y1, double X2, double Y2) a,
        (double X1, double Y1, double X2, double Y2) b,
        double margin = 0) =>
        a.X1 - margin < b.X2 && b.X1 - margin < a.X2 && a.Y1 - margin < b.Y2 && b.Y1 - margin < a.Y2;

    public static string LabelPill(double x, double y, string text, string cssClass = "ft", string? coverage = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var (w, h) = LabelPillSize(text);
        var rx = x - w / 2.0;
        var ry = y - h / 2.0;
        var coverageAttr = string.IsNullOrEmpty(coverage) ? "" : $" data-coverage=\"{Esc(coverage)}\"";
        return $"<g class=\"pill\"{coverageAttr}><rect x=\"{F(rx)}\" y=\"{F(ry)}\" width=\"{F(w)}\" height=\"{F(h)}\" rx=\"4\"/><text class=\"{cssClass}\" x=\"{F(x)}\" y=\"{F(y + 4)}\" text-anchor=\"middle\">{Esc(text)}</text></g>";
    }

    public static string LabelPillLines(double x, double y, IReadOnlyList<string> lines, string cssClass = "ft", string? secondaryCssClass = null, string? coverage = null)
    {
        if (lines.Count == 0 || lines.All(string.IsNullOrWhiteSpace)) return "";
        if (lines.Count == 1) return LabelPill(x, y, lines[0], cssClass, coverage);
        const double lineH = 14.5;
        var (w, h) = LabelPillSize(lines);
        var rx = x - w / 2.0;
        var ry = y - h / 2.0;
        var sb = new StringBuilder();
        var coverageAttr = string.IsNullOrEmpty(coverage) ? "" : $" data-coverage=\"{Esc(coverage)}\"";
        sb.Append($"<g class=\"pill\"{coverageAttr}><rect x=\"{F(rx)}\" y=\"{F(ry)}\" width=\"{F(w)}\" height=\"{F(h)}\" rx=\"4\"/>");
        var firstY = ry + 13.5;
        for (var i = 0; i < lines.Count; i++)
        {
            var cls = i == 0 || string.IsNullOrEmpty(secondaryCssClass) ? cssClass : secondaryCssClass;
            sb.Append($"<text class=\"{cls}\" x=\"{F(x)}\" y=\"{F(firstY + i * lineH)}\" text-anchor=\"middle\">{Esc(lines[i])}</text>");
        }
        sb.Append("</g>");
        return sb.ToString();
    }

    public static string BuildPolylineData(IReadOnlyList<(double X, double Y)> pts)
    {
        var sb = new StringBuilder(pts.Count * 14);
        for (var i = 0; i < pts.Count; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(i == 0 ? 'M' : 'L');
            sb.Append(F(pts[i].X)).Append(' ').Append(F(pts[i].Y));
        }
        return sb.ToString();
    }

    public static string PolylinePath(
        IReadOnlyList<(double X, double Y)> pts,
        string cssClass,
        string markerEndId,
        string? transitionId = null,
        string? coverage = null) =>
        PolylinePath(BuildPolylineData(pts), cssClass, markerEndId, transitionId, coverage);

    public static string PolylinePath(string pathData, string cssClass, string markerEndId, string? transitionId, string? coverage)
    {
        var tidAttr = string.IsNullOrEmpty(transitionId) ? "" : $" data-tid=\"{Esc(transitionId)}\"";
        var coverageAttr = string.IsNullOrEmpty(coverage) ? "" : $" data-coverage=\"{Esc(coverage)}\"";
        return $"<path class=\"{cssClass}\"{tidAttr} d=\"{pathData}\" marker-end=\"url(#{markerEndId})\"{coverageAttr}/>";
    }
}
