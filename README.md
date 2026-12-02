# Seanscope

BIST ve ABD hisselerini tek çalışma alanında izleyen, grafik üzerinden **sanal** emir verilebilen web tabanlı piyasa terminali.

Paneller sürüklenip yerleştirilir, grafikler canlı akar, emirler bir simülasyon motorunda gerçekleşir. Piyasa verisi sentetik olarak üretilebilir ya da gerçek sağlayıcılardan (BIST için apinoktam, ABD için Alpaca) alınabilir.

> **Gerçek emir yoktur.** Alım satım, bakiye ve pozisyonlar tamamen uygulamanın kendi simülasyonudur. Uygulama dışarıya yalnızca piyasa verisi sağlayıcılarının adreslerine istek atabilir; aracı kurum emir ve hesap adresleri kod düzeyinde engellenir ([`OutboundAllowlist`](src/Terminal.Hosting/OutboundAllowlist.cs)).

## Özellikler

**Çalışma alanı**
- Sürükle bırak ile düzenlenen paneller (Dockview). Kullanıcı başına 10 çalışma alanı, her birinde en çok 20 panel.
- Dokuz panel türü: Takip listesi, Grafik, Emir formu, Varlık detayı, Emirler, Pozisyonlar, Bakiye, Gerçekleşmeler, Alarmlar.
- Bağlantı grupları: aynı gruptaki paneller seçili sembolü paylaşır.
- Paneller ayrı bir tarayıcı penceresine taşınabilir. Dar ekranlarda sadeleştirilmiş bir görünüm açılır.
- Koyu ve açık tema.

**Grafik**
- Beş grafik tipi: mum, içi boş mum, OHLC çubuk, çizgi, alan.
- 1 dakika, 5 dakika, 15 dakika, 1 saat ve 1 gün periyotları. Son mum canlı güncellenir.
- İmlecin altındaki mumun açılış, en yüksek, en düşük, kapanış, değişim ve hacim bilgisi.
- Veri olmayan aralıklar boş bırakılır ve işaretlenir. Bağlantı kopup geri geldiğinde grafik eksik mumları kendisi tamamlar.
- Sağ tık ile o fiyata alarm kurma; kurulu alarmlar grafikte çizgi olarak görünür.

**Sanal işlem**
- Piyasa (market) ve limit emir; gün içi (day) ya da iptal edilene kadar (GTC) geçerlilik.
- Kısmi gerçekleşme, komisyon ve limit emirde bakiye rezervasyonu.
- Her hesap 1.000.000 TRY ve 50.000 USD ile açılır.
- Aynı emir iki kez gönderilirse ikinci istek mevcut emri döndürür (idempotency anahtarı). Hesap mutabakatı için ayrı bir komut vardır.

**Alarmlar**
- Fiyat eşiği alarmları: tek seferlik ya da bekleme süreli otomatik. Tetiklenince anlık bildirim gelir.

**Piyasa verisi**
- **Sentetik mod (varsayılan):** 28 BIST ve 22 ABD hissesi için gerçekçi fiyat akışı. İlk açılışta 30 günlük geçmiş üretir; dışarıya hiç istek atmaz.
- **Canlı mod:** BIST için apinoktam, ABD için Alpaca (IEX canlı akışı ve geçmiş mumlar). Her sağlayıcının toplam 500 HTTP isteklik, sıfırlanmayan bir bütçesi vardır.

## Mimari

```mermaid
flowchart LR
    subgraph worker["Terminal.MarketWorker"]
        feed["Sentetik piyasa<br/>veya sağlayıcı adaptörü"]
        bars["bar-builder"]
        quotes["quote-cache"]
    end

    subgraph api["Terminal.Api (modüler monolit)"]
        market["MarketRead<br/>fan-out"]
        paper["PaperTrading<br/>dolum motoru, outbox"]
        alerts["Alerts<br/>alarm motoru"]
    end

    kafka[("Kafka")]
    redis[("Redis")]
    pg[("PostgreSQL")]
    web["React SPA"]

    feed -- "market.trades.v1<br/>market.quotes.v1" --> kafka
    kafka --> bars
    kafka --> quotes
    bars -- "market.bars.v1" --> kafka
    bars --> pg
    bars --> redis
    quotes --> redis
    kafka --> market
    kafka --> paper
    kafka --> alerts
    paper -- "paper.orders.v1" --> kafka
    alerts -- "alerts.triggered.v1" --> kafka
    paper --> pg
    alerts --> pg
    market -- "SignalR /hubs/market" --> web
    paper -- "SignalR /hubs/account" --> web
    alerts -- "SignalR /hubs/alerts" --> web
```

