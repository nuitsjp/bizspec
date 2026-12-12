using System.Text;
using System.Text.Json;

namespace BizSpec.Document;

/// <summary>配布用と開発用で同じページを使い、ライブ更新では前回から変わった部分だけを送る。</summary>
internal sealed class ViewerDocument(string sidebar, string toolbar, IReadOnlyDictionary<string, string>? versions)
{
    private readonly string _sidebar = sidebar;
    private sealed record Page(string Attributes, string Body, string? Section);
    private readonly Dictionary<string, Page> _pages = new(StringComparer.Ordinal);

    public void Add(string route, string body, string? parent = null, string? section = null)
    {
        var attr = $" data-route=\"{SvgHelper.Esc(route)}\"";
        if (parent is not null) attr += $" data-parent-route=\"{SvgHelper.Esc(parent)}\"";
        _pages.Add(route, new Page(attr, body, section));
    }

    public string[] RemovedSince(ViewerDocument previous) =>
        previous._pages.Keys.Except(_pages.Keys, StringComparer.Ordinal).ToArray();

    public string Markup(ViewerDocument? previous = null)
    {
        var sb = new StringBuilder();
        AppendTo(sb, previous);
        return sb.ToString();
    }

    public void AppendTo(StringBuilder sb, ViewerDocument? previous = null)
    {
        if (versions is not null)
            sb.Append($"<span hidden data-file-versions=\"{SvgHelper.Esc(JsonSerializer.Serialize(versions))}\"></span>");
        if (previous?._sidebar != _sidebar) sb.Append(_sidebar);
        if (previous is null) sb.Append(toolbar);
        sb.Append("<main class=\"content-area\" tabindex=\"-1\">");
        foreach (var (route, page) in _pages)
        {
            var old = previous?._pages.GetValueOrDefault(route);
            if (page == old) continue;

            // 見出しだけが変わったときは、表示中または未表示の同じページから本文を引き継ぐ。
            var keepSection = page.Section is not null && page.Section == old?.Section;
            sb.Append("<article class=\"view\"").Append(page.Attributes);
            if (keepSection) sb.Append(" data-keep-section");
            sb.Append("><template data-body>").Append(page.Body);
            if (!keepSection) sb.Append(page.Section);
            sb.Append("</template></article>");
        }
        sb.Append("</main>");
    }
}
