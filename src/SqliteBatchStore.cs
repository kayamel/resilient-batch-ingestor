using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ResilientBatchIngestor;

public class SqliteBatchStore
{
    readonly string _connectionString;

    public SqliteBatchStore(string dbPath)
    {
        _connectionString = $"Data Source={dbPath}";
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS accepted_transactions (
                TransactionId TEXT PRIMARY KEY,
                Timestamp TEXT NOT NULL,
                BranchCode TEXT NOT NULL,
                Amount TEXT NOT NULL,
                Channel TEXT NOT NULL,
                IngestedAt TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS quarantined_rows (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SourceFile TEXT NOT NULL,
                LineNumber INTEGER NOT NULL,
                RawLine TEXT NOT NULL,
                Reason TEXT NOT NULL,
                QuarantinedAt TEXT NOT NULL,
                UNIQUE (SourceFile, LineNumber));
            """;
        cmd.ExecuteNonQuery();
    }

    public Dictionary<string, ValidTransaction> LoadAccepted()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT TransactionId, Timestamp, BranchCode, Amount, Channel FROM accepted_transactions";
        using var reader = cmd.ExecuteReader();
        var known = new Dictionary<string, ValidTransaction>();
        while (reader.Read())
            known[reader.GetString(0)] = new ValidTransaction(
                reader.GetString(0),
                DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                reader.GetString(2),
                decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                reader.GetString(4));
        return known;
    }

    // Tek transaction: hata olursa ne kabul edilenler ne karantina satırları yazılır (yarım yazma yok).
    public void Save(IngestionSummary summary, string sourceFile)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        var now = DateTime.UtcNow.ToString("s", CultureInfo.InvariantCulture);

        foreach (var t in summary.Accepted)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO accepted_transactions VALUES ($id, $ts, $branch, $amount, $channel, $at)";
            cmd.Parameters.AddWithValue("$id", t.TransactionId);
            cmd.Parameters.AddWithValue("$ts", t.Timestamp.ToString("s", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$branch", t.BranchCode);
            cmd.Parameters.AddWithValue("$amount", t.Amount.ToString(CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$channel", t.Channel);
            cmd.Parameters.AddWithValue("$at", now);
            cmd.ExecuteNonQuery();
        }

        foreach (var q in summary.Quarantined)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO quarantined_rows (SourceFile, LineNumber, RawLine, Reason, QuarantinedAt) VALUES ($file, $line, $raw, $reason, $at)";
            cmd.Parameters.AddWithValue("$file", sourceFile);
            cmd.Parameters.AddWithValue("$line", q.LineNumber);
            cmd.Parameters.AddWithValue("$raw", q.RawLine);
            cmd.Parameters.AddWithValue("$reason", q.Reason);
            cmd.Parameters.AddWithValue("$at", now);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }
}
