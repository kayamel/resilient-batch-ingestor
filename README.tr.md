# resilient-batch-ingestor

[English Documentation](README.md)

Şube ve depo sistemlerinden gelen günlük işlem CSV dosyaları sık sık bozuk gelir: sütunu eksik satırlar, sayısal olmayan veya negatif tutarlar, bozuk tarihler ve ağ kesintisinden sonra aynı `TransactionId` değerleriyle yeniden gönderilen dosyalar. İlk hatalı satırda hata veren bir yükleyici dosyanın geri kalanını kaybeder, körlemesine ekleyen bir yükleyici ise aynı işlemi iki kez kaydeder.

Bu proje her satırı ayrı ayrı okur, doğrular ve üç sonuçtan birine ayırır: kabul edilir, tekrar olarak atlanır ya da satır numarası, ham metin ve hata sebebiyle karantinaya alınır. Hatalı bir satır dosyanın akışını durdurmaz. Sonuçlar SQLite'a yazılır; aynı dosya (veya içeriği kısmen aynı olan bir dosya) tekrar çalıştırıldığında hiçbir kayıt ikinci kez eklenmez.

![Hatalı Veri Akışı Onarıcı CLI Çıktısı](docs/cli_preview.png)

## Temel Özellikler

- **Hata izolasyonu:** her satır bağımsız doğrulanır. Sütunu eksik, tutarı sıfır/negatif veya sayısal olmayan, tarihi geçersiz ya da zorunlu alanı boş olan satır karantinaya alınır, dosyanın geri kalanı işlenmeye devam eder.
- **Idempotency:** bir dosyada iki kez geçen veya önceki bir dosyadan `accepted_transactions` tablosunda zaten bulunan `TransactionId`, hata sayılmaz; içeriği aynıysa `DuplicateSkipped` olarak raporlanır (tutarlar sayısal karşılaştırılır, `100.00` ile `100.0` eşittir). Aynı Id farklı içerikle gelirse ilk kayıt korunur, yeni satır "Aynı kimlik, farklı içerik" sebebiyle karantinaya alınır. Karantinaya alınan bir satır kendi Id'sini "görülmüş" yapmaz.
- **Atomik yazma:** bir dosyadan gelen kabul edilen kayıtlar ve karantina satırları tek bir SQLite transaction'ı içinde yazılır. Yazma sırasında hata olursa o dosyadan hiçbir şey kaydedilmez.
- **Girdi temizliği:** ilk satırdaki UTF-8 BOM karakteri temizlenir, başlık satırı atlanır, alanların baş/son boşlukları kırpılır. Boş ve yalnızca boşluk içeren satırlar sessizce atılmaz; "Satır boş" sebebiyle karantinaya alınır.

Kabul edilen tarih biçimleri: `yyyy-MM-dd HH:mm:ss`, `yyyy-MM-ddTHH:mm:ss`, `yyyy-MM-dd`. Tutarlar invariant culture ile (ondalık ayırıcı `.`) okunur ve sıfırdan büyük olmalıdır.

## Veritabanı Şeması

`accepted_transactions` geçerli ve tekrar olmayan işlemleri tutar.

| Kolon | Tip | Görevi |
|---|---|---|
| `TransactionId` | TEXT, primary key | Idempotency anahtarı; primary key ikinci eklemeyi veritabanı seviyesinde de engeller |
| `Timestamp` | TEXT | İşlem zamanı, ISO 8601 (`yyyy-MM-ddTHH:mm:ss`) |
| `BranchCode` | TEXT | Kaynak şube |
| `Amount` | TEXT | Ondalık sayı, kayan nokta yuvarlama hatası olmasın diye metin olarak saklanır |
| `Channel` | TEXT | Örneğin POS, Online, Mobile |
| `IngestedAt` | TEXT | Kaydın yazıldığı UTC zamanı |

`quarantined_rows` doğrulamadan geçemeyen satırları tutar.

| Kolon | Tip | Görevi |
|---|---|---|
| `Id` | INTEGER, primary key, autoincrement | Satır tanımlayıcısı |
| `SourceFile` | TEXT | Satırın geldiği dosya adı |
| `LineNumber` | INTEGER | Dosyadaki 1 tabanlı satır numarası (başlık 1. satırdır) |
| `RawLine` | TEXT | Elle inceleme için özgün satır metni |
| `Reason` | TEXT | Satırın neden reddedildiği |
| `QuarantinedAt` | TEXT | Kaydın yazıldığı UTC zamanı |

