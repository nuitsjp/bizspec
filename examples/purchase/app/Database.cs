using Microsoft.Data.Sqlite;

namespace PurchaseApp;

/// <summary>一覧の1行。Recent は最後に処理した申請で、一覧で強調する。</summary>
public sealed record RequestRow(string Number, string ItemName, string Applicant, long Amount, string Status, bool Recent);

/// <summary>
/// 一覧に並ぶほかの申請。DB を作ったときと、テストの DB 初期化・データ削除の後に登録する。
/// REQ-008 は別の承認者（佐藤 誠）に回っているため、森 健太の承認待ち一覧には出ない。
/// 承認期限は登録した日からの日数で決め、新しい申請（5日後）が REQ-003 と REQ-002 の間に並ぶようにする。
/// </summary>
public static class SampleRequests
{
    public const string Sql = """
        INSERT OR IGNORE INTO PurchaseRequest VALUES
          ('REQ-002', '田中 翔', 'ノートPCスタンド', 6600, '在宅勤務の姿勢を改善するため', '承認待ち', NULL, NULL, '森 健太', date('now', 'localtime', '+10 days')),
          ('REQ-003', '高橋 直子', '会議用マイク', 16500, 'オンライン会議の音声を聞き取りやすくするため', '承認待ち', NULL, NULL, '森 健太', date('now', 'localtime', '+1 days')),
          ('REQ-006', '青木 遥', 'ワイヤレスマウス', 4950, '故障したマウスを交換するため', '承認済み', '森 健太', NULL, '森 健太', date('now', 'localtime', '-3 days')),
          ('REQ-008', '青木 遥', 'USB-C ハブ', 8800, 'ノートPCで外部モニターを使うため', '承認待ち', NULL, NULL, '佐藤 誠', date('now', 'localtime', '+4 days'));
        """;
}

/// <summary>申請の詳細。Reason は差し戻し理由で、ないときは null。</summary>
internal sealed record RequestDetail(string Number, string ItemName, long Amount, string Purpose, string Status, string? Reason);

/// <summary>申請者の下書き（1件だけ）。金額は入力途中の文字列のまま保存する。</summary>
internal sealed record DraftRow(string ItemName, string Amount, string Purpose);

// 申請の保存先。テストは同じファイルを開き、初期化・照合・削除を行う。
internal sealed class Database(string path)
{
    public const string Applicant = "青木 遥", Reviewer = "森 健太";

    // Reviewer は決裁した人、Approver は承認を依頼された人、Due は承認期限。
    // Quote は承認者が照合する見積書の金額。アプリは表示せず、テストが登録して照合する。
    public void CreateTables() => Execute("""
        CREATE TABLE IF NOT EXISTS PurchaseRequest(
          Number TEXT PRIMARY KEY, Applicant TEXT NOT NULL, ItemName TEXT NOT NULL, Amount INTEGER NOT NULL,
          Purpose TEXT NOT NULL, Status TEXT NOT NULL, Reviewer TEXT, Reason TEXT, Approver TEXT NOT NULL, Due TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS RequestHistory(
          Number TEXT NOT NULL, Seq INTEGER NOT NULL, Action TEXT NOT NULL, Actor TEXT NOT NULL,
          Status TEXT NOT NULL, Amount INTEGER NOT NULL, PRIMARY KEY(Number, Seq));
        CREATE TABLE IF NOT EXISTS Notification(
          Number TEXT NOT NULL, NoticeNo TEXT NOT NULL, Type TEXT NOT NULL, Recipient TEXT NOT NULL,
          Delivery TEXT NOT NULL, PRIMARY KEY(Number, NoticeNo));
        CREATE TABLE IF NOT EXISTS Quote(Number TEXT PRIMARY KEY, Amount INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS Draft(Applicant TEXT PRIMARY KEY, ItemName TEXT NOT NULL, Amount TEXT NOT NULL, Purpose TEXT NOT NULL);
        """ + SampleRequests.Sql);

    /// <summary>申請者の申請。承認待ち、差し戻し、承認済みの順に並べる。</summary>
    public List<RequestRow> Requests(string applicant) => Rows("""
        WHERE Applicant = $v
        ORDER BY CASE Status WHEN '承認待ち' THEN 0 WHEN '差し戻し' THEN 1 WHEN '承認済み' THEN 2 ELSE 3 END, Number
        """, applicant);

    /// <summary>承認者に依頼された承認待ちの申請。承認期限の近い順に並べる。</summary>
    public List<RequestRow> Pending() => Rows("WHERE Status = '承認待ち' AND Approver = $v ORDER BY Due, Number", Reviewer);

    /// <summary>承認者が決裁した申請。status は「承認済み」か「差し戻し」。</summary>
    public List<RequestRow> Decided(string status) => Rows("WHERE Status = $s AND Reviewer = $v ORDER BY Number", Reviewer, status);