- **Terminal.MarketWorker** fiyat akışını üretir ya da sağlayıcıdan çeker ve Kafka'ya yazar. `bar-builder` işlemlerden dakikalık mumları kurar; kapananları PostgreSQL'e, açık mumu Redis'e yazar ve `market.bars.v1`'e basar. Üst periyotlar (5m, 15m, 1h, 1d) PostgreSQL'de türetilir. `quote-cache` son fiyatları Redis'te tutar.
- **Terminal.Api** modüler bir monolittir: Identity, MarketRead, Workspace, PaperTrading, Alerts. Her modülün kendi `DbContext`'i ve kendi PostgreSQL şeması vardır (`identity`, `market`, `workspace`, `paper`, `alerts`). Modüller birbirinin tablosuna erişmez; `Terminal.Contracts` üzerinden konuşur.
- **Teslim garantisi:** Emir ve alarm olayları Outbox ile yayınlanır, tüketiciler Inbox ile tekrarı eler. İşlenemeyen mesajlar `dlq.v1`'e düşer. Redis, Kafka ya da PostgreSQL erişilemezse API `503` ve `Retry-After` döner.
- **Tarayıcı** sunucu verisini TanStack Query ile alır, canlı fiyatları SignalR (MessagePack) ile dinler. Fiyat güncellemeleri React state'ine yazılmaz; grafik serisine ve satır aboneliklerine doğrudan gider, ekran güncellemeleri `requestAnimationFrame` ile birleştirilir.

## Teknolojiler

| Katman | Kullanılanlar |
|---|---|
| Backend | .NET 10, ASP.NET Core, EF Core 10 (Npgsql), SignalR (MessagePack), NodaTime |
| Mesajlaşma ve önbellek | Apache Kafka 4.4 (KRaft, Confluent.Kafka), Redis 8.12 (StackExchange.Redis) |
| Veritabanı | PostgreSQL 18.4 |
| Frontend | React 19, TypeScript 6, Vite 8, TanStack Query ve Virtual, Zustand, zod, Dockview, Lightweight Charts 5 |
| Gözlemlenebilirlik | OpenTelemetry, Prometheus, Jaeger, Grafana |
| Test | xUnit v3, Shouldly, Testcontainers, Vitest, Playwright, k6 |

Paket sürümleri sabittir: NuGet için `Directory.Packages.props` ve `packages.lock.json`, web için `apps/web/pnpm-lock.yaml`. Docker imajları sabit etiketlidir.

## Proje yapısı

```text
.
├── apps/web/                 React uygulaması (Vite), Playwright testleri (e2e/)
├── src/
│   ├── Terminal.Api/         HTTP API, SignalR hub'ları, yönetim komutları
│   ├── Terminal.MarketWorker/ Sentetik piyasa, sağlayıcı adaptörleri, mum üretici
│   ├── Terminal.Contracts/   Modüller arası sözleşmeler ve olaylar
│   ├── Terminal.Hosting/     Ortak altyapı: Kafka, Redis, PostgreSQL, telemetri, sağlık
│   └── Terminal.Modules.*/   Identity, MarketRead, Workspace, PaperTrading, Alerts
├── tests/
│   ├── Terminal.UnitTests/         Saf iş kuralları
│   ├── Terminal.IntegrationTests/  Gerçek PostgreSQL, Kafka, Redis (Testcontainers)
│   ├── Terminal.LoadSmoke/         C# duman yük aracı
│   └── load/                       k6 yük senaryoları
├── infra/
│   ├── messaging/            Kafka ve Redis (Compose), boş port bulucu
│   ├── compose.yaml          Docker PostgreSQL ve isteğe bağlı tam uygulama
│   └── observability/        Collector, Prometheus, Jaeger, Grafana panoları
└── .github/workflows/ci.yml  Build, test, E2E ve güvenlik taramaları
```

## Başlarken

### Gereksinimler

- .NET SDK 10.0.301 veya üstü
- Node.js 24 ve pnpm 11 (`corepack enable` yeterli)
- Docker Desktop ya da Docker Engine ve Compose v2
- PostgreSQL 18: yerel kurulum ya da `infra/compose.yaml` içindeki Docker PostgreSQL

### 1. Ortam dosyası

