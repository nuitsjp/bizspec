namespace BizSpec.Tests;

internal static class ViewerHtml
{
    public static string PageHtml(string html, string route)
    {
        // data-route はスタイルシート内にも現れるため、本文の開始タグで探す。
        const string article = "<article class=\"view\"";
        var start = html.IndexOf($"{article} data-route=\"{route}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, route);
        var end = html.IndexOf(article, start + article.Length, StringComparison.Ordinal);
        if (end < 0) end = html.IndexOf("</main>", start, StringComparison.Ordinal);
        Assert.True(end > start, route);
        return html[start..end];
    }
}
