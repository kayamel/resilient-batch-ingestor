# resilient-batch-ingestor

[English Documentation](README.md)

Åube ve depo sistemlerinden gelen gÃ¼nlÃ¼k iÅŸlem CSV dosyalarÄ± sÄ±k sÄ±k bozuk gelir: sÃ¼tunu eksik satÄ±rlar, sayÄ±sal olmayan veya negatif tutarlar, bozuk tarihler ve aÄŸ kesintisinden sonra aynÄ± `TransactionId` deÄŸerleriyle yeniden gÃ¶nderilen dosyalar. Ä°lk hatalÄ± satÄ±rda hata veren bir yÃ¼kleyici dosyanÄ±n geri kalanÄ±nÄ± kaybeder, kÃ¶rlemesine ekleyen bir yÃ¼kleyici ise aynÄ± iÅŸlemi iki kez kaydeder.

Bu proje her satÄ±rÄ± ayrÄ± ayrÄ± okur, doÄŸrular ve Ã¼Ã§ sonuÃ§tan birine ayÄ±rÄ±r: kabul edilir, tekrar olarak atlanÄ±r ya da satÄ±r numarasÄ±, ham metin ve hata sebebiyle karantinaya alÄ±nÄ±r. HatalÄ± bir satÄ±r dosyanÄ±n akÄ±ÅŸÄ±nÄ± durdurmaz. SonuÃ§lar SQLite'a yazÄ±lÄ±r; aynÄ± dosya (veya iÃ§eriÄŸi kÄ±smen aynÄ± olan bir dosya) tekrar Ã§alÄ±ÅŸtÄ±rÄ±ldÄ±ÄŸÄ±nda hiÃ§bir kayÄ±t ikinci kez eklenmez.

![HatalÄ± Veri AkÄ±ÅŸÄ± OnarÄ±cÄ± CLI Ã‡Ä±ktÄ±sÄ±](docs/cli_preview.png)

## Temel Ã–zellikler

- **Hata izolasyonu:** her satÄ±r baÄŸÄ±msÄ±z doÄŸrulanÄ±r. SÃ¼tunu eksik, tutarÄ± sÄ±fÄ±r/negatif veya sayÄ±sal olmayan, tarihi geÃ§ersiz ya da zorunlu alanÄ± boÅŸ olan satÄ±r karantinaya alÄ±nÄ±r, dosyanÄ±n geri kalanÄ± iÅŸlenmeye devam eder.
- **Idempotency:** bir dosyada iki kez geÃ§en veya Ã¶nceki bir dosyadan `accepted_transactions` tablosunda zaten bulunan `TransactionId`, hata sayÄ±lmaz; iÃ§eriÄŸi aynÄ±ysa `DuplicateSkipped` olarak raporlanÄ±r (tutarlar sayÄ±sal karÅŸÄ±laÅŸtÄ±rÄ±lÄ±r, `100.00` ile `100.0` eÅŸittir). AynÄ± Id farklÄ± iÃ§erikle gelirse ilk kayÄ±t korunur, yeni satÄ±r "AynÄ± kimlik, farklÄ± iÃ§erik" sebebiyle karantinaya alÄ±nÄ±r. Karantinaya alÄ±nan bir satÄ±r kendi Id'sini "gÃ¶rÃ¼lmÃ¼ÅŸ" yapmaz.
- **Atomik yazma:** bir dosyadan gelen kabul edilen kayÄ±tlar ve karantina satÄ±rlarÄ± tek bir SQLite transaction'Ä± iÃ§inde yazÄ±lÄ±r. Yazma sÄ±rasÄ±nda hata olursa o dosyadan hiÃ§bir ÅŸey kaydedilmez.
- **Girdi temizliÄŸi:** ilk satÄ±rdaki UTF-8 BOM karakteri temizlenir, baÅŸlÄ±k satÄ±rÄ± atlanÄ±r, alanlarÄ±n baÅŸ/son boÅŸluklarÄ± kÄ±rpÄ±lÄ±r. BoÅŸ ve yalnÄ±zca boÅŸluk iÃ§eren satÄ±rlar sessizce atÄ±lmaz; "SatÄ±r boÅŸ" sebebiyle karantinaya alÄ±nÄ±r.

