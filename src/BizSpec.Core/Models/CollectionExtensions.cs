namespace BizSpec.Core.Models;

internal static class CollectionExtensions
{
    public static Dictionary<string, T> ToFirstById<T>(
        this IEnumerable<T> source,
        Func<T, string> keySelector)
    {
        var capacity = source is ICollection<T> col ? col.Count
            : source is IReadOnlyCollection<T> roCol ? roCol.Count
            : 0;
        var dict = capacity > 0
            ? new Dictionary<string, T>(capacity, StringComparer.Ordinal)
            : new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in source)
        {
            dict.TryAdd(keySelector(item), item);
        }
        return dict;
    }
}
