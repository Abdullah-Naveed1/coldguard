# ColdGuard

**Cold storage management with weather alerts** — DI-322 Web Technologies, Project 2 (Group 1).

A company runs cold rooms in several cities. Each room holds stock that must stay within a
temperature and humidity range, and the weather outside affects what happens inside. ColdGuard
tracks the rooms and their contents, fetches weather for every location on a schedule, and — when
incoming weather threatens a room — raises **Warning / Critical** alerts and publishes them over
the API for other systems to consume.

---

## Live Demo

Hosted on **Render** (Docker) with **Neon** (PostgreSQL):

| Endpoint | Link |
|---|---|
| **Demo Frontend (Optional UI)** | https://coldguard-4c85.onrender.com/ |
| **Swagger / OpenAPI** | https://coldguard-4c85.onrender.com/swagger |
| **Health Check** | https://coldguard-4c85.onrender.com/health |

> **Note:** On Render's free tier, the service sleeps after 15 minutes of inactivity. If it's asleep, the first request takes ~50 seconds to wake up.

---

## 1. Assembly status

The group assembled this repository member by member, with each member's parts committed
separately and shared cross-cutting, build, run, and documentation files merged collaboratively.
**All project files are now merged on `main`.**

| Area | Owner | Status |
|---|---|:---:|
| Database schema, migrations, seed data, ER diagram | Malaika Usman | merged |
| Login, users, JWT, roles & access scope | Malaika Usman | merged |
| Alert endpoints & alert service | Hafiz Muhammad Abdullah | merged |
| Weather ingestion, scheduler, resilience, component diagram & weather repository | Athar Mehmood | merged |
| Alert rule engine, evaluation service, unit tests & lifecycle diagram | Abdullah Naveed | merged |
| Repositories (Dapper), DbSession, master data, stock & layer diagram | Sadia Nadeem | merged |
| Admin/operations endpoints, DatabaseHealthCheck | Athar Mehmood | merged |
| Webhook endpoints, dispatcher, services, error handling (RFC 7807), repositories for alerts & webhooks | Hafiz Muhammad Abdullah | merged |
| Infrastructure services (`SystemClock`, `IdentityPasswordHasher`, `JwtTokenService`, `HttpWebhookSender`) | Malaika Usman & Hafiz Muhammad Abdullah | merged |
| Domain entities & enums, DTOs & contracts, mappings, Program.cs, DI wiring, configuration | all | merged |
| Solution/build files, Docker files, specification & contribution documents | all | merged |
| Optional demo frontend (`src/ColdGuard.Api/wwwroot/`) | all | merged |

## 2. What the system does

* **Master data** — locations, storage rooms, room requirements (append-only, with effective
  dates), and products with the storage conditions each product itself demands.
* **Stock ledger** — stock in/out is recorded as an append-only ledger; the contents of a room at
  any moment are *derived* from movements, never edited. Capacity, balance and
  product-compatibility checks reject bad bookings.
* **Weather ingestion** — a scheduled job fetches current conditions and hourly forecasts for
  every location (batched, one HTTP call per ≤ 50 locations) and stores every reading, including
  every forecast revision.
* **Rule evaluation** — a room's effective range is the intersection of its requirement with
  every stocked product's range, widened by the room's engineering buffers into *withstand
  limits*. Rules compare outside weather against those limits and raise alerts with severities.
  Alert-storm control keeps a four-day heatwave to one alert per room (plus reminders only while
  unacknowledged), and a forecast that proves wrong resolves itself.
* **Alert API** — list and filter alerts (room, location, severity, state, date), acknowledge,
  resolve, a full audit trail (which reading fired, which limits applied), a cursor-based event
  feed, and signed webhooks for push delivery.
* **Security** — JWT bearer tokens with roles (Administrator, RegionalManager, RoomOperator,
  Integration) enforced at the endpoint level *and* row level: an operator only ever sees their
  own rooms.

## 3. Architecture

One deployable API process hosts the HTTP endpoints and two background workers; one PostgreSQL
database. The scheduler is protected by a PostgreSQL advisory lock, so several API instances
never double-fetch or double-evaluate.

**Diagrams** (in [`docs/diagrams/`](docs/diagrams), with editable Graphviz `.dot` sources):

| Diagram | File |
|---|---|
| Component view (runtime) | [`component.png`](docs/diagrams/component.png) |
| Entity relationship diagram | [`erd.png`](docs/diagrams/erd.png) |
| Layer view (projects & dependencies) | [`layers.png`](docs/diagrams/layers.png) |
| Alert lifecycle state machine | [`alert-lifecycle.png`](docs/diagrams/alert-lifecycle.png) |

**Layering** — dependencies point inwards; the Application layer never touches SQL or HTTP:

| Project | Contains | Depends on |
|---|---|---|
| `ColdGuard.Domain` | entities, enums, and the **pure rule functions** (`StorageEnvelope`, `RuleEvaluator`, `AlertLifecycle`) | nothing |
| `ColdGuard.Application` | use-case services, DTOs, `AccessScope`, and interfaces for everything external | Domain |
| `ColdGuard.Infrastructure` | Dapper repositories, SQL migrations, Open-Meteo client + simulator, resilience handler, JWT, password hashing, webhook sender | Application (implements its interfaces) |
| `ColdGuard.Api` | controllers, auth policies, error handling, background workers, Swagger, `Program.cs` | Application, Infrastructure |
| `tests/ColdGuard.Tests` | xUnit tests of the domain rules | Domain, Application |

