# Seanscope

A web-based market terminal for following BIST and US stocks in one workspace and placing **paper** orders from the chart.

Panels are dragged into place, charts stream live, and orders fill in a simulation engine. Market data can be generated synthetically or taken from real providers (apinoktam for BIST, Alpaca for the US).

> **There are no real orders.** Trading, balances and positions are entirely the application's own simulation. The application may only send requests to market data providers; brokerage order and account hosts are blocked in code ([`OutboundAllowlist`](src/Terminal.Hosting/OutboundAllowlist.cs)).

## Features

**Workspace**
- Drag-and-drop panels (Dockview). Up to 10 workspaces per user, each with at most 20 panels.
- Nine panel types: Watchlist, Chart, Order form, Instrument details, Orders, Positions, Balance, Fills, Alerts.
- Link groups: panels in the same group share the selected symbol.
- Panels can be moved into a separate browser window. Narrow screens get a simplified layout.
- Dark and light themes.

**Chart**
- Five chart types: candles, hollow candles, OHLC bars, line, area.
- 1-minute, 5-minute, 15-minute, 1-hour and 1-day intervals. The last candle updates live.
- Open, high, low, close, change and volume for the candle under the cursor.
- Ranges without data are left empty and marked. When the connection drops and comes back, the chart fills in the missing candles itself.
- Right-click to set an alert at that price; active alerts appear as lines on the chart.

**Paper trading**
- Market and limit orders; day or good-till-cancelled (GTC) time in force.
- Partial fills, commission, and balance reservation for limit orders.
- Every account opens with 1,000,000 TRY and 50,000 USD.
- If the same order is sent twice, the second request returns the existing order (idempotency key). A separate command reconciles accounts.

**Alerts**
- Price threshold alerts: one-shot, or automatic with a cooldown. A notification arrives the moment one triggers.

**Market data**
- **Synthetic mode (default):** a realistic price feed for 28 BIST and 22 US stocks. It generates 30 days of history on first start and never sends a request outside.
- **Live mode:** apinoktam for BIST, Alpaca for the US (IEX live stream and historical bars). Each provider has a budget of 500 HTTP requests in total, which never resets.

## Architecture

