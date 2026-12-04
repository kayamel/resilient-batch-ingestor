using ResilientBatchIngestor;

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Kullanim: dotnet run --project cli -- <dosya.csv>");
    return 1;
}

var store = new SqliteBatchStore("batch_ingest.db");
var summary = CsvIngestor.Ingest(File.ReadLines(args[0]), store.LoadProcessedIds());
store.Save(summary, Path.GetFileName(args[0]));

Console.WriteLine($"Toplam satir : {summary.TotalRows}");
Console.WriteLine($"Kabul edilen : {summary.AcceptedCount}");
Console.WriteLine($"Duplicate    : {summary.DuplicateCount}");
Console.WriteLine($"Karantina    : {summary.QuarantinedCount}");
foreach (var d in summary.Duplicates)
    Console.WriteLine($"  [Duplicate] satir {d.LineNumber}: {d.TransactionId}");
foreach (var q in summary.Quarantined)
    Console.WriteLine($"  [Karantina] satir {q.LineNumber}: {q.Reason} | {q.RawLine}");
return 0;
