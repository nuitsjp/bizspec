using Microsoft.Data.Sqlite;
using BizSpec.Testing;

namespace PurchaseTests;

/// <summary>PurchaseApp と同じ SQLite ファイルを開き、テストデータの削除と照合用の読み出しを行う。</summary>
public sealed class PurchaseDatabase(string path)
{
    // 金額は桁区切りと「円」を付けて照合・表示する。
    private static readonly Dictionary<string, string> Yen = new() { ["Amount"] = "#,0円" };

    public static readonly TableSchema[] Registration =
    [
        new("PurchaseRequest", "購入申請", "申請番号", new Dictionary<string, string>
        {
            ["Applicant"] = "申請者", ["ItemName"] = "品名", ["Amount"] = "申請金額", ["Status"] = "状態",
            ["Reviewer"] = "決裁者", ["Reason"] = "差し戻し理由"
        }, Yen),
        new("RequestHistory", "処理履歴", "履歴番号", new Dictionary<string, string>
        {
            ["Action"] = "操作", ["Actor"] = "担当者", ["Status"] = "処理後の状態", ["Amount"] = "申請金額"
        }, Yen),
        new("Notification", "通知履歴", "通知番号", new Dictionary<string, string>
        {
            ["Type"] = "通知種別", ["Recipient"] = "宛先", ["Delivery"] = "配信状態"
        })
    ];

    // 各テーブルで行を特定する列。履歴と通知は申請番号の中で一意な番号で照合する。
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["PurchaseRequest"] = "Number", ["RequestHistory"] = "Seq", ["Notification"] = "NoticeNo"
    };

    /// <summary>
    /// 申請・履歴・通知・見積書・下書きをすべて削除し、一覧に並ぶほかの申請を登録し直す。DB 初期化と事後処理の両方で使う。
    /// </summary>
    public void Clear() => Execute("""
        DELETE FROM PurchaseRequest; DELETE FROM RequestHistory; DELETE FROM Notification; DELETE FROM Quote; DELETE FROM Draft;
        """ + PurchaseApp.SampleRequests.Sql);

    // 以下は機能の単独実行の DB 初期化。業務では前の機能が画面から登録するため使わない。

    /// <summary>青木 遥の下書きだけを保存する（F-02・F-03）。</summary>
    public void SeedDraft(string item, string amount, string purpose)
    {
        Clear();
        Execute("INSERT INTO Draft VALUES($applicant, $item, $amount, $purpose)",
            ("$applicant", Sample.Applicant), ("$item", item), ("$amount", amount), ("$purpose", purpose));
    }

    /// <summary>承認待ちの REQ-001 を登録する（F-04・F-05・F-06）。quote を指定すると見積書も登録する。</summary>
    public void SeedPending(long? quote = null)
    {
        Clear();
        Submitted();
        if (quote is { } amount) RegisterQuote(Sample.Number, amount);
    }

    /// <summary>承認済みの REQ-001 を登録する（F-08）。</summary>
    public void SeedApproved()
    {
        SeedPending(Sample.Amount);
        Decided("承認済み", "承認", "承認完了", null);
    }

    /// <summary>金額の相違で差し戻された REQ-001 と、修正後の金額の見積書を登録する（F-07）。</summary>
    public void SeedReturned()
    {
        SeedPending(Sample.Corrected);
        Decided("差し戻し", "差し戻し", "差し戻し", Sample.Reason);
    }

    private void Submitted() => Execute("""
        INSERT INTO PurchaseRequest VALUES($n, $applicant, $item, $amount, $purpose, '承認待ち', NULL, NULL, $reviewer, date('now', 'localtime', '+5 days'));
        INSERT INTO RequestHistory VALUES($n, 1, '下書き作成', $applicant, '下書き', $amount);
        INSERT INTO RequestHistory VALUES($n, 2, '申請', $applicant, '承認待ち', $amount);
        INSERT INTO Notification VALUES($n, 'N-01', '申請受付', $applicant, '送信済み');
        INSERT INTO Notification VALUES($n, 'N-02', '承認依頼', $reviewer, '送信済み');
        """, Sample.Number, ("$item", Sample.Item), ("$amount", Sample.Amount), ("$purpose", Sample.Purpose));

    private void Decided(string status, string action, string notice, string? reason) => Execute("""
        UPDATE PurchaseRequest SET Status = $status, Reviewer = $reviewer, Reason = $reason WHERE Number = $n;
        INSERT INTO RequestHistory VALUES($n, 3, $action, $reviewer, $status, $amount);
        INSERT INTO Notification VALUES($n, 'N-03', $notice, $applicant, '送信済み');
        """, Sample.Number, ("$status", status), ("$action", action), ("$notice", notice), ("$reason", (object?)reason ?? DBNull.Value),
        ("$amount", Sample.Amount));

    /// <summary>見積金額を登録する。登録済みなら金額を置き換える。業務では申請と決裁の間に行う準備。</summary>
    public void RegisterQuote(string number, long amount) =>
        Execute("INSERT OR REPLACE INTO Quote VALUES($n, $a)", ("$n", number), ("$a", amount));

    /// <summary>申請の状態。申請がなければ null。</summary>
    public string? Status(string number)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status FROM PurchaseRequest WHERE Number = $n";
        command.Parameters.AddWithValue("$n", number);
        return command.ExecuteScalar() as string;
    }

    /// <summary>申請の見積金額。見積書がなければ null。</summary>
    public long? Quote(string number)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Amount FROM Quote WHERE Number = $n";
        command.Parameters.AddWithValue("$n", number);
        return command.ExecuteScalar() is long amount ? amount : null;
    }

    /// <summary>最後に申請した申請番号。申請がなければ null。</summary>
    public string? LatestNumber()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Number FROM RequestHistory WHERE Action = '申請' ORDER BY rowid DESC LIMIT 1";
        return command.ExecuteScalar() as string;
    }

    /// <summary>申請番号に紐づく行を照合用に読み出す。</summary>
    public TableSet Snapshot(string number)
    {
        using var connection = Open();
        var set = new TableSet();
        foreach (var table in Registration)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {Keys[table.Id]}, {string.Join(", ", table.Columns.Keys)} FROM {table.Id} WHERE Number = $n ORDER BY 1";
            command.Parameters.AddWithValue("$n", number);
            using var reader = command.ExecuteReader();
            var rows = new List<Row>();
            while (reader.Read())
            {
                var row = Row.Key(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
                for (int i = 1; i < reader.FieldCount; i++) row.With(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
                rows.Add(row);
            }
            set[table.Id] = rows;
        }
        return set;
    }

    private void Execute(string sql, params (string Name, object Value)[] values)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    // 申請番号と申請者・承認者を共通で渡す。
    private void Execute(string sql, string number, params (string Name, object Value)[] values) =>
        Execute(sql, [("$n", number), ("$applicant", Sample.Applicant), ("$reviewer", Sample.Reviewer), .. values]);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        return connection;
    }
}