```mermaid
flowchart LR
    subgraph worker["Terminal.MarketWorker"]
        feed["Synthetic market<br/>or provider adapter"]
        bars["bar-builder"]
        quotes["quote-cache"]
    end

    subgraph api["Terminal.Api (modular monolith)"]
        market["MarketRead<br/>fan-out (live role)"]
        paper["PaperTrading<br/>fill engine, outbox"]
        alerts["Alerts<br/>alert engine"]
    end

    kafka[("Kafka")]
    redis[("Redis")]
    pg[("PostgreSQL")]
    web["React SPA"]

    feed -- "market.trades.v1<br/>market.quotes.v1<br/>market.quotes.live.v1 (conflated)" --> kafka
    kafka --> bars
    kafka --> quotes
    bars -- "market.bars.v1" --> kafka
    bars --> pg
    bars --> redis
    quotes --> redis
    kafka -- "market.quotes.live.v1<br/>market.bars.v1" --> market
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

- **Terminal.MarketWorker** generates the price feed or pulls it from a provider and writes it to Kafka. `bar-builder` builds one-minute candles from trades; it writes closed candles to PostgreSQL and the open candle to Redis, and publishes to `market.bars.v1`. Higher intervals (5m, 15m, 1h, 1d) are derived in PostgreSQL. `quote-cache` keeps the latest prices in Redis. The worker also conflates quotes: every 250 ms it publishes only the newest quote of each instrument that changed to `market.quotes.live.v1`, which is the only quote topic the API's live fan-out reads.
- **Terminal.Api** is a modular monolith: Identity, MarketRead, Workspace, PaperTrading, Alerts. Each module has its own `DbContext` and its own PostgreSQL schema (`identity`, `market`, `workspace`, `paper`, `alerts`). Modules never touch each other's tables; they talk through `Terminal.Contracts`.
- **API roles:** one binary, three roles set with `Api:Roles` (comma-separated, default `http,live,background`). `http` serves REST, CSRF and client telemetry; `live` serves the `/hubs/*` SignalR hubs and the Kafka fan-outs that feed them; `background` runs the fill and alert engines, outbox relays and periodic jobs. An unknown role name stops the API at start.
- **Redis** holds recovery state as well as cache (the open candle, provider cursors), so it runs with `maxmemory 512mb`, `maxmemory-policy noeviction` and AOF (`appendfsync everysec`) on the `market-terminal-redis-data` volume. When it is full it refuses writes instead of silently evicting keys: the bar builder treats that as a transient error and holds its Kafka commit back until memory frees. Grafana's infrastructure dashboard shows Redis memory use against the limit.
- **Delivery guarantees:** order and alert events are published through an outbox, and consumers drop duplicates with an inbox. Messages that cannot be processed go to `dlq.v1`. If Redis, Kafka or PostgreSQL is unreachable, the API returns `503` with `Retry-After`.
- **The browser** fetches server data with TanStack Query and listens to live prices over SignalR (MessagePack). Price updates are not written to React state; they go straight to the chart series and row subscriptions, and screen updates are batched with `requestAnimationFrame`.

## Tech stack

| Layer | Used |
|---|---|
| Backend | .NET 10, ASP.NET Core, EF Core 10 (Npgsql), SignalR (MessagePack), NodaTime |
| Messaging and cache | Apache Kafka 4.4 (KRaft, Confluent.Kafka), Redis 8.12 (StackExchange.Redis) |
| Database | PostgreSQL 18.4 |
| Frontend | React 19, TypeScript 6, Vite 8, TanStack Query and Virtual, Zustand, zod, Dockview, Lightweight Charts 5 |
| Observability | OpenTelemetry, Prometheus, Jaeger, Grafana |
| Testing | xUnit v3, Shouldly, Testcontainers, Vitest, Playwright, k6 |

Package versions are pinned: `Directory.Packages.props` and `packages.lock.json` for NuGet, `apps/web/pnpm-lock.yaml` for the web app. Docker images use pinned tags.

## Project structure

```text
.
├── apps/web/                 React app (Vite), Playwright tests (e2e/)
├── src/
│   ├── Terminal.Api/         HTTP API, SignalR hubs, admin commands
│   ├── Terminal.MarketWorker/ Synthetic market, provider adapters, candle builder
│   ├── Terminal.Contracts/   Contracts and events shared between modules
│   ├── Terminal.Hosting/     Shared infrastructure: Kafka, Redis, PostgreSQL, telemetry, health
│   └── Terminal.Modules.*/   Identity, MarketRead, Workspace, PaperTrading, Alerts
├── tests/
│   ├── Terminal.UnitTests/         Pure business rules
│   ├── Terminal.IntegrationTests/  Real PostgreSQL, Kafka, Redis (Testcontainers)
│   ├── Terminal.LoadSmoke/         C# smoke load tool
│   └── load/                       k6 load scenarios
├── infra/
│   ├── messaging/            Kafka and Redis (Compose), free port finder
│   ├── compose.yaml          Docker PostgreSQL and the optional full app
    └── observability/        Collector, Prometheus, Jaeger, Grafana dashboards
```

## Getting started

### Requirements

- .NET SDK 10.0.301 or later
- Node.js 24 and pnpm 11 (`corepack enable` is enough)
- Docker Desktop, or Docker Engine with Compose v2
- PostgreSQL 18: a local install or the Docker PostgreSQL in `infra/compose.yaml`

### 1. Environment file

All ports and secrets live in a single `.env` file at the repository root. This file never goes into git or Docker images.

```powershell
cp .env.example .env
```

Fill in `Database__ConnectionString` for your PostgreSQL. With the default `Market__Mode=synthetic`, no provider key is needed.

### 2. Infrastructure

```powershell
# Picks free ports and writes them to .env (Linux/macOS: bash infra/messaging/scripts/find-free-ports.sh)
powershell -ExecutionPolicy Bypass -File infra/messaging/scripts/find-free-ports.ps1

# Kafka and Redis
docker compose --env-file .env -f infra/messaging/compose.yaml up -d

