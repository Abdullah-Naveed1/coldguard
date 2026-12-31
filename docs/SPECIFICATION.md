# ColdGuard - Specification

**DI-322 Web Technologies · Project 2: Storage management with weather alerts**
Version 1.0 · December 2026

---

## Contents

1. [Purpose and users](#1-purpose-and-users)
2. [Scope](#2-scope)
3. [Assumptions](#3-assumptions)
4. [Architecture](#4-architecture)
5. [Data model](#5-data-model)
6. [Alerting rules](#6-alerting-rules)
7. [Technology choices](#7-technology-choices)
8. [API overview](#8-api-overview)
9. [Answers to the problems in the brief](#9-answers-to-the-problems-in-the-brief)
10. [Additional problems identified](#10-additional-problems-identified)
11. [Risks](#11-risks)
12. [Design changes during the build](#12-design-changes-during-the-build)

---

## 1. Purpose and users

A company runs cold rooms in several cities. Each room must stay inside a temperature and humidity
range. Outside weather pushes on that range. ColdGuard:

1. keeps the master data: locations, rooms, the limits each room must hold, products;
2. keeps a stock ledger, so it knows what is in each room at any moment;
3. fetches weather (now and forecast) for every location on a schedule;
4. compares the weather with what each room can survive and raises alerts with a severity;
5. publishes those alerts over an API (polling feed and push webhooks) for other systems.

| Role | Who | Can do |
|---|---|---|
| **Administrator** | Head office IT / operations | Everything: users, regions, locations, products, alert rules, webhooks, run the scheduler now, simulator |
| **RegionalManager** | Manages one region (e.g. "North") | Rooms and requirements **in their region**; stock in their region; acknowledge **and resolve** alerts in their region; forecast-accuracy report |
| **RoomOperator** | Works in specific rooms | Sees **only assigned rooms**; records stock in/out there; acknowledges their alerts. Cannot resolve alerts, change requirements or create rooms |
| **Integration** | Another system (ERP, control room, SMS gateway) | **Read-only**: alerts, alert audit, event feed, locations, rules |

Roles restrict something real at two levels:
* **Endpoint level** - ASP.NET Core policies (`Admin`, `Manager`, `Staff`, `AlertReader`). An operator calling `POST /api/rooms` gets **403**.
* **Row level** - `AccessScope` in the application layer. A North manager cannot see or acknowledge a Karachi alert (403); an operator's alert list only contains their rooms.

## 2. Scope

### In scope

* Master data: regions, locations, storage rooms, room requirements (with history), products, users and roles, operator↔room assignment.
* Stock: append-only in/out ledger; stock on hand at any moment derived from it; capacity, balance and product-compatibility checks.
* Weather ingestion: scheduled job, configurable interval, batched calls, stored observations and forecast revisions, resilience to provider failure.
* Rule evaluation: thresholds per room derived from its requirement, its stock and its rating; Warning and Critical; storm control; forecast vs observation handling; data-staleness alert.
* Alert API: list and filter (room, location, severity, state, date), acknowledge, resolve, audit trail, cursor-based event feed, webhooks with HMAC signatures, forecast-accuracy report.
* Security: JWT bearer tokens, PBKDF2 password hashing, role policies, row-level scope, login rate limit.
* Operations: health endpoint, migrations on start-up, seed data, simulator for demos and outage drills.
* Documentation: Swagger served by the app, this specification, diagrams, README.

### Out of scope

| Not built | Why |
|---|---|
| **Sensors inside the rooms** | The brief is about outside weather. We model a room's ability to cope with outside air (§6). With sensors, actual room temperature would replace that model - see §11. |
| **A user interface** | The deliverable is an API. Swagger UI is used as the client. |
| **SMS / e-mail / push to phones** | We publish alerts to other systems (the brief's wording). An SMS gateway would subscribe to our webhook. |
| **Refresh tokens, password reset, MFA** | Short-lived JWT (60 min) is enough for the brief; listed as a risk. |
| **Multi-tenant (several companies)** | One company. |
| **Hard delete of master data** | Locations and products are deactivated (`is_active`), rooms are decommissioned, users are deactivated. Deleting them would break the stock history and the alert audit trail that refer to them. |
| **Editing or deleting stock movements** | By design: corrections are compensating movements (§5.3). |
| **Back-dated stock movements** | A movement is recorded when it happens. Back-dating would let a past balance go negative and rewrite history. |
| **Creating new rule *types* through the API** | Rule types (metric × direction × basis) are code. Thresholds, horizons, severities and on/off are data and can be tuned through the API. |
| **Unit conversion between products** | Capacity is checked in m³: each product declares the volume of one unit. |

## 3. Assumptions

Each assumption is something the brief did not say. We wrote them down so they can be challenged.

| # | Assumption | Consequence |
|---|---|---|
| A1 | We have **no thermometer inside the rooms**; only outside weather. | A room's risk is modelled from outside weather and the room's engineering rating (buffers, §6.1). |
| A2 | Each room's refrigeration plant has a **rating**: how far beyond the room's own limits the outside air may go before the plant cannot hold the room. Facilities staff provide it. | `heat_buffer_c`, `cold_buffer_c`, `humidity_buffer_pct` per room. |
| A3 | Products stored together must **all** be satisfied. | The room's *effective* range is the intersection of its requirement and every stocked product's range (§6.1). This is how "a room already near its upper limit" is detected. |
| A4 | "Location / City" weather is representative for all rooms in it. | One weather fetch per location, shared by its rooms. |
| A5 | Time is stored as absolute instants (UTC). Local time is for display only. | §9.4. |
| A6 | Consumers of alerts are other software systems, possibly offline for a while. | Pull feed with a cursor that never loses events, plus optional push (§9.5). |
| A7 | One company, one database, a small number of API instances. | PostgreSQL advisory locks are enough to elect the single scheduler. |
| A8 | The public, keyless Open-Meteo API is acceptable **for development and demonstration**. | A real deployment is commercial use and needs Open-Meteo's paid plan or another provider; the provider is behind an interface so it can be swapped (§11). |

## 4. Architecture

Three diagrams are in [`docs/diagrams`](diagrams) as PNG and SVG, with their Graphviz sources (`.dot`) so they can be edited and re-rendered.

### 4.1 Component diagram

![Component diagram](diagrams/component.png)

One deployable process (the API) hosts the HTTP endpoints **and** two background workers. One PostgreSQL database.

* **Why not a separate worker service?** One process is simpler to run and demo. The scheduler is already isolated behind `WeatherCycleRunner` and protected by an advisory lock, so moving it to its own process later is a change to `Program.cs` only.
* **Why the scheduler is safe with several API instances:** every cycle first takes `pg_try_advisory_lock('coldguard:weather-cycle')`. Only the holder runs; the others skip. A unique partial index (§5.4) is the second safety net: two writers cannot create two open alerts for the same condition.

### 4.2 Application architecture (layers)

![Layers](diagrams/layers.png)

| Project | Contains | Depends on |
|---|---|---|
| `ColdGuard.Domain` | Entities, enums, **pure rule functions** (`StorageEnvelope`, `RuleEvaluator`, `AlertLifecycle`) | nothing |
| `ColdGuard.Application` | Use-case services, DTOs, `AccessScope`, **interfaces** for everything external | Domain |
| `ColdGuard.Infrastructure` | Dapper repositories, migrations, Open-Meteo client, simulator, JWT, password hashing, advisory lock, webhook sender | Application (implements its interfaces) |
| `ColdGuard.Api` | Controllers, auth policies, error handling, background workers, Swagger, `Program.cs` (composition root) | Application, Infrastructure |
| `ColdGuard.Tests` | Unit tests of the domain rules and time handling | Domain, Application |

Rules we kept:

1. **Dependencies point inwards.** The Application layer never references Npgsql, Dapper or HTTP. It defines `IAlertRepository`, `IWeatherProvider`, `IClock`…; Infrastructure implements them (dependency inversion).
2. **Controllers contain no logic.** Each action is one call to a service.
3. **No SQL outside repositories.**
4. **Decisions are pure functions.** `RuleEvaluator.Evaluate` ("is this rule breached?") and `AlertLifecycle.Decide` ("what happens to the alert?") take data and return a decision; they do not touch the database. That is why the alert-storm behaviour is unit-tested precisely (31 tests).
5. **One connection and one transaction per scope.** `DbSession` is scoped per HTTP request / background cycle; repositories share it, so a service can wrap several repository calls in one transaction without passing it around.

### 4.3 Request and cycle flow

* **HTTP request:** JWT validated → role policy checked → controller → service builds `AccessScope` (role, region, assigned rooms) → repositories filter by it → DTO → JSON. Any exception → `ProblemExceptionHandler` → RFC 7807 response with `traceId`.
* **Weather cycle** (every `Weather:FetchIntervalMinutes`, default 60):
  1. take the advisory lock (skip if another instance has it);
  2. load active locations; split into batches of `Weather:BatchSize` (50); one HTTP request per batch;
  3. store the current observation and every future forecast hour (up to 72 h) with `fetched_at`; record success/failure per location;
  4. evaluate rules for every room (one transaction per location);
  5. prune old forecast rows that no alert refers to.

### 4.4 Alert lifecycle

![Alert lifecycle](diagrams/alert-lifecycle.png)

## 5. Data model

![ERD](diagrams/erd.png)

The ERD is generated from the live database, so it always matches `0001_schema.sql`.

### 5.1 Required entities → tables

| Brief | Table(s) | Notes |
|---|---|---|
| Location / City | `locations` (+ `location_fetch_status`) | lat/lon (all Open-Meteo needs), IANA `time_zone` for display, optional `provider_key` for providers that use place ids |
| StorageRoom | `storage_rooms` | capacity (m³), `status` (Active, Maintenance, Offline, Decommissioned), **buffers** (A2) |
| RoomRequirement | `room_requirements` | min/max temp and humidity, `effective_from`, `created_by`. **Append-only** |
| Product | `products` | unit, `volume_per_unit_m3`, own temp range, optional humidity range |
| StockMovement | `stock_movements` | product, room, quantity > 0, `In`/`Out`, `occurred_at`, `recorded_by`. **Append-only** |
| WeatherReading | `weather_readings` | location, `valid_at` (when it describes), `fetched_at` (when we got it), temp, humidity, `kind` (Observation/Forecast), provider |
| AlertRule | `alert_rules` | metric, direction, basis (observation/forecast), `margin` (threshold), horizon, severity, active |
| Alert | `alerts` | room, rule, severity, raised time, state, **`trigger_reading_id`** + much more for audit |
| AlertAcknowledgement | `alert_acknowledgements` | alert, user, time, note |
| User and Role | `users.role` | role is a constrained column (see 5.2) |

Nothing from the brief was dropped.

### 5.2 Tables we added, and why

| Added | Why |
|---|---|
| `regions` | "Regional manager" needs a region to manage. Locations belong to a region. |
| `room_operator_assignments` | A room operator must be restricted to *their* rooms; many-to-many. |
| `location_fetch_status` | One row per location: last attempt, last success, consecutive failures, last error. Drives the stale-data alert and the health check. Kept separate from `locations` because it is operational state updated every cycle, not master data. |
| `alert_events` | Append-only history of every alert (raised, escalated, confirmed, reminder, acknowledged, resolved, reopened). It is the **audit trail** and the **outbox** consumers poll and webhooks read. |
| `webhook_subscriptions`, `webhook_deliveries` | Push delivery with per-subscriber retry state. |
| `schema_migrations` | Which migration scripts have been applied. |

**Role as a column, not a table.** Roles are fixed by the code (each role has endpoints and scoping logic). A `roles` table would suggest an admin can add roles at runtime, which would do nothing. A `CHECK` constraint lists the four valid values. If roles ever become configurable, a table is a one-migration change.

### 5.3 Main design decisions

| Decision | Reason |
|---|---|
| **Stock is never stored, only derived** (`SUM(in) − SUM(out)` up to time T). | The brief requires it; it also gives "contents at any moment" for free (`GET /api/rooms/{id}/stock?atUtc=…`) and an audit trail of who moved what. Mistakes are corrected by a compensating movement, never by editing. |
| **Room requirements are append-only with `effective_from`.** | "What limits applied on the night of 14 September?" has one answer forever. An alert stores the id of the requirement it was evaluated against. A future `effective_from` schedules a change. |
| **Every forecast fetch is stored** (not overwritten). | Forecasts are revised. To explain an old alert we need what we *believed then*, not the final value. Rows no alert refers to are pruned after 90 days (§9.7). |
| **Two time columns on readings**: `valid_at` and `fetched_at`. | Freshness ("how old is our knowledge?") and meaning ("which hour is this?") are different questions. |
| **Observations are de-duplicated** (unique on location + `valid_at`); forecast revisions are not (unique on location + `valid_at` + `fetched_at`). | The same observation fetched twice is one fact; two forecasts for the same hour fetched at different times are two facts. |
| **Enums as TEXT + CHECK** | Readable in SQL and in exports; the database rejects unknown values. |
| **`TIMESTAMPTZ` everywhere** | Stores an absolute instant; see §9.4. |
| **`alerts.location_id` stored even when `room_id` is set** | Filtering by location is a required query; and location-wide alerts (missing weather) have no room. |
| **`alerts.evaluation_snapshot` (JSONB)** | Freezes the rule, threshold, requirement, buffers, effective range and reading at decision time. Rules and requirements may change later; the explanation must not. |

### 5.4 Integrity enforced by the database, not just the code

* `CHECK (min < max)` on requirements and products; humidity 0–100; quantity > 0; capacity > 0.
* A regional manager must have a region (`ck_users_manager_region`).
* `state = 'Resolved'` ⇔ `resolved_at IS NOT NULL`.
* **Storm guard:** `UNIQUE (location_id, COALESCE(room_id, 0), metric, direction) WHERE state <> 'Resolved'` - at most one unresolved alert per room per condition, even if two processes evaluate at once.
* Foreign keys everywhere; an alert's trigger reading can therefore never be deleted.

## 6. Alerting rules

### 6.1 The model: what can a room survive?

We cannot measure the inside of a room (A1), so we ask: *how much outside heat, cold or humidity can this room cope with?*

**Step 1 - effective range.** Start from the room requirement in force; narrow it by every product with stock > 0:

```
effective max temp = min(room max, every stored product's max)
effective min temp = max(room min, every stored product's min)
(same for humidity; products without humidity limits do not narrow it)
```

Example: KHI-CH-01 requires 2–8 °C. It holds vaccines (2–8) **and insulin (2–6)**. Effective range: **2–6 °C**. The room is "already near its upper limit" because of what it holds.

**Step 2 - withstand limit** (the outside value at which the room is at risk), using the room's rating:

| Condition | Withstand limit |
|---|---|
| Heat | effective max temp **+ heat buffer** |
| Cold | effective min temp **− cold buffer** |
| Humid | effective max humidity **+ humidity buffer** (≤ 100) |
| Dry | effective min humidity **− humidity buffer** (≥ 0) |

Example: KHI-CH-01, heat buffer 30 °C → heat limit **6 + 30 = 36 °C** outside. Before the insulin arrived it was 38 °C.

**Step 3 - rules.** A rule fires when the outside value comes within `margin` of the withstand limit:

```
high rules:  fires when value ≥ limit − margin
low rules:   fires when value ≤ limit + margin
margin 3 = warn 3 units early · margin 0 = at the limit · margin −3 = only 3 units beyond it
```

### 6.2 The rule table (seeded by `0002_alert_rules.sql`, tunable via `PUT /api/alert-rules/{id}`)

| Code | Watches | Basis | Margin | Horizon | Severity |
|---|---|---|---|---|---|
| `TEMP_HIGH_OBS_WARN` | heat | observation | 3 °C | – | **Warning** |
| `TEMP_HIGH_OBS_CRIT` | heat | observation | 0 | – | **Critical** |
| `TEMP_HIGH_FC_WARN` | heatwave forecast | forecast | 0 | 48 h | **Warning** |
| `TEMP_HIGH_FC_CRIT` | severe heatwave forecast | forecast | −3 °C | 24 h | **Critical** |
| `TEMP_LOW_OBS_WARN` | cold | observation | 2 °C | – | Warning |
| `TEMP_LOW_OBS_CRIT` | cold | observation | 0 | – | Critical |
| `TEMP_LOW_FC_WARN` | cold snap forecast | forecast | 0 | 48 h | Warning |
| `HUM_HIGH_OBS_WARN` | humidity spike | observation | 5 % | – | Warning |
| `HUM_HIGH_OBS_CRIT` | humidity spike | observation | 0 | – | Critical |
| `HUM_HIGH_FC_WARN` | humidity spike forecast | forecast | 0 | 24 h | Warning |
| `HUM_LOW_OBS_WARN` | air too dry | observation | 0 | – | Warning |
| `DATA_STALE` | no weather data | system | – | – | Warning (one per **location**) |

**Exactly what raises what, for KHI-CH-01 (heat limit 36 °C):**

| Outside condition | Result |
|---|---|
| Observed 32.9 °C | nothing |
| Observed 33.0–35.9 °C | **Warning** (`TEMP_HIGH_OBS_WARN`) |
| Observed ≥ 36.0 °C | **Critical** (`TEMP_HIGH_OBS_CRIT`) |
| Forecast ≥ 36.0 °C at any hour in the next 48 h | **Warning** (`TEMP_HIGH_FC_WARN`) |
| Forecast ≥ 39.0 °C at any hour in the next 24 h | **Critical** (`TEMP_HIGH_FC_CRIT`) |
| No successful weather fetch for Karachi for 180 min | **Warning** `DATA_STALE` for Karachi |

**Why a forecast is normally only a Warning:** it is not a measurement (§9.3). The single exception - a large exceedance (≥ 3 °C beyond the limit) within 24 h - is Critical because there is too little time to wait for confirmation and the margin of error is smaller than the predicted exceedance.

**When several rules fire for the same condition**, the alert takes the strongest: higher severity first; at equal severity an observation beats a forecast; then the larger exceedance.

## 7. Technology choices

| Choice | Why (one sentence each) |
|---|---|
| **.NET 8 (C#), ASP.NET Core** | Mandatory; .NET 8 is LTS and `RollForward=Major` lets it run on a newer installed runtime. |
| **Dapper** for all data access | Mandatory; we write the SQL ourselves, so every query is visible and tuned (e.g. bulk insert via `UNNEST`, `DISTINCT ON` for latest reading). |
| **PostgreSQL 16** | `TIMESTAMPTZ`, partial unique indexes (storm guard), `JSONB` (snapshots), `FOR UPDATE` row locks, advisory locks (single scheduler) and `xid8` snapshots (gap-free feed) - all features this design relies on, in a free engine. |
| **Npgsql `NpgsqlDataSource`** | Built-in connection pooling, one singleton for the app. |
| **Own forward-only SQL migrations** (embedded `.sql`, `schema_migrations` table) | Fits hand-written SQL; ~70 lines; the app creates its own schema on start, so a clean machine needs only an empty database. |
| **Scheduler: `BackgroundService` + PostgreSQL advisory lock** | Hangfire/Quartz would add their own tables and dashboards for one recurring job; the advisory lock gives us the one thing we need from them - only one instance runs a cycle. |
| **HTTP client: `IHttpClientFactory` typed client + our `ResilienceHandler`** | The factory manages sockets/DNS correctly; the handler adds per-attempt timeout, retries with exponential backoff and jitter, `Retry-After` on 429, and a circuit breaker whose state the health check reports. Written by hand (not Polly) so every rule is visible in one short file we can explain. |
| **Weather provider: Open-Meteo** | No key, current + hourly forecast in one call, many coordinates per request, times returned in GMT Unix seconds (no zone parsing). Behind `IWeatherProvider`, so it can be replaced. |
| **Simulator provider** | Deterministic weather from latitude, season and hour; inject a heatwave, a cold snap or an outage on demand. Makes the demo and failure testing possible without waiting for weather. |
| **JWT bearer tokens (HS256)** | Stateless: any instance validates a token without a session store; standard for API clients and machine accounts. |
| **PBKDF2 password hashing** (ASP.NET Core Identity `PasswordHasher`) | Salted, 100 000 iterations, ships with the framework; we do not invent password storage. |
| **Swashbuckle (Swagger)** | Mandatory documentation, generated from the code and XML comments, so it cannot drift. Includes the Bearer "Authorize" button. |
| **Built-in rate limiter** | 10 login attempts / minute / IP, no extra package. |
| **xUnit** | Standard .NET test framework. |
| **Docker Compose** (optional) | One command gives a clean machine PostgreSQL 16. |

## 8. API overview

Full, live documentation: **`/swagger`** (served by the app). All times are UTC ISO-8601; fields ending in `Local` add the location's wall-clock time.

| Area | Endpoints | Who |
|---|---|---|
| Auth | `POST /api/auth/login`, `GET /api/auth/me` | anyone / signed in |
| Users | `GET/POST /api/users`, `PUT /api/users/{id}`, `PUT /api/users/{id}/rooms` | Admin |
| Regions | `GET/POST /api/regions` | Staff / Admin |
| Locations | `GET /api/locations[/{id}]`, `POST`, `PUT`, `GET /api/locations/{id}/weather` | readers / Admin |
| Rooms | `GET/POST /api/rooms`, `PUT /api/rooms/{id}`, `PUT /api/rooms/{id}/status` | Staff / Manager |
| Requirements | `GET/POST /api/rooms/{id}/requirements` | Staff / Manager |
| Stock | `GET /api/rooms/{id}/stock?atUtc=`, `GET/POST /api/rooms/{id}/stock-movements` | Staff |
| Products | `GET/POST /api/products`, `PUT /api/products/{id}` | Staff / Admin |
| Rules | `GET /api/alert-rules`, `PUT /api/alert-rules/{id}` | readers / Admin |
| **Alerts** | `GET /api/alerts?state=&roomId=&locationId=&severity=&fromUtc=&toUtc=&page=`<br>`GET /api/alerts/{id}`, `POST …/acknowledge`, `POST …/resolve`<br>`GET /api/alerts/{id}/audit`<br>`GET /api/alerts/events?after=&limit=`<br>`GET /api/alerts/forecast-accuracy` | readers / Staff (ack) / Manager (resolve) |
| Webhooks | `GET/POST /api/webhooks`, `PUT /api/webhooks/{id}`, `GET …/deliveries` | Admin |
| Operations | `POST /api/admin/weather-cycle`, `POST /api/admin/evaluate`, simulator endpoints, `GET /health` | Admin / anyone |

Errors are RFC 7807 problem documents: 400 (validation, with field names), 401, 403, 404, 409 (state conflicts such as "only 15 000 packs in room"), 429, 500 (no internals, with `traceId`).

## 9. Answers to the problems in the brief

### 9.1 The third party fails

**Built.**

* **Slow:** per-attempt timeout (15 s). A slow provider never blocks a cycle for long.
* **Rate-limited (429):** short `Retry-After` (≤ 30 s) is honoured and retried; a longer one opens the circuit for that long instead of hammering the provider.
* **Down:** up to 3 retries with exponential backoff and jitter (1 s, 2 s, 4 s + random); after 5 consecutive failed requests the **circuit breaker** opens for 5 minutes, and calls fail immediately. The next cycle tries once (half-open).
* **Per location:** a malformed or missing result fails only that location; the rest of the batch is stored.
* **Visibility:** `location_fetch_status` keeps last success and the last error; `GET /api/locations` shows `Fresh / Degraded / Stale / NeverFetched`; `/health` reports **Degraded** with the number of stale locations and the circuit state.

**Do we serve stale data, and when does stale become worse than nothing?**

| Data | Used for alerting while… | Why |
|---|---|---|
| Observation | ≤ **2 h** old (`MaxObservationAgeMinutes`) | Outside temperature can move several degrees in two hours; an older value can say "safe" during a heat peak. |
| Forecast | fetched ≤ **12 h** ago (`MaxForecastAgeHours`), only for hours still in the future | Forecast models are re-run every few hours; a 12 h-old forecast is still the best available estimate for the next day. |
| Any | **never** used to *resolve* an alert | No news is not good news. Missing data leaves alerts exactly as they are (`ClearState.Unknown`). |

**Stale becomes worse than nothing at 3 hours** (`StaleAfterMinutes = 180`): then the system raises one **`DATA_STALE` warning per location** ("rooms there are not being watched; check them manually"). At that point a stale "all clear" would be dangerous, so we replace it with an explicit "we are blind". It resolves itself (`DataRestored`) on the first successful fetch. A newly added location is measured from its creation time, so adding a city does not immediately raise it.

### 9.2 Alert storms

**Built** (`AlertLifecycle.Decide`, unit-tested including a 96-hour heatwave).

| Question | Our rule |
|---|---|
| **When is an alert raised?** | When a rule fires for a (room, metric, direction) that has no unresolved alert. Key = room × {temperature, humidity} × {high, low}. A 4-day heatwave is **one** heat alert per room. |
| **What happens while it continues?** | The same alert is updated: latest reading, peak value, `occurrence_count` (cycles in breach). No new event, no notification. The database's partial unique index makes a duplicate impossible. |
| **When does it repeat?** | Only as a **Reminder** event if nobody has acknowledged it: every **6 h** for Warning, every **1 h** for Critical. A 96-hour unacknowledged warning gives 1 alert + 15 reminders, not 96 alerts - and **zero** reminders once acknowledged. |
| **Escalation** | If a more severe rule fires, the same alert is **escalated** (Warning → Critical), an `Escalated` event is published, and the state goes back to **Open**: a worse situation needs a fresh acknowledgement. Severity never goes down automatically - a value falling from critical to warning is still a live problem. |
| **When is it resolved?** | Automatically when fresh data shows the condition gone **with hysteresis** (1 °C / 3 % better than the firing point) **and** it stays gone for **60 minutes** (`ClearHoldMinutes`). A value hovering at 34.9–35.1 °C does not open and close alerts every hour. A manager may also resolve manually. |
| **What if it comes back?** | Within **6 h** of an *automatic* resolve, the old alert is **reopened** (`Reopened` event) instead of creating a new one. After a *manual* resolve, a new alert is raised: a person said it was over and it was not - that is news. |
| **How does a human acknowledge?** | `POST /api/alerts/{id}/acknowledge` with an optional note (operator, manager, admin). It records who and when (`alert_acknowledgements`), moves the alert to `Acknowledged`, stops reminders, and publishes an event. Acknowledging twice → 409. Acknowledge ≠ resolve: acknowledge means "someone is on it", resolve means "it is over". |

### 9.3 Forecast versus actual

**Built.** We alert on both, differently:

* **Forecast** → Warning (except the large-exceedance-within-24 h case, §6.2). Basis = `Forecast`; the alert stores the forecast reading and the hour it predicts (`trigger_valid_at`).
* **Observation** → Warning or Critical by margin. At equal severity, an observation outranks a forecast.
* **Forecast proved right:** when an observation breaches at the same severity, the alert is **confirmed** - basis becomes `Observation`, evidence switches to the observed reading, and a `ForecastConfirmed` event is published. It is the same alert; acknowledgement is kept.
* **Forecast proved wrong:** the alert resolves itself after the clear hold, with a reason that says how it was wrong:
  * `ForecastWithdrawn` - a newer forecast stopped predicting it before the hour came;
  * `ForecastNotRealised` - the predicted hour passed and the observation did not breach.
* **Learning from it:** `GET /api/alerts/forecast-accuracy` reports, for a period, how many forecast alerts were confirmed, not realised and withdrawn, and the precision. If precision is poor for a margin, an admin tunes it (`PUT /api/alert-rules/{id}`).

### 9.4 Time zones

**Rule: store instants, display wall-clock.**

1. Every timestamp column is `TIMESTAMPTZ` - PostgreSQL stores an absolute instant (UTC internally).
2. Application code works only in UTC: `IClock.UtcNow`, `DateTime` with `Kind=Utc` (Npgsql refuses to write anything else to `timestamptz`, which catches mistakes).
3. **We never parse the provider's local times.** We ask Open-Meteo for `timezone=GMT&timeformat=unixtime`: every time is seconds since the epoch, which has no zone.
4. Each location stores an **IANA** zone id (`Asia/Karachi`, validated on save). It is used **only for display**: API responses carry `…Utc` and `…Local` (e.g. `"raisedAtLocal": "2026-12-19T00:00:00+05:00"`), and alert messages use local time ("forecast to reach 47.4 °C at 2026-12-19 15:00 +05:00").
5. Daylight-saving changes are handled by the time-zone database, not by us (unit test with `Europe/London`).
6. All comparisons that decide alerts ("is this observation older than 2 h?", "is this forecast hour within 48 h?") are UTC arithmetic, so a rule fires at the right moment regardless of where the server, the provider or the room is.

**Why:** an instant has one correct ordering and one difference between two values; local times have neither across zones and DST changes. Converting at the edge (display) is the only place a mistake would be cosmetic rather than an alert at the wrong hour.

### 9.5 Delivery

**Both built; the feed is the backbone.**

1. **Pull: cursor feed** `GET /api/alerts/events?after={lastId}`. Every change to every alert is an `alert_events` row with an increasing id. A consumer stores the last id it processed and asks for "everything after". It never misses or repeats an event, however long it was away.
   *A subtle hole we closed:* sequence ids are assigned before commit, so a slow transaction can commit id 10 after id 11 is already visible; a consumer that read 11 would skip 10 for ever. Each event stores its transaction id (`xid8`) and the feed only returns events from transactions older than every still-running one (`tx_id < pg_snapshot_xmin(pg_current_snapshot())`).
   *Recommended polling:* every **60 s** (critical alerts are minutes-scale; weather updates hourly). Cost: one indexed query per consumer per minute - about 1 440 tiny requests a day per consumer, negligible for PostgreSQL. Cost to the consumer: up to 60 s latency.
2. **Push: webhooks.** An admin registers a URL; the dispatcher (every 10 s) POSTs each new event as JSON, signed with **HMAC-SHA256** (`X-ColdGuard-Signature: sha256=…` over `timestamp.body`, with `X-ColdGuard-Timestamp` to reject replays). Delivery is **at-least-once**: failures retry with backoff (30 s, 1 min, 2 min … up to 8 attempts); receivers de-duplicate on `X-ColdGuard-Event-Id`. A subscriber can choose Critical only. A new subscriber starts from "now", not the whole history.

**Justification and cost.** Push gives seconds-level latency for critical alerts, but costs us retry state per subscriber, a public endpoint at the consumer, and secret management. Pull costs the consumer a polling loop and up to a minute of delay, but is simple, firewall-friendly and self-healing. Because webhooks can fail permanently (receiver down for a day), the feed is the recovery path: **push for speed, pull for completeness.**

### 9.6 Scale

**Calls per day for 200 rooms.** Assume they are in 20 cities (10 rooms per city on average).

| Strategy | Hourly fetch (24 cycles) | Every 15 min (96 cycles) |
|---|---|---|
| One call per room per cycle (naïve) | 200 × 24 = **4 800** | 200 × 96 = **19 200** |
| One call per **location** (what we do) | 20 × 24 = **480** | 20 × 96 = **1 920** |
| Locations **batched**, 50 per HTTP request (what we do) | 1 × 24 = **24 requests** | **96 requests** |

Notes:
* Rooms in one city share one weather fetch: the rule engine evaluates every room against its location's readings. This is the big saving (÷10 here).
* Batching cuts HTTP requests and latency, but Open-Meteo's quota may count each location in a batch as a call, so for quota planning the per-location row (480/day) is the figure that matters. Either way we stay far below the free limit of 10 000 calls/day.
* The naïve design at 15-minute intervals (19 200/day) would already **exceed** that limit.

**Further reductions** (designed, not built):
1. **Snap to the provider grid.** Two warehouses 3 km apart in one city fall into the same model grid cell; round coordinates to ~0.1° and fetch once.
2. **Fetch forecasts less often than observations.** Forecast models update every few hours; fetch observations every 15 min but forecasts every 3 h (−66 % of the payload).
3. **Skip locations with nothing to protect** (no Active rooms, no stock).
4. **Adaptive interval:** fetch every 15 min only for locations with an open alert or close to a limit; hourly otherwise.

### 9.7 Audit

**Yes - "why did alert 4711 fire on the night of 14 September?" is one call: `GET /api/alerts/4711/audit`.** It returns:

* the alert (UTC and local time, value, threshold, peak);
* the **rule** that fired;
* the **exact weather reading** that caused it (`trigger_reading_id`: observation or forecast, the hour it describes, when we fetched it, the values);
* the **room requirement in force** at that time (requirements are never edited);
* the **evaluation snapshot**: rule margin and severity *as they were*, withstand limit, room buffers, effective range and **which products narrowed it** - even if rules, buffers or stock have changed since;
* the full **timeline**: raised, escalated, confirmed, reminders, acknowledgements (who, note), resolution (who/why).

Readings referenced by an alert or event are protected by foreign keys and excluded from pruning, so the evidence is kept for ever while ordinary forecast rows are pruned after 90 days (`ForecastRetentionDays`). Stock movements, requirements and alert events are append-only.

## 10. Additional problems identified

These were not listed in the brief. Each one changed the design.

| # | Problem | What we did |
|---|---|---|
| 1 | **Outside weather is not inside temperature.** Comparing 25 °C outside with a 2–8 °C fridge would alert permanently. | Withstand-limit model with per-room buffers (§6.1, A1, A2). |
| 2 | **Mixed stock changes a room's real limits.** Insulin (2–6 °C) in a 2–8 °C room. | Effective range = intersection with stored products; recorded in the snapshot. |
| 3 | **Incompatible products can be booked into the same room** (ice cream into a vaccine fridge). | Stock-in is refused (409) if the effective range would become empty; a new requirement the current stock cannot live with is refused too. |
| 4 | **A provider outage would itself be an alert storm** (one "no data" alert per room). | `DATA_STALE` is one alert per **location** (`room_id` null). |
| 5 | **Missing data could silently close real alerts.** | Clear state `Unknown` never resolves anything. |
| 6 | **Lost update:** a user acknowledges while the rule engine updates the same alert; one overwrites the other. | Both read the alert with `SELECT … FOR UPDATE` inside their transaction. |
| 7 | **Two API instances = double provider calls and duplicate alerts.** | Advisory lock for the cycle + partial unique index on unresolved alerts. Concurrent "run now" returns 409. |
| 8 | **Cursor polling can skip events** (out-of-order commit of sequence ids). | `xid8` + snapshot filter (§9.5). |
| 9 | **"Resolve" used as "mute"** while the heatwave continues. | Documented semantics: acknowledge = mute, resolve = over. Manual resolve while still breaching → a new alert next cycle. |
| 10 | **Two operators booking stock into the same room at once** could exceed capacity (each checked before the other wrote). | The room row is locked (`FOR UPDATE`) for the duration of the stock transaction. |
| 11 | **Capacity across different units** (boxes, crates, kg). | Each product declares `volume_per_unit_m3`; capacity is m³. |
| 12 | **A room in Maintenance still full of stock** would be ignored by "Active rooms only". | Rooms are evaluated if Active **or** holding stock. |
| 13 | **New webhook subscriber flooded with history; replayed webhook requests.** | New subscriber starts at the current max event id; timestamp inside the signature. |
| 14 | **Forecast rows grow fast** (~1 700 rows/day per location at hourly fetch). | Retention pruning that never deletes evidence. |
| 15 | **Password guessing and username probing on login.** | 10 attempts/min/IP; same error for unknown user, wrong password, disabled user. |
| 16 | **Forecast quality is unknown.** | Forecast-accuracy report from alert outcomes. |

## 11. Risks

| Risk | Likelihood / impact | Mitigation now | What we would do next |
|---|---|---|---|
| **Licensing:** free Open-Meteo is non-commercial only. A company using it breaks its terms. | Certain if deployed / High | Provider behind `IWeatherProvider`; base URL configurable. | Paid Open-Meteo plan (API key) or a national met-office feed; adding a provider = one class. |
| **The buffer model is wrong for a room** (A1, A2) | Medium / High | Buffers are per room and editable; forecast-accuracy report. | Add inside sensors (IoT) and alert on measured room temperature; use weather as the early warning only. |
| **Weather provider outage** | Medium / Medium | Retries, circuit breaker, stale rules, `DATA_STALE`, health = Degraded. | Second provider as fallback. |
| **Database is a single point of failure** | Low / High | Daily backup (ops), health check. | Managed PostgreSQL with replica. |
| **Consumers miss pushed alerts** | Medium / High | At-least-once retries + gap-free pull feed. | Dead-letter alert to admins when a webhook keeps failing. |
| **Stolen JWT** | Low / Medium | 60-min lifetime, HTTPS assumed, signing key from environment. | Refresh tokens + revocation list; HTTPS-only enforcement. |
| **Signing key / DB password leaked through git** | Medium / High | No secrets in the repo: `appsettings.json` has placeholders; user-secrets / env vars / `.env` (git-ignored). Startup refuses a short key outside Development. | Secret manager (Key Vault, Vault). |
| **Webhook secrets stored in plain text** (needed to sign) | Low / Medium | Admin-only table, shown once at creation. | Encrypt at rest with Data Protection. |
| **Rule tuning creates noise or silence** | Medium / Medium | Changes are admin-only; snapshot stores rule as used. | Audit table for rule changes; preview "what would have fired last month". |
| **Readings table growth** | Certain / Low | Pruning + indexes on `(location_id, kind, fetched_at)`. | Monthly partitioning of `weather_readings`. |

## 12. Design changes during the build

| Original design | Built | Why we changed |
|---|---|---|
| Stale-data alert per room | Per **location** (`alerts.room_id` nullable, `location_id` added) | Found problem #4: an outage would produce one alert per room. |
| Feed query `WHERE id > @after` | Plus `tx_id < pg_snapshot_xmin(…)` | Found problem #8 while reasoning about concurrent acknowledges and evaluation. |
| Use Polly for resilience | Own `ResilienceHandler` (≈ 100 lines) | We needed the circuit state for `/health` and wanted the retry and circuit-breaker rules in one short, readable class instead of library configuration. |
| Separate worker process | Hosted service in the API process, protected by an advisory lock | Simpler to run and demo; the lock keeps it correct when scaled out. Can be split later without code changes in Application. |
| A `roles` table | `users.role` column with `CHECK` | Roles are behaviour in code, not data (§5.2). |
| Simulator stamped observations to the 15-minute slot like Open-Meteo | Stamped to the minute | During testing, an injected heatwave was silently dropped as a duplicate of the previous observation in the same slot. Production de-duplication is unchanged. |
| Back-dated stock movements | Not allowed | A back-dated "out" can make a past balance negative; corrections are compensating movements. |
