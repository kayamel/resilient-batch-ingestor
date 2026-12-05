using System.Globalization;
using Microsoft.VisualBasic.FileIO;

namespace ResilientBatchIngestor;

public static class CsvIngestor
{
    static readonly string[] TimestampFormats = ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd"];

    // known hem önceki işlemleri verir hem de kabul edilen yeni kayıtlarla güncellenir; böylece
    // aynı sözlük sonraki dosyalara geçirilirse dosyalar arası tekrar da engellenir.
    // shortcut: yalnızca tek satırlık tırnaklı alanlar desteklenir, çok satırlı alan gerekirse satırları kayıt bazında oku.
    public static IngestionSummary Ingest(IEnumerable<string> lines, Dictionary<string, ValidTransaction> known)
    {
        var accepted = new List<ValidTransaction>();
        var duplicates = new List<DuplicateSkipped>();
        var quarantined = new List<QuarantinedRow>();
        var total = 0;
        var lineNo = 0;

        foreach (var line in lines)
        {
            lineNo++;
            // BOM yalnızca ilk satırda olabilir; başlık satırı veri sayılmaz.
            var text = lineNo == 1 ? line.TrimStart('﻿') : line;
            if (lineNo == 1 && text.TrimStart().StartsWith("TransactionId", StringComparison.OrdinalIgnoreCase)) continue;
            total++;

            var error = TryParse(text, out var tx);
            if (error is not null)
            {
                quarantined.Add(new QuarantinedRow(lineNo, text, error));
                continue;
            }

            // Tekrar kontrolü yalnızca geçerli satırlara uygulanır; bozuk satır Id'yi "görülmüş" yapmaz.
            if (!known.TryGetValue(tx!.TransactionId, out var existing))
            {
                known[tx.TransactionId] = tx;
                accepted.Add(tx);
            }
            else if (existing == tx)
                duplicates.Add(new DuplicateSkipped(lineNo, tx.TransactionId));
            else
                quarantined.Add(new QuarantinedRow(lineNo, text, "Aynı kimlik, farklı içerik"));
        }

        return new IngestionSummary(total, accepted.Count, duplicates.Count, quarantined.Count, accepted, duplicates, quarantined);
    }

    static string? TryParse(string line, out ValidTransaction? tx)
    {
        tx = null;
        if (string.IsNullOrWhiteSpace(line)) return "Satır boş";
        string[] f;
        try
        {
            using var parser = new TextFieldParser(new StringReader(line)) { Delimiters = [","], HasFieldsEnclosedInQuotes = true };
            f = parser.ReadFields() ?? [];
        }
        catch (MalformedLineException)
        {
            return "Satır ayrıştırılamadı (tırnak hatası)";
        }
        if (f.Length != 5) return $"Beklenen 5 sütun, bulunan {f.Length}";

        var id = f[0].Trim();
        var branch = f[2].Trim();
        var channel = f[4].Trim();
        if (id.Length == 0 || branch.Length == 0 || channel.Length == 0) return "Zorunlu alan boş";

        if (!DateTime.TryParseExact(f[1].Trim(), TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts))
            return "Geçersiz tarih";

        if (!decimal.TryParse(f[3].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
            return "Tutar sayısal değil";
        if (amount <= 0) return "Tutar sıfır veya negatif";

        tx = new ValidTransaction(id, ts, branch, amount, channel);
        return null;
    }
}