Tekrarlar özette raporlanır, iki tabloya da yazılmaz.

## Proje Yapısı

```
src/        Çekirdek kütüphane: modeller, CsvIngestor (ayrıştırma, doğrulama, tekrar tespiti), SqliteBatchStore
cli/        Tek bir CSV dosyasını batch_ingest.db içine aktaran ve özeti yazdıran konsol uygulaması
tests/      Ayrıştırıcı ve SQLite kalıcılığı için xUnit testleri
samples/    branch_transactions.csv: geçerli, tekrar eden ve bozuk satırlar içeren 14 satırlık dosya
```

`CsvIngestor.Ingest(lines, processedIds)` satırları ve bilinen kabul edilmiş kayıtların sözlüğünü alan statik bir metottur; `IngestionSummary` döndürür (`TotalRows`, `AcceptedCount`, `DuplicateCount`, `QuarantinedCount` ve üç liste). `SqliteBatchStore` bilinen kayıtları yükler ve özeti kaydeder. İkisi arasında başka bir katman yoktur.

## Kurulum ve Çalıştırma

.NET 10 SDK gerekir.

```
dotnet test
dotnet run --project cli -- samples/branch_transactions.csv
```

CLI, `batch_ingest.db` dosyası yoksa bulunduğu dizinde oluşturur.

## Örnek CLI Çıktısı

`samples/branch_transactions.csv` dosyasının ilk çalıştırması (14 veri satırı):

```
Toplam satir : 14
Kabul edilen : 7
Duplicate    : 2
Karantina    : 5
  [Duplicate] satir 5: T1002
  [Duplicate] satir 13: T1003
  [Karantina] satir 6: Beklenen 5 sütun, bulunan 4 | T1004,2024-03-15 09:41:10,IST01,310.75
  [Karantina] satir 7: Geçersiz tarih | T1005,15/13/2024 10:02:11,ANK02,520.00,Mobile
  [Karantina] satir 8: Tutar sıfır veya negatif | T1006,2024-03-15 10:20:45,IZM03,0,POS
  [Karantina] satir 9: Tutar sıfır veya negatif | T1007,2024-03-15 10:33:19,IZM03,-75.25,Online
  [Karantina] satir 10: Tutar sayısal değil | T1008,2024-03-15 10:48:56,ANK02,abc,Mobile
```

Aynı dosyanın ikinci çalıştırması. Yedi geçerli satırın hepsi (iki Id iki kez geçtiği için dokuz satır) artık veritabanındaki kayıtların tekrarıdır:

```
Toplam satir : 14
Kabul edilen : 0
Duplicate    : 9
Karantina    : 5
```

Satır numaraları başlığı 1. satır sayar. Karantina sebepleri: eksik sütun, geçersiz tarih, sıfır veya negatif tutar, sayısal olmayan tutar. Boş zorunlu alan için sebep "Zorunlu alan boş", boş satır için "Satır boş" yazılır.

## Mevcut Sınırlar

- Alanlar `TextFieldParser` ile ayrıştırılır; `"Merkez, Elazığ"` gibi tek satırlık tırnaklı alanlar desteklenir. Birden çok satıra yayılan alanlar kapsam dışıdır: dosya satır satır okunur ve böyle bir satır karantinaya alınır.
- CLI her çalıştırmada tek dosya işler. Satırlar tembel okunur, ancak kabul edilen, tekrar eden ve karantinaya alınan listeler dosya kaydedilene kadar bellekte tutulur; çok büyük dosyalar için parçalı işleme gerekir.
- Karantina satırları kaynak dosya ve satır numarası bazında tekildir; aynı dosyayı yeniden çalıştırmak bunları tekrar kaydetmez. Bu değişiklikten önce oluşturulmuş veritabanlarına tekillik indeksi elle eklenmelidir.
- Yalnızca yukarıdaki üç tarih biçimi kabul edilir; `15/03/2024` gibi belirsiz biçimler karantinaya alınır.

Copyright (c) 2026 Melisa Kaya. All rights reserved.