Kabul edilen tarih biÃ§imleri: `yyyy-MM-dd HH:mm:ss`, `yyyy-MM-ddTHH:mm:ss`, `yyyy-MM-dd`. Tutarlar invariant culture ile (ondalÄ±k ayÄ±rÄ±cÄ± `.`) okunur ve sÄ±fÄ±rdan bÃ¼yÃ¼k olmalÄ±dÄ±r.

## VeritabanÄ± ÅemasÄ±

`accepted_transactions` geÃ§erli ve tekrar olmayan iÅŸlemleri tutar.

| Kolon | Tip | GÃ¶revi |
|---|---|---|
| `TransactionId` | TEXT, primary key | Idempotency anahtarÄ±; primary key ikinci eklemeyi veritabanÄ± seviyesinde de engeller |
| `Timestamp` | TEXT | Ä°ÅŸlem zamanÄ±, ISO 8601 (`yyyy-MM-ddTHH:mm:ss`) |
| `BranchCode` | TEXT | Kaynak ÅŸube |
| `Amount` | TEXT | OndalÄ±k sayÄ±, kayan nokta yuvarlama hatasÄ± olmasÄ±n diye metin olarak saklanÄ±r |
| `Channel` | TEXT | Ã–rneÄŸin POS, Online, Mobile |
| `IngestedAt` | TEXT | KaydÄ±n yazÄ±ldÄ±ÄŸÄ± UTC zamanÄ± |

`quarantined_rows` doÄŸrulamadan geÃ§emeyen satÄ±rlarÄ± tutar.

| Kolon | Tip | GÃ¶revi |
|---|---|---|
| `Id` | INTEGER, primary key, autoincrement | SatÄ±r tanÄ±mlayÄ±cÄ±sÄ± |
| `SourceFile` | TEXT | SatÄ±rÄ±n geldiÄŸi dosya adÄ± |
| `LineNumber` | INTEGER | Dosyadaki 1 tabanlÄ± satÄ±r numarasÄ± (baÅŸlÄ±k 1. satÄ±rdÄ±r) |
| `RawLine` | TEXT | Elle inceleme iÃ§in Ã¶zgÃ¼n satÄ±r metni |
| `Reason` | TEXT | SatÄ±rÄ±n neden reddedildiÄŸi |
| `QuarantinedAt` | TEXT | KaydÄ±n yazÄ±ldÄ±ÄŸÄ± UTC zamanÄ± |

Tekrarlar Ã¶zette raporlanÄ±r, iki tabloya da yazÄ±lmaz.

## Proje YapÄ±sÄ±

```
src/        Ã‡ekirdek kÃ¼tÃ¼phane: modeller, CsvIngestor (ayrÄ±ÅŸtÄ±rma, doÄŸrulama, tekrar tespiti), SqliteBatchStore
cli/        Tek bir CSV dosyasÄ±nÄ± batch_ingest.db iÃ§ine aktaran ve Ã¶zeti yazdÄ±ran konsol uygulamasÄ±
tests/      AyrÄ±ÅŸtÄ±rÄ±cÄ± ve SQLite kalÄ±cÄ±lÄ±ÄŸÄ± iÃ§in xUnit testleri
samples/    branch_transactions.csv: geÃ§erli, tekrar eden ve bozuk satÄ±rlar iÃ§eren 14 satÄ±rlÄ±k dosya
```