Bütün portlar ve sırlar repo kökündeki tek bir `.env` dosyasındadır. Bu dosya git'e ve Docker imajlarına girmez.

```powershell
cp .env.example .env
```

`Database__ConnectionString` değerini kendi PostgreSQL'ine göre doldur. Varsayılan `Market__Mode=synthetic` ile hiçbir sağlayıcı anahtarı gerekmez.

### 2. Altyapı

```powershell
# Boş portları seçip .env'e yazar (Linux/macOS: bash infra/messaging/scripts/find-free-ports.sh)
powershell -ExecutionPolicy Bypass -File infra/messaging/scripts/find-free-ports.ps1

# Kafka ve Redis
docker compose --env-file .env -f infra/messaging/compose.yaml up -d

# İsteğe bağlı: yerel PostgreSQL yerine Docker PostgreSQL
docker compose --env-file .env -f infra/compose.yaml up -d
```

### 3. Veritabanı

```powershell
dotnet tool restore
dotnet build
dotnet run --no-build --project src/Terminal.Api -- migrate   # bütün modüllerin şemaları
dotnet run --no-build --project src/Terminal.Api -- seed      # enstrüman kataloğu
```

İki komut da tekrar çalıştırılabilir; ikinci çalıştırma hiçbir şeyi değiştirmez.

### 4. Uygulamayı çalıştır

API, geliştirmede ASP.NET Core geliştirme sertifikasıyla HTTPS çalışır çünkü oturum çerezleri her zaman `Secure`'dur. Sertifika yoksa bir kez oluştur:

```powershell
dotnet dev-certs https --trust
```

Sonra üç ayrı terminalde:

```powershell
dotnet run --no-build --project src/Terminal.MarketWorker   # sentetik piyasa, http://localhost:5190
dotnet run --no-build --project src/Terminal.Api            # API, https://localhost:5081
pnpm --dir apps/web install
pnpm --dir apps/web dev                                     # http://localhost:5173
```

Tarayıcıda **http://localhost:5173** adresini aç ve bir hesap oluştur. Vite, `/api` ve `/hubs` isteklerini API'ye yönlendirir; tarayıcı tek bir adres görür.

> API ile worker'ı aynı anda `dotnet run` (derlemeli) ile başlatma: ikisi ortak projeleri aynı anda derlemeye çalışır ve dosya kilidi hatası alırsın. Önce bir kez `dotnet build`, sonra `--no-build`.

### Her şeyi Docker'da çalıştırmak

```powershell
docker compose --env-file .env -f infra/compose.yaml --profile app up -d --build
docker compose --env-file .env -f infra/compose.yaml --profile app run --rm api migrate
docker compose --env-file .env -f infra/compose.yaml --profile app run --rm api seed
```

Uygulama **http://localhost:18080** adresinde açılır. Docker'daki uygulama kendi PostgreSQL'ini kullanır; yerelde açtığın hesaplar orada yoktur. Container yeniden oluşturulduğunda oturumlar düşer.

Docker'daki uygulamayı ve yerel `dotnet run`'ı **aynı anda çalıştırma.** İkisi aynı Kafka'yı paylaşır ama farklı veritabanlarına bağlıdır; iki sentetik piyasa birbirinin hisselerini tanımaz. Yerele geçmeden önce:

```powershell
docker compose --env-file .env -f infra/compose.yaml --profile app stop api market-worker web
```

## Canlı piyasa verisi

Canlı mod yalnızca `.env` üzerinden açılır. Anahtarlar koda, `appsettings*.json` dosyalarına ya da loglara girmez.

```dotenv
Market__Mode=live
Market__Bist__Provider=apinoktam      # ya da synthetic
Market__Us__Provider=alpaca           # ya da synthetic
Apinoktam__AutoPolling=false          # true: worker BIST'i kendi aralığıyla yeniler (bütçe harcar)
Apinoktam__ApiKey=
Alpaca__KeyId=
Alpaca__SecretKey=
```

- Sağlayıcı anahtarlarını yalnızca worker okur; API süreci bunları hiç yüklemez.
- Her sağlayıcıya yapılan her HTTP isteği, toplam 500 isteklik bütçeden düşer ve bu sayaç kendiliğinden sıfırlanmaz. Alpaca'nın canlı IEX akışı bütçeden düşmez.
- BIST verisi yalnızca yöneticinin "Şimdi yenile" komutuyla, ABD geçmişi yalnızca grafikteki "Eksik geçmişi yükle" ile çekilir.