# Optional: Docker PostgreSQL instead of a local one
docker compose --env-file .env -f infra/compose.yaml up -d
```

### 3. Database

```powershell
dotnet tool restore
dotnet build
dotnet run --no-build --project src/Terminal.Api -- migrate   # schemas for every module
dotnet run --no-build --project src/Terminal.Api -- seed      # instrument catalog
```

Both commands can be run again; a second run changes nothing. In Development the API also applies pending migrations when it starts, so after pulling a new migration a restart is enough.

### 4. Run the app

In development the API runs over HTTPS with the ASP.NET Core development certificate, because session cookies are always `Secure`. If you have no certificate, create one once:

```powershell
dotnet dev-certs https --trust
```

Then, in three separate terminals:

```powershell
dotnet run --no-build --project src/Terminal.MarketWorker   # synthetic market, http://localhost:5190
dotnet run --no-build --project src/Terminal.Api            # API, https://localhost:5081
pnpm --dir apps/web install
pnpm --dir apps/web dev                                     # http://localhost:5173
```

Open **http://localhost:5173** in the browser and create an account. Vite forwards `/api` and `/hubs` requests to the API, so the browser sees a single origin. To try the roles split locally, run a second API with `Api__Roles=live` on another port and start Vite with `VITE_HUBS_TARGET` set to its address; `/hubs` then goes there.

> Don't start the API and the worker with `dotnet run` (with a build) at the same time: both try to build the shared projects at once and you get a file lock error. Run `dotnet build` once first, then use `--no-build`.

### Running everything in Docker

```powershell
docker compose --env-file .env -f infra/compose.yaml --profile app up -d --build
docker compose --env-file .env -f infra/compose.yaml --profile app run --rm api migrate
docker compose --env-file .env -f infra/compose.yaml --profile app run --rm api seed
```

The app opens at **http://localhost:18080**. The app in Docker uses its own PostgreSQL, so accounts you created locally don't exist there.

The API runs as two containers from one image: `api` (`Api__Roles: http,background`) and `api-live` (`Api__Roles: live`). nginx in the `web` container sends `/api/` to `api` and `/hubs/` to `api-live`, so live price traffic and order intake don't share a process. Data Protection keys live in PostgreSQL (`identity.data_protection_keys`), so a session cookie or CSRF token issued by one container is accepted by the other and survives a restart.

**Don't run the app in Docker and a local `dotnet run` at the same time.** They share the same Kafka but connect to different databases, so the two synthetic markets don't recognize each other's stocks. Before switching to local:

```powershell
docker compose --env-file .env -f infra/compose.yaml --profile app stop api api-live market-worker web
```

## Live market data

Live mode is turned on only through `.env`. Keys never go into code, `appsettings*.json` files or logs.

```dotenv
Market__Mode=live
Market__Bist__Provider=apinoktam      # or synthetic
Market__Us__Provider=alpaca           # or synthetic
Apinoktam__AutoPolling=false          # true: the worker refreshes BIST on its own schedule (spends budget)
Apinoktam__ApiKey=
Alpaca__KeyId=
Alpaca__SecretKey=
```

- Only the worker reads provider keys; the API process never loads them.
- Every HTTP request to a provider counts against a total budget of 500 requests, and this counter never resets by itself. Alpaca's live IEX stream does not count against the budget.
- BIST data is fetched only through an admin's "Şimdi yenile" (Refresh now) command, and US history only through "Eksik geçmişi yükle" (Load missing history) on the chart.
- "Load missing history" requests are capped per 24 hours, per account and for all accounts together (`UserBackfill:*` below). A request counts at its estimate from the moment it is accepted, and at what it really spent once the worker has run it; the estimate is also the run's page cap.

## Admin commands

```powershell
dotnet run --project src/Terminal.Api -- migrate
dotnet run --project src/Terminal.Api -- seed
dotnet run --project src/Terminal.Api -- reconcile                                  # paper account reconciliation, read-only; exit code 2 on a mismatch
dotnet run --project src/Terminal.Api -- grant-admin --email person@example.com     # admin role, effective from the next sign-in
dotnet run --project src/Terminal.Api -- budget set --provider alpaca --limit 600   # the only way to change a provider budget
dotnet run --project src/Terminal.Api -- provider reset --provider apinoktam        # clears a blocked provider state
```

For a new migration (example: the Identity module):

```powershell
dotnet ef migrations add <Name> --project src/Terminal.Modules.Identity --startup-project src/Terminal.Api --context IdentityDb --output-dir Migrations
```

Other contexts: `MarketReadDb`, `WorkspaceDb`, `PaperDb`, `AlertsDb`.

## Tests

```powershell
dotnet test                                   # unit and integration tests (requires Docker)
dotnet test --project tests/Terminal.UnitTests  # unit tests only

