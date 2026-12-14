# resilient-batch-ingestor

[TÃ¼rkÃ§e DokÃ¼mantasyon](README.tr.md)

Branch and warehouse systems send daily transaction CSV files, and those files are often damaged: rows with missing columns, non-numeric or negative amounts, malformed dates, and whole files re-sent after a network interruption with the same `TransactionId` values. A loader that throws on the first bad row loses the rest of the file, and a loader that blindly re-inserts creates duplicate transactions.

This project reads each row on its own, validates it, and sorts it into one of three outcomes: accepted, skipped as a duplicate, or quarantined with the line number, the raw text and the reason. A bad row never stops the file. Results are stored in SQLite, so running the same file (or an overlapping one) again does not insert anything twice.

![Resilient Batch Ingestor CLI Output](docs/cli_preview.png)

## Core Capabilities

- **Fault isolation:** every row is validated independently. A row with a missing column, a zero or negative amount, a non-numeric amount, an invalid timestamp or an empty required field is quarantined and the rest of the file continues.
- **Idempotency:** a `TransactionId` that appears twice in one file, or that is already in `accepted_transactions` from an earlier file, is reported as `DuplicateSkipped` and is not counted as an error, provided its content is the same (amounts are compared numerically, so `100.00` equals `100.0`). The same id with different content keeps the first record and quarantines the new row with "AynÄ± kimlik, farklÄ± iÃ§erik". A quarantined row does not mark its id as seen.
- **Atomic writes:** accepted transactions and quarantined rows from one file are written in a single SQLite transaction. If the write fails, nothing from that file is stored.
- **Input cleanup:** a UTF-8 BOM on the first line is removed, the header line is skipped, and leading/trailing whitespace in fields is trimmed. Blank and whitespace-only lines are quarantined with the reason "SatÄ±r boÅŸ" rather than silently dropped.

Accepted timestamp formats: `yyyy-MM-dd HH:mm:ss`, `yyyy-MM-ddTHH:mm:ss`, `yyyy-MM-dd`. Amounts are parsed with the invariant culture (`.` as decimal separator) and must be greater than zero.

## Storage Schema

`accepted_transactions` holds valid, non-duplicate transactions.

| Column | Type | Role |
|---|---|---|
| `TransactionId` | TEXT, primary key | Idempotency key; the primary key also prevents a second insert at the database level |
| `Timestamp` | TEXT | Transaction time, ISO 8601 (`yyyy-MM-ddTHH:mm:ss`) |
| `BranchCode` | TEXT | Source branch |
| `Amount` | TEXT | Decimal stored as text to avoid floating-point rounding |
| `Channel` | TEXT | For example POS, Online, Mobile |
| `IngestedAt` | TEXT | UTC time the row was written |

`quarantined_rows` holds rows that failed validation.

| Column | Type | Role |
|---|---|---|
| `Id` | INTEGER, primary key, autoincrement | Row identifier |
| `SourceFile` | TEXT | File name the row came from |
| `LineNumber` | INTEGER | 1-based line number in that file (the header is line 1) |
| `RawLine` | TEXT | Original line text, for manual review |
| `Reason` | TEXT | Why the row was rejected |
| `QuarantinedAt` | TEXT | UTC time the row was written |

Duplicates are reported in the summary but are not stored in either table.

## Project Structure

```
src/        Core library: models, CsvIngestor (parsing, validation, duplicate detection), SqliteBatchStore
cli/        Console app that ingests one CSV file into batch_ingest.db and prints the summary
tests/      xUnit tests for the ingestor and the SQLite persistence
samples/    branch_transactions.csv, a 14-row file with valid, duplicate and broken rows
```

`CsvIngestor.Ingest(lines, processedIds)` is a static method that takes the lines and the dictionary of known accepted transactions and returns an `IngestionSummary` (`TotalRows`, `AcceptedCount`, `DuplicateCount`, `QuarantinedCount` and the three lists). `SqliteBatchStore` loads the known transactions and saves a summary. There is no other layer between them.

## Getting Started

Requires the .NET 10 SDK.

```
dotnet test
dotnet run --project cli -- samples/branch_transactions.csv
```

The CLI creates `batch_ingest.db` in the current directory if it does not exist.

## Example CLI Output

First run of `samples/branch_transactions.csv` (14 data rows):

```
Toplam satir : 14
Kabul edilen : 7
Duplicate    : 2
Karantina    : 5
  [Duplicate] satir 5: T1002
  [Duplicate] satir 13: T1003
  [Karantina] satir 6: Beklenen 5 sÃ¼tun, bulunan 4 | T1004,2024-03-15 09:41:10,IST01,310.75
  [Karantina] satir 7: GeÃ§ersiz tarih | T1005,15/13/2024 10:02:11,ANK02,520.00,Mobile
  [Karantina] satir 8: Tutar sÄ±fÄ±r veya negatif | T1006,2024-03-15 10:20:45,IZM03,0,POS
  [Karantina] satir 9: Tutar sÄ±fÄ±r veya negatif | T1007,2024-03-15 10:33:19,IZM03,-75.25,Online
  [Karantina] satir 10: Tutar sayÄ±sal deÄŸil | T1008,2024-03-15 10:48:56,ANK02,abc,Mobile
```

Second run of the same file. All seven valid rows (nine lines, because two ids appear twice) are now duplicates of what is already in the database:

```
Toplam satir : 14
Kabul edilen : 0
Duplicate    : 9
Karantina    : 5
```

Line numbers count the header as line 1. The console labels and the quarantine reasons are in Turkish: "Beklenen 5 sÃ¼tun" is "expected 5 columns", "GeÃ§ersiz tarih" is "invalid date", "Tutar sÄ±fÄ±r veya negatif" is "amount is zero or negative", "Tutar sayÄ±sal deÄŸil" is "amount is not numeric", "Zorunlu alan boÅŸ" is "required field is empty".

## Current Limitations

- Fields are parsed with `TextFieldParser`, so single-line quoted fields such as `"Merkez, ElazÄ±ÄŸ"` are supported. Fields that span multiple lines are out of scope: the file is read line by line and such a row is quarantined.
- One file is processed per CLI run. The lines are read lazily, but the accepted, duplicate and quarantined lists are held in memory until the file is saved, so very large files need batching.
- Quarantined rows are unique per source file and line number, so re-running the same file does not store them again. Databases created before this change need the unique index added by hand.
- Only the three timestamp formats above are accepted; ambiguous formats such as `15/03/2024` are quarantined.

Licensed under the [MIT License](LICENSE).
