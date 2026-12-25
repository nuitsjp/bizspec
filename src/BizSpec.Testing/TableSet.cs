namespace BizSpec.Testing;

/// <summary>
/// 照合するテーブル。Columns は列名から表示名への対応で、この列だけを比べる。
/// Formats は列名から書式（"#,0円" など）への対応で、照合と表示の両方にこの書式の文字列を使う。
/// </summary>
public sealed record TableSchema(
    string Id, string Name, string KeyName, IReadOnlyDictionary<string, string> Columns,
    IReadOnlyDictionary<string, string>? Formats = null);

public sealed class Row
{
    private Row(string key) => KeyValue = key;

    public string KeyValue { get; }
    public Dictionary<string, object?> Values { get; } = [];

    public static Row Key(string key) => new(key);

    public Row With(string column, object? value)
    {
        Values[column] = value;
        return this;
    }
}

/// <summary>テーブル名から行への対応。期待値は C# で明示し、実際の値は製品側が DB から読み出す。</summary>
public sealed class TableSet : Dictionary<string, List<Row>>;

public sealed record RowComparison(
    string Key, string Kind, string[] Changed, Dictionary<string, string?>? Expected, Dictionary<string, string?>? Actual);

public sealed record TableComparison(
    string Id, string Name, string KeyName, IReadOnlyDictionary<string, string> Columns, RowComparison[] Rows, int Differences);

/// <summary>値の相違は列ごと、不足行（missing）と余分な行（extra）は行ごとに数える。</summary>
public sealed record DatabaseComparison(TableComparison[] Tables)
{
    public int Differences => Tables.Sum(t => t.Differences);

    public static DatabaseComparison Compare(IReadOnlyList<TableSchema> schema, TableSet expected, TableSet actual) =>
        new(schema.Select(table =>
        {
            var want = Index(expected, table);
            var got = Index(actual, table);
            var rows = want.Keys.Concat(got.Keys.Where(k => !want.ContainsKey(k))).Select(key =>
            {
                want.TryGetValue(key, out var w);
                got.TryGetValue(key, out var g);
                string[] changed = w != null && g != null ? table.Columns.Keys.Where(c => w[c] != g[c]).ToArray() : [];
                return new RowComparison(key, w == null ? "extra" : g == null ? "missing" : "matched", changed, w, g);
            }).ToArray();
            int count = rows.Sum(r => r.Kind == "matched" ? r.Changed.Length : 1);
            return new TableComparison(table.Id, table.Name, table.KeyName, table.Columns, rows, count);
        }).ToArray());

    // NULL は null のまま残し、Studio で NULL と区別して表示する。
    private static Dictionary<string, Dictionary<string, string?>> Index(TableSet set, TableSchema table) =>
        (set.TryGetValue(table.Id, out var rows) ? rows : []).ToDictionary(
            r => r.KeyValue,
            r => table.Columns.Keys.ToDictionary(c => c, c => Text(r.Values.GetValueOrDefault(c), table.Formats?.GetValueOrDefault(c))));

    private static string? Text(object? value, string? format) => value switch
    {
        null => null,
        IFormattable number when format != null => number.ToString(format, System.Globalization.CultureInfo.InvariantCulture),
        _ => Expect.Format(value)
    };
}