pnpm --dir apps/web lint
pnpm --dir apps/web test                      # Vitest
pnpm --dir apps/web build
pnpm --dir apps/web scan:bundle               # checks the built bundle contains no provider key or header name

pnpm --dir apps/web exec playwright install chromium   # once
pnpm --dir apps/web e2e                       # starts the worker, API and Vite itself
```

- Integration tests start real PostgreSQL, Kafka and Redis with Testcontainers. Outage tests pause and restart these services during the test.
- No test sends a request to an external provider; adapter tests run against fake HTTP responses and recorded sample data.
- E2E reuses a development session already running on 5081 and 5173. For a second stack side by side: `E2E_API_URL=https://localhost:5181 E2E_WEB_PORT=5174 E2E_WORKER_URL=http://localhost:5190 pnpm --dir apps/web e2e`.

### Load tests

The k6 scenarios live under `tests/load` and run in synthetic mode only. Start the API with a raised sign-in rate limit (`RateLimiting__Auth__PermitsPerMinute=10000`), because all virtual users come from a single IP. The virtual users' password is the `LOAD_PASSWORD` value in `.env`.

```powershell
$env:LOAD_PASSWORD = (Select-String '^LOAD_PASSWORD=' .env).Line.Split('=', 2)[1]
docker run --rm -e LOAD_PASSWORD -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/fanout.js            # many live connections
docker run --rm -e LOAD_PASSWORD -e ORDERS=1 -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/fanout.js # connections plus order load
docker run --rm -e LOAD_PASSWORD -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/bars-burst.js         # many charts opening at once
docker run --rm -e LOAD_PASSWORD -v "${PWD}/tests/load:/scripts:ro" grafana/k6:2.3.0 run /scripts/reconnect-storm.js    # mass reconnect
```

Sizes can be scaled down with the `CONNECTIONS`, `USERS`, `SYMBOLS`, `RAMP_S` and `HOLD_S` environment variables. `bars-burst.js` sends `Accept-Encoding: br, gzip` like a browser, so it measures compressed bar pages.

## Settings

Set in `appsettings.json` or as environment variables (`Section__Key`). Invalid values stop the process at start.

| Setting | Default | Meaning |
|---|---|---|
| `Api:Roles` | `http,live,background` | Which parts this API process runs (see Architecture). |
| `MarketHub:MaxConnectionsPerUser` | `8` | Open `/hubs/market` connections one user may hold per API instance. A tab holds one; popouts share their tab's. The next one is closed with `connection_limit_reached`, and the web app shows a warning instead of retrying. |
| `MarketHub:CallBurst` / `MarketHub:CallsPerSecond` | `300` / `50` | Per-connection budget for `Subscribe`/`Unsubscribe`. A call over it gets `rate_limited`; the connection and its subscriptions stay. |
| `UserBackfill:PerUserPerDay` / `UserBackfill:AllUsersPerDay` | `20` / `100` | Provider requests "Load missing history" may spend in 24 hours, for one account and for all accounts together. Registration is open, so the second keeps many accounts from spending the whole budget. |
| `Bars:MinuteRetentionDays` | `90` | A daily job (background role) deletes 1m bars older than this, in small batches. 5m, 15m, 1h and 1d bars are kept. `0` keeps every 1m bar. |
| `VITE_HUBS_TARGET` (Vite dev only) | API address | Where the dev server proxies `/hubs`. |

## Observability

```powershell
docker compose --env-file .env -f infra/observability/compose.yaml up -d
```

If `Telemetry__OtlpEndpoint=http://127.0.0.1:14317` is set in `.env`, the API and the worker send traces and metrics; if it is empty, telemetry is off.

