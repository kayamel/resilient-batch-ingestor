using Microsoft.Data.Sqlite;
using ResilientBatchIngestor;

namespace Tests;

public class IngestionTests : IDisposable
{
    const string Header = "TransactionId,Timestamp,BranchCode,Amount,Channel";
    readonly string _db = Path.Combine(Path.GetTempPath(), $"ingest_{Guid.NewGuid():N}.db");
    readonly SqliteBatchStore _store;

    public IngestionTests() => _store = new SqliteBatchStore(_db);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_db);
    }

    IngestionSummary Run(string file, params string[] lines)
    {
        var summary = CsvIngestor.Ingest(lines, _store.LoadAccepted());
        _store.Save(summary, file);
        return summary;
    }

    T Scalar<T>(string sql)
    {
        using var conn = new SqliteConnection($"Data Source={_db}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
    }

    [Fact]
    public void ValidRows_AreParsedAndPersisted()
    {
        var s = Run("a.csv", Header, "T1,2024-03-15 09:12:44,IST01,1250.50,POS", "T2,2024-03-15,ANK02,10,Online");

        Assert.Equal(2, s.TotalRows);
        Assert.Equal(2, s.AcceptedCount);
        Assert.Equal(new ValidTransaction("T1", new DateTime(2024, 3, 15, 9, 12, 44), "IST01", 1250.50m, "POS"), s.Accepted[0]);
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM accepted_transactions"));
        Assert.Equal("1250.50", Scalar<string>("SELECT Amount FROM accepted_transactions WHERE TransactionId='T1'"));
    }

    [Fact]
    public void DuplicateWithinFile_IsSkipped()
    {
        var s = Run("a.csv", Header, "T1,2024-03-15,IST01,5,POS", "T1,2024-03-15,IST01,5,POS");

        Assert.Equal(1, s.AcceptedCount);
        Assert.Equal(1, s.DuplicateCount);
        Assert.Equal(new DuplicateSkipped(3, "T1"), s.Duplicates[0]);
        Assert.Equal(0, s.QuarantinedCount);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM accepted_transactions"));
    }

    [Fact]
    public void DuplicateAcrossFiles_IsSkipped()
    {
        Run("a.csv", Header, "T1,2024-03-15,IST01,5,POS");
        var s = Run("b.csv", Header, "T1,2024-03-15,IST01,5,POS", "T2,2024-03-16,IST01,7,POS");

        Assert.Equal(1, s.AcceptedCount);
        Assert.Equal("T1", Assert.Single(s.Duplicates).TransactionId);
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM accepted_transactions"));
        Assert.Equal("5", Scalar<string>("SELECT Amount FROM accepted_transactions WHERE TransactionId='T1'"));
    }

    [Theory]
    [InlineData("T1,2024-03-15,IST01,5", "Beklenen 5 sütun")]
    [InlineData("T1,15/13/2024,IST01,5,POS", "Geçersiz tarih")]
    [InlineData("T1,2024-03-15,IST01,0,POS", "Tutar sıfır veya negatif")]
    [InlineData("T1,2024-03-15,IST01,-3.5,POS", "Tutar sıfır veya negatif")]
    [InlineData("T1,2024-03-15,IST01,abc,POS", "Tutar sayısal değil")]
    [InlineData("T1,2024-03-15,,5,POS", "Zorunlu alan boş")]
    [InlineData("", "Satır boş")]
    [InlineData("   ", "Satır boş")]
    public void InvalidRow_IsQuarantinedWithReason(string row, string reasonPrefix)
    {
        var s = Run("bad.csv", Header, row);

        Assert.Equal(1, s.TotalRows);
        Assert.Equal(0, s.AcceptedCount);
        Assert.Equal(1, s.QuarantinedCount);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM accepted_transactions"));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM quarantined_rows"));
        Assert.StartsWith(reasonPrefix, Scalar<string>("SELECT Reason FROM quarantined_rows"));
        Assert.Equal(2, Scalar<int>("SELECT LineNumber FROM quarantined_rows"));
        Assert.Equal("bad.csv", Scalar<string>("SELECT SourceFile FROM quarantined_rows"));
        Assert.Equal(row, Scalar<string>("SELECT RawLine FROM quarantined_rows"));
    }

    [Fact]
    public void InvalidRow_DoesNotStopTheRest()
    {
        var s = Run("a.csv", Header, "T1,2024-03-15,IST01,abc,POS", "T2,2024-03-15,IST01,5,POS");

        Assert.Equal(1, s.AcceptedCount);
        Assert.Equal(1, s.QuarantinedCount);
    }

    [Fact]
    public void BomHeaderAndPaddedFields_AreHandled()
    {
        var s = Run("a.csv", "﻿" + Header, "  T1 , 2024-03-15 09:00:00 , IST01 , 12.5 , POS  ");

        Assert.Equal(1, s.TotalRows);
        Assert.Equal(0, s.QuarantinedCount);
        Assert.Equal(new ValidTransaction("T1", new DateTime(2024, 3, 15, 9, 0, 0), "IST01", 12.5m, "POS"), Assert.Single(s.Accepted));
    }

    [Fact]
    public void BomOnFirstDataRowWithoutHeader_IsStripped()
    {
        var s = Run("a.csv", "﻿T1,2024-03-15,IST01,5,POS");

        Assert.Equal(1, s.AcceptedCount);
        Assert.Equal("T1", s.Accepted[0].TransactionId);
    }

    [Fact]
    public void SameIdNumericallyEqualAmount_IsDuplicate()
    {
        var s = Run("a.csv", Header, "T1,2024-03-15,IST01,100.00,POS", "T1,2024-03-15,IST01,100.0,POS");

        Assert.Equal(1, s.DuplicateCount);
        Assert.Equal(0, s.QuarantinedCount);
    }

    [Fact]
    public void SameIdDifferentAmount_InSameFile_IsQuarantined()
    {
        var s = Run("a.csv", Header, "TX-42,2024-03-15,IST01,100.00,POS", "TX-42,2024-03-15,IST01,900.00,POS");

        Assert.Equal(1, s.AcceptedCount);
        Assert.Equal(0, s.DuplicateCount);
        Assert.Equal("Aynı kimlik, farklı içerik", Assert.Single(s.Quarantined).Reason);
        Assert.Equal("100.00", Scalar<string>("SELECT Amount FROM accepted_transactions WHERE TransactionId='TX-42'"));
    }

    [Fact]
    public void SameIdDifferentAmount_InLaterRun_IsQuarantined()
    {
        Run("a.csv", Header, "TX-42,2024-03-15,IST01,100.00,POS");
        var s = Run("b.csv", Header, "TX-42,2024-03-15,IST01,900.00,POS");

        Assert.Equal(0, s.AcceptedCount);
        Assert.Equal("Aynı kimlik, farklı içerik", Assert.Single(s.Quarantined).Reason);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM accepted_transactions"));
        Assert.Equal("100.00", Scalar<string>("SELECT Amount FROM accepted_transactions WHERE TransactionId='TX-42'"));
    }

    [Fact]
    public void RerunningBadFile_DoesNotDuplicateQuarantineRows()
    {
        Run("bad.csv", Header, "T1,2024-03-15,IST01,abc,POS");
        var s = Run("bad.csv", Header, "T1,2024-03-15,IST01,abc,POS");

        Assert.Equal(1, s.QuarantinedCount);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM quarantined_rows"));
    }

    [Fact]
    public void QuotedFieldWithComma_IsParsed()
    {
        var s = Run("a.csv", Header, "T1,2024-03-15,\"Merkez, Elazığ\",5,POS");

        Assert.Equal(0, s.QuarantinedCount);
        Assert.Equal("Merkez, Elazığ", Assert.Single(s.Accepted).BranchCode);
    }
}