`CsvIngestor.Ingest(lines, processedIds)` satÄ±rlarÄ± ve bilinen kabul edilmiÅŸ kayÄ±tlarÄ±n sÃ¶zlÃ¼ÄŸÃ¼nÃ¼ alan statik bir metottur; `IngestionSummary` dÃ¶ndÃ¼rÃ¼r (`TotalRows`, `AcceptedCount`, `DuplicateCount`, `QuarantinedCount` ve Ã¼Ã§ liste). `SqliteBatchStore` bilinen kayÄ±tlarÄ± yÃ¼kler ve Ã¶zeti kaydeder. Ä°kisi arasÄ±nda baÅŸka bir katman yoktur.

## Kurulum ve Ã‡alÄ±ÅŸtÄ±rma

.NET 10 SDK gerekir.

```
dotnet test
dotnet run --project cli -- samples/branch_transactions.csv
```

CLI, `batch_ingest.db` dosyasÄ± yoksa bulunduÄŸu dizinde oluÅŸturur.

## Ã–rnek CLI Ã‡Ä±ktÄ±sÄ±

`samples/branch_transactions.csv` dosyasÄ±nÄ±n ilk Ã§alÄ±ÅŸtÄ±rmasÄ± (14 veri satÄ±rÄ±):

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

AynÄ± dosyanÄ±n ikinci Ã§alÄ±ÅŸtÄ±rmasÄ±. Yedi geÃ§erli satÄ±rÄ±n hepsi (iki Id iki kez geÃ§tiÄŸi iÃ§in dokuz satÄ±r) artÄ±k veritabanÄ±ndaki kayÄ±tlarÄ±n tekrarÄ±dÄ±r:

```
Toplam satir : 14
Kabul edilen : 0
Duplicate    : 9
Karantina    : 5
```

SatÄ±r numaralarÄ± baÅŸlÄ±ÄŸÄ± 1. satÄ±r sayar. Karantina sebepleri: eksik sÃ¼tun, geÃ§ersiz tarih, sÄ±fÄ±r veya negatif tutar, sayÄ±sal olmayan tutar. BoÅŸ zorunlu alan iÃ§in sebep "Zorunlu alan boÅŸ", boÅŸ satÄ±r iÃ§in "SatÄ±r boÅŸ" yazÄ±lÄ±r.

## Mevcut SÄ±nÄ±rlar

- Alanlar `TextFieldParser` ile ayrÄ±ÅŸtÄ±rÄ±lÄ±r; `"Merkez, ElazÄ±ÄŸ"` gibi tek satÄ±rlÄ±k tÄ±rnaklÄ± alanlar desteklenir. Birden Ã§ok satÄ±ra yayÄ±lan alanlar kapsam dÄ±ÅŸÄ±dÄ±r: dosya satÄ±r satÄ±r okunur ve bÃ¶yle bir satÄ±r karantinaya alÄ±nÄ±r.
- CLI her Ã§alÄ±ÅŸtÄ±rmada tek dosya iÅŸler. SatÄ±rlar tembel okunur, ancak kabul edilen, tekrar eden ve karantinaya alÄ±nan listeler dosya kaydedilene kadar bellekte tutulur; Ã§ok bÃ¼yÃ¼k dosyalar iÃ§in parÃ§alÄ± iÅŸleme gerekir.
- Karantina satÄ±rlarÄ± kaynak dosya ve satÄ±r numarasÄ± bazÄ±nda tekildir; aynÄ± dosyayÄ± yeniden Ã§alÄ±ÅŸtÄ±rmak bunlarÄ± tekrar kaydetmez. Bu deÄŸiÅŸiklikten Ã¶nce oluÅŸturulmuÅŸ veritabanlarÄ±na tekillik indeksi elle eklenmelidir.
- YalnÄ±zca yukarÄ±daki Ã¼Ã§ tarih biÃ§imi kabul edilir; `15/03/2024` gibi belirsiz biÃ§imler karantinaya alÄ±nÄ±r.

Licensed under the [MIT License](LICENSE).