- **Grafana** (http://localhost:13000): five ready-made dashboards: market feed, orders and accounts, infrastructure, providers, SignalR.
- **Jaeger** (http://localhost:16686): an order's end-to-end trace; the HTTP request, PostgreSQL queries, the Kafka publish and the SignalR push to the account all appear in a single trace.
- **Prometheus** (http://localhost:19090): price latency, order accept duration, Kafka consumer lag, outbox age, SignalR connections.

To inspect Kafka and Redis in the browser, `--profile tools` starts Kafka UI (http://localhost:18081) and RedisInsight (http://localhost:15540):

```powershell
docker compose --env-file .env -f infra/messaging/compose.yaml --profile tools up -d
```

## Ports

| Service | Default address |
|---|---|
| Web (Vite) | http://localhost:5173 |
| API | https://localhost:5081 |
| Worker health | http://localhost:5190/health/ready |
| Full app in Docker | http://localhost:18080 (`api-live` has no host port; it is reached through `/hubs/`) |
| Kafka / Redis / Docker PostgreSQL | 127.0.0.1:29092 / 16379 / 15432 |
| Grafana / Prometheus / Jaeger | 13000 / 19090 / 16686 |
| Kafka UI / RedisInsight | 18081 / 15540 |

Infrastructure ports are bound to 127.0.0.1 only. If the port script picked a different port, the actual values are in `.env`.

Health endpoints: `GET /health/live` reports whether the process is up; `GET /health/ready` reports whether PostgreSQL, Redis and Kafka are reachable (and, for the worker, whether a price was produced in the last 30 seconds). Health endpoints never call an external provider.

## Security

- Secrets are read only from environment variables or from `.env`, which stays out of git. `.env.example` contains empty values only.
- The `Authorization`, `Cookie`, `x-api-key`, `APCA-API-KEY-ID` and `APCA-API-SECRET-KEY` headers are masked in logs, and a test covers this.
- Outbound HTTP requests may only go to the allowlisted market data hosts: `data.alpaca.markets`, `stream.data.alpaca.markets`, `api.apinoktam.erenozdemir.com.tr`.
- `pnpm --dir apps/web scan:bundle` scans the built browser bundle for key patterns.
- Five wrong passwords in a row lock an account for 15 minutes, on top of the per-IP sign-in rate limit. A locked account gets the same `401` (and the same timing) as a wrong password, so the response does not reveal the lock.
- One user can hold at most `MarketHub:MaxConnectionsPerUser` market hub connections per instance, and each connection's subscribe calls are rate limited.
- Only `/api/bars` responses are compressed (Brotli/gzip). Their body carries no secret, so compression over HTTPS gives a BREACH-style attack nothing to recover.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `Port 5173 is already in use` | An earlier Vite is still running. Close it or use the one that is open. |
| `The process cannot access the file ... because it is being used by another process` | Two `dotnet run` commands are building at the same time, or a running app holds the DLLs. Run `dotnet build` first, then use `--no-build`. |
| Many `unknown instrument` entries in the worker log | A second worker connected to another database (usually the app in Docker) is writing to the same Kafka. Stop one of them. |
| `1/1 brokers are down`, `new leader not found in cache` | Kafka is unreachable. Check that the Kafka container is up; if Docker has too little CPU or memory, Kafka may not respond for a while. The worker reconnects on its own once Kafka is back. |

## Known limitations

- `bars-burst` (500 users opening 4 charts each, 2,000 bar requests, local machine): before the bar page changes, p50 3.17 s, p95 8.52 s and 137 MB received; after compression and the settled-page cache, p50 108 ms, p95 278 ms and 23 MB received. Every bar request returned 200 in both runs. The two runs were back to back, so PostgreSQL's cache was warm for the second one. The settled-page cache does not help this scenario (it opens the newest page), so the gain is mostly compression.
- The other scenarios (`fanout.js`, `reconnect-storm.js`) and a baseline before these changes were not re-run, so the earlier observations stand unmeasured against the new layout: the target of 2,000 concurrent live connections was not sustained (runs used 1,000), and heavy price broadcasting lengthened order accept time.
- With the 1m retention job on, a 1m chart is empty before the retention window; switch to 5m or coarser for older ranges.
- The per-user hub connection limit is counted in memory per API instance, so with several `api-live` instances a user can hold the limit on each. (Lockout is stored with the account, so it applies everywhere.)
- Some assumptions about apinoktam responses (the status code returned when credits run out, the symbol format) have not yet been checked against a real response.