    public RequestDetail Find(string number)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Number, ItemName, Amount, Purpose, Status, Reason FROM PurchaseRequest WHERE Number = $n
            """;
        command.Parameters.AddWithValue("$n", number);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException($"申請 {number} がありません。");
        return new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    public DraftRow? FindDraft()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ItemName, Amount, Purpose FROM Draft WHERE Applicant = $a";
        command.Parameters.AddWithValue("$a", Applicant);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetString(0), reader.GetString(1), reader.GetString(2)) : null;
    }

    private List<RequestRow> Rows(string condition, string value, string? status = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT Number, ItemName, Applicant, Amount, Status,
              Number = (SELECT Number FROM RequestHistory ORDER BY rowid DESC LIMIT 1)
            FROM PurchaseRequest {condition}
            """;
        command.Parameters.AddWithValue("$v", value);
        command.Parameters.AddWithValue("$s", (object?)status ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        var rows = new List<RequestRow>();
        while (reader.Read())
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4),
                !reader.IsDBNull(5) && reader.GetInt64(5) == 1));
        return rows;
    }

    // 提出時に申請・履歴・通知をまとめて登録し、下書きを消す。
    // 履歴の「下書き作成」には、保存済みの下書きがあればその金額を残す。
    public string Submit(string item, long amount, string purpose)
    {
        // サンプルの不具合を再現する。DB 照合で不合格になる例を作るときだけ設定する。
        string status = Defect == "status" ? "下書き" : "承認待ち";
        long drafted = long.TryParse(FindDraft()?.Amount, out long saved) ? saved : amount;
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        // 空いている最も小さい番号を使う。
        command.CommandText = """
            WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < 999)
            SELECT printf('REQ-%03d', MIN(n)) FROM seq WHERE printf('REQ-%03d', n) NOT IN (SELECT Number FROM PurchaseRequest)
            """;
        string number = (string)command.ExecuteScalar()!;
        command.CommandText = """
            INSERT INTO PurchaseRequest VALUES($n, $applicant, $item, $amount, $purpose, $status, NULL, NULL, $reviewer,
              date('now', 'localtime', '+5 days'));
            INSERT INTO RequestHistory VALUES($n, 1, '下書き作成', $applicant, '下書き', $drafted);
            INSERT INTO RequestHistory VALUES($n, 2, '申請', $applicant, '承認待ち', $amount);
            INSERT INTO Notification VALUES($n, 'N-01', '申請受付', $applicant, '送信済み');
            INSERT INTO Notification VALUES($n, 'N-02', '承認依頼', $reviewer, '送信済み');
            DELETE FROM Draft WHERE Applicant = $applicant;
            """;
        Bind(command, number);
        command.Parameters.AddWithValue("$item", item);
        command.Parameters.AddWithValue("$amount", amount);
        command.Parameters.AddWithValue("$drafted", drafted);
        command.Parameters.AddWithValue("$purpose", purpose);
        command.Parameters.AddWithValue("$status", status);
        command.ExecuteNonQuery();
        transaction.Commit();
        return number;
    }

    // 承認者が決裁する。
    public void Approve(string number)
    {
        // サンプルの不具合を再現する。承認しても状態が変わらない例を作るときだけ設定する。
        string status = Defect == "approve" ? "承認待ち" : "承認済み";
        Record(number, "UPDATE PurchaseRequest SET Status = $status, Reviewer = $reviewer WHERE Number = $n;",
            "承認", Reviewer, "承認済み", "承認完了", Applicant, ("$status", status));
    }

    // 承認者が理由を添えて差し戻す。金額は申請時のまま残す。
    public void SendBack(string number, string reason) =>
        Record(number, "UPDATE PurchaseRequest SET Status = '差し戻し', Reviewer = $reviewer, Reason = $reason WHERE Number = $n;",
            "差し戻し", Reviewer, "差し戻し", "差し戻し", Applicant, ("$reason", reason));

    // 申請者が差し戻された申請を修正し、同じ番号で再提出する。決裁者と差し戻し理由は消す。
    public void Resubmit(string number, string item, long amount, string purpose) =>
        Record(number, """
            UPDATE PurchaseRequest SET ItemName = $item, Amount = $amount, Purpose = $purpose, Status = '承認待ち',
              Reviewer = NULL, Reason = NULL WHERE Number = $n;
            """, "再申請", Applicant, "承認待ち", "再承認依頼", Reviewer, ("$item", item), ("$amount", amount), ("$purpose", purpose));

    // 申請を更新し、履歴と通知を次の番号で1件ずつ追加する。履歴の金額は更新後の申請金額。
    private void Record(string number, string update, string action, string actor, string status, string notice, string recipient,
        params (string Name, object Value)[] values)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = update + """
            INSERT INTO RequestHistory SELECT $n, MAX(Seq) + 1, $action, $actor, $after,
              (SELECT Amount FROM PurchaseRequest WHERE Number = $n) FROM RequestHistory WHERE Number = $n;
            INSERT INTO Notification SELECT $n, printf('N-%02d', COUNT(*) + 1), $notice, $recipient, '送信済み'
              FROM Notification WHERE Number = $n;
            """;
        Bind(command, number);
        command.Parameters.AddWithValue("$action", action);
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$after", status);
        command.Parameters.AddWithValue("$notice", notice);
        command.Parameters.AddWithValue("$recipient", recipient);
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static string? Defect => Environment.GetEnvironmentVariable("PURCHASEAPP_DEFECT");

    private static void Bind(SqliteCommand command, string number)
    {
        command.Parameters.AddWithValue("$n", number);
        command.Parameters.AddWithValue("$applicant", Applicant);
        command.Parameters.AddWithValue("$reviewer", Reviewer);
    }

    private void Execute(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        return connection;
    }
}
