using System.Globalization;

namespace BizSpec.Testing;

/// <summary>画面や DB から取得した値。履歴に残り、不合格の理由になる。</summary>
public sealed record Observation(string Name, string Expected, string Actual)
{
    public bool Passed => Expected == Actual;
}

public static class Expect
{
    public static Observation Equal(string name, object? expected, object? actual) => new(name, Format(expected), Format(actual));

    public static Observation True(string name, bool actual) => new(name, "はい", actual ? "はい" : "いいえ");

    public static string Format(object? value) => value switch
    {
        null => "NULL",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