## 4. Data model

The minimum entities required by the brief, plus a few the design needed:

`regions`, `users` (role as a constrained column), `locations`, `location_fetch_status`,
`storage_rooms` (with engineering buffers), `room_requirements` (append-only), `products`,
`stock_movements` (append-only ledger), `weather_readings` (observation vs forecast, `valid_at`
vs `fetched_at`), `alert_rules`, `alerts` (with a frozen evaluation snapshot), `alert_events`
(append-only outbox for the feed and webhooks), `alert_acknowledgements`,
`webhook_subscriptions`, `webhook_deliveries`, `schema_migrations`.

Design highlights, enforced by the database as well as the code:

* Stock is **never stored**, only derived — history and "contents at any past moment" for free.
* At most one unresolved alert per room per condition (partial unique index) — the storm guard.
* Every timestamp is `TIMESTAMPTZ` (an absolute instant, stored UTC); local time is display-only.
* An alert keeps the id of the exact weather reading that triggered it, forever — the inspector's
  question is answerable three months later.

## 5. Technology choices

| Choice | Why |
|---|---|
| .NET 8 (ASP.NET Core) | mandatory; LTS, `RollForward=Major` runs on newer runtimes |
| Dapper | mandatory; hand-written SQL, every query visible and tunable |
| PostgreSQL 16 | `TIMESTAMPTZ`, partial unique indexes, JSONB snapshots, advisory locks — free |
| Scheduler = `BackgroundService` + advisory lock | one recurring job needs a lock, not Quartz's tables |
| `IHttpClientFactory` + a hand-written resilience handler | per-attempt timeout, retries with backoff + jitter, `Retry-After`, circuit breaker — visible in one short file |
| Open-Meteo | no key, current + hourly forecast in one call, many coordinates per request, times as GMT Unix seconds (no zone parsing); behind an interface so it can be swapped |
| JWT (HS256) + PBKDF2 | stateless auth; framework password hashing, not home-made |
| Swashbuckle | live API documentation served by the app at `/swagger` |
| xUnit | standard .NET test framework |

## 6. Getting started

**Prerequisites:** .NET SDK 8.0+ · PostgreSQL 13+ (16 recommended) or Docker Desktop.

### 6.1 Create the database

With Docker (easiest):

```bash
git clone https://github.com/Abdullah-Naveed1/coldguard.git
cd coldguard
docker compose up -d db     # PostgreSQL 16 on localhost:5432, db/user/pass: coldguard
```

Or without Docker, as the `postgres` superuser:

```sql
CREATE ROLE coldguard LOGIN PASSWORD 'choose-a-password';
CREATE DATABASE coldguard OWNER coldguard;
```

You do not create any tables: on start-up the API applies the embedded SQL migrations in
`src/ColdGuard.Infrastructure/Data/Migrations/` and records them in `schema_migrations`.

### 6.2 Configure secrets (never committed)

The repository contains no passwords or keys. Use .NET user-secrets:

```bash
cd src/ColdGuard.Api
dotnet user-secrets set "ConnectionStrings:ColdGuard" "Host=localhost;Port=5432;Database=coldguard;Username=coldguard;Password=coldguard_dev"
dotnet user-secrets set "Jwt:SigningKey"    "<any random text of at least 32 characters>"
dotnet user-secrets set "Seed:AdminPassword" "<admin password, 10+ characters>"
```

### 6.3 Run

```bash
dotnet run    # from src/ColdGuard.Api
```

Open <http://localhost:5080> for the **optional demo UI** (static HTML/CSS/JS served from `src/ColdGuard.Api/wwwroot/`) or <http://localhost:5080/swagger> for the live OpenAPI documentation. Sign in via the UI or `POST /api/auth/login` (in Swagger, click **Authorize**). In Development a weather **simulator** is enabled (offline, demo-controllable); set `Weather:Provider=OpenMeteo` to use the real provider.

### 6.4 Tests

```bash
dotnet test
```

31 unit tests cover the rule engine: effective storage ranges, withstand limits, rule firing,
forecast horizons, stale data, hysteresis, alert-storm control over a 96-hour heatwave,
escalation, forecast confirmation / withdrawal / non-realisation, reopen vs new alert, and
time-zone conversion.

## 7. Documents

| Document | What it is |
|---|---|
| `docs/SPECIFICATION.md` | scope, assumptions, data model, alerting rules, answers to every question in the brief, risks |
| `CONTRIBUTIONS.md` | one-page statement of which member built which part |
| `/swagger` | live API documentation, generated from the code |
| `docs/diagrams/` | component, ERD, layer and alert-lifecycle diagrams (PNG + SVG + `.dot` sources) |

## 8. License

Released under the MIT License — see [`LICENSE`](LICENSE).

Weather data © [Open-Meteo.com](https://open-meteo.com/) (CC BY 4.0) when the real provider is
enabled; the free Open-Meteo API is for non-commercial use.
