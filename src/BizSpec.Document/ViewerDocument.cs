using System.Text;
using System.Text.Json;

namespace BizSpec.Document;

/// <summary>配布用と開発用で同じページを使い、ライブ更新では前回から変わった部分だけを送る。</summary>
internal sealed class ViewerDocument(string sidebar, string toolbar, IReadOnlyDictionary<string, string>? versions)
{
    private readonly string _sidebar = sidebar;
    private readonly Dictionary<string, string> _pages = new(StringComparer.Ordinal);

    public void Add(string route, string body, string? parent = null)
    {
        var attr = parent is null ? "" : $" data-parent-route=\"{SvgHelper.Esc(parent)}\"";
        _pages.Add(route, $"<article class=\"view\" data-route=\"{SvgHelper.Esc(route)}\"{attr}><template data-body>{body}</template></article>");
    }

    public string[] RemovedSince(ViewerDocument previous) =>
        previous._pages.Keys.Except(_pages.Keys, StringComparer.Ordinal).ToArray();

    public string Markup(ViewerDocument? previous = null)
    {
        var sb = new StringBuilder();
        if (versions is not null)
            sb.Append($"<span hidden data-file-versions=\"{SvgHelper.Esc(JsonSerializer.Serialize(versions))}\"></span>");
        if (previous?._sidebar != _sidebar) sb.Append(_sidebar);
        if (previous is null) sb.Append(toolbar);
        sb.Append("<main class=\"content-area\" tabindex=\"-1\">");
        foreach (var (route, article) in _pages)
            if (previous?._pages.GetValueOrDefault(route) != article) sb.Append(article);
        return sb.Append("</main>").ToString();
    }
}
