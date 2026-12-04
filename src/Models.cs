namespace ResilientBatchIngestor;

public record ValidTransaction(string TransactionId, DateTime Timestamp, string BranchCode, decimal Amount, string Channel);

public record QuarantinedRow(int LineNumber, string RawLine, string Reason);

public record DuplicateSkipped(int LineNumber, string TransactionId);

public record IngestionSummary(
    int TotalRows,
    int AcceptedCount,
    int DuplicateCount,
    int QuarantinedCount,
    List<ValidTransaction> Accepted,
    List<DuplicateSkipped> Duplicates,
    List<QuarantinedRow> Quarantined);
