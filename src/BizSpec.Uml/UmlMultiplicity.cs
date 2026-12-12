namespace BizSpec.Uml;

internal static class UmlMultiplicity
{
    // UML Integer and UnlimitedNatural have no fixed machine word size.
    public static bool TryParse(string text, out string lower, out string upper)
    {
        var bounds = text.Split("..", StringSplitOptions.TrimEntries);
        lower = bounds.Length == 1 && bounds[0] == "*" ? "0" : bounds[0];
        upper = bounds[^1];
        if (bounds.Length > 2 || !Natural(lower)) return false;
        if (upper == "*") return true;
        if (!Natural(upper)) return false;
        var min = lower.AsSpan().TrimStart('0');
        var max = upper.AsSpan().TrimStart('0');
        return min.Length < max.Length || min.Length == max.Length && min.SequenceCompareTo(max) <= 0;

        static bool Natural(string value) => value.Length > 0 && value.All(char.IsAsciiDigit);
    }
}
