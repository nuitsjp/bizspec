using System.Text.Json;
using BizSpec.Core.Models;

namespace BizSpec.Document;

/// <summary>配布用と開発用で同じページを使い、ライブ更新では前回から変わった部分だけを送る。</summary>
internal sealed class ViewerDocument(string sidebar, string toolbar, IReadOnlyDictionary<string, string>? versions)
{
    private readonly string _sidebar = sidebar;
    internal string[] Evidence { get; set; } = [];
    internal bool CanReuseBusinessPages { get; init; }
    private sealed record Page(string Attributes, string Body, string? Section);
    private readonly Dictionary<string, Page> _pages = new(StringComparer.Ordinal);

    // 業務ごとに閉じているシナリオとテストだけが対象。作業・システム・配置などが変われば全件を描き直す。
    internal HashSet<string> UnchangedBusinessIds(BizSpecModel model)
    {
        if (versions is null || versions.Count == 0 || versions.Count != model.FileVersions.Count) return [];
        var candidates = model.BusinessUseCases.ToDictionary(b => b.SourceFile, b => b.Id, StringComparer.Ordinal);
        foreach (var (file, version) in model.FileVersions)
        {
            if (!versions.TryGetValue(file, out var previous)) return [];
            if (version != previous && !candidates.Remove(file)) return [];
        }
        return candidates.Values.ToHashSet(StringComparer.Ordinal);
    }

    internal void CopyPage(ViewerDocument previous, string route) => _pages.Add(route, previous._pages[route]);

    public void Add(string route, string body, string? parent = null, string? section = null)
    {
        var attr = $" data-route=\"{SvgHelper.Esc(route)}\"";
        if (parent is not null) attr += $" data-parent-route=\"{SvgHelper.Esc(parent)}\"";
        _pages.Add(route, new Page(attr, body, section));
    }

    // 同順位の検索結果はページ順に並ぶ。追加・削除・並べ替えがあったときだけ順序を送り直す。
    public IEnumerable<string>? RouteOrderSince(ViewerDocument? previous) =>
        previous is not null && _pages.Keys.SequenceEqual(previous._pages.Keys, StringComparer.Ordinal)
            ? null : _pages.Keys;

    public string Markup(ViewerDocument? previous = null) => string.Concat(Parts(previous));

    public IEnumerable<string> Parts(ViewerDocument? previous = null)
    {
        if (versions is not null)
            yield return $"<span hidden data-file-versions=\"{SvgHelper.Esc(JsonSerializer.Serialize(versions))}\"></span>";
        if (previous is null ? versions is not null || Evidence.Length != 0 : !previous.Evidence.SequenceEqual(Evidence))
        {
            yield return "<div hidden data-evidence-library>";
            foreach (var template in Evidence) yield return template;
            yield return "</div>";
        }
        if (previous?._sidebar != _sidebar) yield return _sidebar;
        if (previous is null) yield return toolbar;
        yield return "<main class=\"content-area\" tabindex=\"-1\">";
        foreach (var (route, page) in _pages)
        {
            var old = previous?._pages.GetValueOrDefault(route);
            if (page == old) continue;

            // 見出しだけが変わったときは、表示中または未表示の同じページから本文を引き継ぐ。
            var keepSection = page.Section is not null && page.Section == old?.Section;
            yield return "<article class=\"view\"";
            yield return page.Attributes;
            if (keepSection) yield return " data-keep-section";
            yield return "><template data-body>";
            yield return page.Body;
            if (!keepSection && page.Section is not null) yield return page.Section;
            yield return "</template></article>";
        }
        yield return "</main>";
    }
}