## Yönetim komutları

```powershell
dotnet run --project src/Terminal.Api -- migrate
dotnet run --project src/Terminal.Api -- seed
dotnet run --project src/Terminal.Api -- reconcile                                  # sanal hesap mutabakatı, salt okunur; uyuşmazlıkta çıkış kodu 2
dotnet run --project src/Terminal.Api -- grant-admin --email kisi@ornek.com         # yönetici rolü, sonraki girişte geçerli
dotnet run --project src/Terminal.Api -- budget set --provider alpaca --limit 600   # sağlayıcı bütçesini değiştirmenin tek yolu
dotnet run --project src/Terminal.Api -- provider reset --provider apinoktam        # engellenmiş sağlayıcı durumunu temizler
```

Yeni bir migration için (örnek: Identity modülü):

```powershell
dotnet ef migrations add <Ad> --project src/Terminal.Modules.Identity --startup-project src/Terminal.Api --context IdentityDb --output-dir Migrations
```

Diğer bağlamlar: `MarketReadDb`, `WorkspaceDb`, `PaperDb`, `AlertsDb`.

## Testler

```powershell
dotnet test                                   # birim ve entegrasyon testleri (Docker gerekir)
dotnet test --project tests/Terminal.UnitTests  # yalnızca birim testleri

pnpm --dir apps/web lint
pnpm --dir apps/web test                      # Vitest
pnpm --dir apps/web build
pnpm --dir apps/web scan:bundle               # derlenmiş pakette sağlayıcı anahtarı ya da başlık adı olmadığını doğrular

pnpm --dir apps/web exec playwright install chromium   # bir kez
pnpm --dir apps/web e2e                       # worker, API ve Vite'ı kendisi başlatır
```

- Entegrasyon testleri Testcontainers ile gerçek PostgreSQL, Kafka ve Redis kurar. Kesinti testleri bu servisleri test sırasında duraklatıp yeniden başlatır.
- Hiçbir test dış sağlayıcıya istek atmaz; adaptör testleri sahte HTTP yanıtları ve kayıtlı örnek veriyle çalışır.
- E2E, 5081 ve 5173'te açık bir geliştirme oturumu varsa onu kullanır. Yan yana ikinci bir yığın için: `E2E_API_URL=https://localhost:5181 E2E_WEB_PORT=5174 E2E_WORKER_URL=http://localhost:5190 pnpm --dir apps/web e2e`.

### Yük testleri

k6 senaryoları `tests/load` altındadır ve yalnızca sentetik modda çalışır. API, giriş hız sınırı yükseltilerek başlatılmalıdır (`RateLimiting__Auth__PermitsPerMinute=10000`) çünkü bütün sanal kullanıcılar tek IP'den gelir. Sanal kullanıcıların parolası `.env` içindeki `LOAD_PASSWORD` değeridir.

```powershell
$env:LOAD_PASSWORD = (Select-String '^LOAD_PASSWORD=' .env).Line.Split('=', 2)[1]
docker run --rm -e LOAD_PASSWORD -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/fanout.js            # çok sayıda canlı bağlantı
docker run --rm -e LOAD_PASSWORD -e ORDERS=1 -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/fanout.js # bağlantılar ve emir yükü
docker run --rm -e LOAD_PASSWORD -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/bars-burst.js         # aynı anda grafik açılışı
docker run --rm -e LOAD_PASSWORD -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/reconnect-storm.js    # toplu yeniden bağlanma
```

Boyutlar `CONNECTIONS`, `USERS`, `SYMBOLS`, `RAMP_S`, `HOLD_S` ortam değişkenleriyle küçültülebilir.

### Sürekli entegrasyon

`.github/workflows/ci.yml` her push ve pull request'te dört iş çalıştırır:

- **backend:** derleme (uyarılar hata sayılır), birim ve entegrasyon testleri
- **frontend:** lint, tip kontrolü, Vitest, derleme
- **e2e:** Docker'da altyapı ile Playwright; sonunda dış sağlayıcıya hiç istek atılmadığı doğrulanır
- **security:** gitleaks, bağımlılık açığı taraması, paket anahtar taraması, aracı kurum adresi taraması

CI'da sağlayıcı anahtarı tanımlı değildir ve sentetik mod zorunludur. Yük testleri yalnızca elle tetiklenir.

## Gözlemlenebilirlik

```powershell
docker compose --env-file .env -f infra/observability/compose.yaml up -d
```

`.env` içinde `Telemetry__OtlpEndpoint=http://127.0.0.1:14317` tanımlıysa API ve worker iz (trace) ve metrik gönderir; boşsa telemetri kapalıdır.

- **Grafana** (http://localhost:13000): beş hazır pano: Piyasa akışı, Emir ve hesap, Altyapı, Sağlayıcılar, SignalR.
- **Jaeger** (http://localhost:16686): bir emrin uçtan uca izi; HTTP isteği, PostgreSQL sorguları, Kafka'ya yayın ve SignalR ile hesaba gönderim tek iz içinde görünür.
- **Prometheus** (http://localhost:19090): fiyat gecikmesi, emir kabul süresi, Kafka tüketici gecikmesi, outbox yaşı, SignalR bağlantıları.

Kafka ve Redis'i tarayıcıdan izlemek için `--profile tools` ile Kafka UI (http://localhost:18081) ve RedisInsight (http://localhost:15540) açılır:

```powershell
docker compose --env-file .env -f infra/messaging/compose.yaml --profile tools up -d
```

## Portlar

| Servis | Varsayılan adres |
|---|---|
| Web (Vite) | http://localhost:5173 |
| API | https://localhost:5081 |
| Worker sağlık | http://localhost:5190/health/ready |
| Docker'daki tam uygulama | http://localhost:18080 |
| Kafka / Redis / Docker PostgreSQL | 127.0.0.1:29092 / 16379 / 15432 |
| Grafana / Prometheus / Jaeger | 13000 / 19090 / 16686 |
| Kafka UI / RedisInsight | 18081 / 15540 |

Altyapı portları yalnızca 127.0.0.1'e açılır. Port script'i farklı bir port seçtiyse gerçek değerler `.env` içindedir.

Sağlık uçları: `GET /health/live` süreç ayakta mı; `GET /health/ready` PostgreSQL, Redis ve Kafka erişilebilir mi (worker için ayrıca son 30 saniyede fiyat üretilmiş mi). Sağlık uçları dış sağlayıcıyı asla çağırmaz.

## Güvenlik

- Sırlar yalnızca ortam değişkenlerinden ya da git'e girmeyen `.env`'den okunur. `.env.example` yalnızca boş değerler içerir.
- Loglarda `Authorization`, `Cookie`, `x-api-key`, `APCA-API-KEY-ID` ve `APCA-API-SECRET-KEY` başlıkları maskelenir; bunun testi vardır.
- Dışarıya giden HTTP istekleri yalnızca izin listesindeki piyasa verisi adreslerine gidebilir: `data.alpaca.markets`, `stream.data.alpaca.markets`, `api.apinoktam.erenozdemir.com.tr`.
- Tarayıcı paketi her derlemeden sonra anahtar kalıplarına karşı taranır.

## Sorun giderme

| Belirti | Sebep ve çözüm |
|---|---|
| `Port 5173 is already in use` | Önceki bir Vite hâlâ açık. Onu kapat ya da açık olanı kullan. |
| `The process cannot access the file ... because it is being used by another process` | İki `dotnet run` aynı anda derlemeye çalışıyor ya da çalışan bir uygulama DLL'leri tutuyor. Önce `dotnet build`, sonra `--no-build`. |
| Worker logunda çok sayıda `unknown instrument` | Başka bir veritabanına bağlı ikinci bir worker (çoğunlukla Docker'daki uygulama) aynı Kafka'ya yazıyor. Birini durdur. |
| `1/1 brokers are down`, `new leader not found in cache` | Kafka'ya ulaşılamıyor. Kafka container'ının ayakta olduğunu kontrol et; Docker'a ayrılan işlemci ya da bellek yetersizse Kafka bir süre yanıt veremeyebilir. Worker, Kafka dönünce kendiliğinden bağlanır. |

## Bilinen sınırlar

- Yük testlerinde hedeflenen 2.000 eşzamanlı canlı bağlantı sürdürülemedi; senaryolar 1.000 bağlantıyla koşuldu. Yoğun fiyat yayını emir kabul süresini uzatıyor ve aynı anda çok sayıda grafik açılışında bazı istekler kayboluyor.
- apinoktam yanıtlarına ilişkin bazı varsayımlar (kredi bittiğinde dönen durum kodu, sembol biçimi) gerçek bir yanıtla henüz doğrulanmadı.
