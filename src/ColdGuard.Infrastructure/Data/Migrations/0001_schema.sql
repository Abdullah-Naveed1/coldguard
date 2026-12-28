-- ColdGuard schema, version 1.
-- Conventions: snake_case names; every instant is TIMESTAMPTZ (an absolute moment, stored as UTC);
-- enums are TEXT with CHECK constraints so the database rejects values the code does not know.

CREATE TABLE regions (
    id          SERIAL PRIMARY KEY,
    name        TEXT NOT NULL UNIQUE
);

CREATE TABLE users (
    id              SERIAL PRIMARY KEY,
    username        TEXT NOT NULL UNIQUE,
    display_name    TEXT NOT NULL,
    password_hash   TEXT NOT NULL,
    role            TEXT NOT NULL CHECK (role IN ('Administrator', 'RegionalManager', 'RoomOperator', 'Integration')),
    region_id       INT REFERENCES regions(id),
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_users_manager_region CHECK (role <> 'RegionalManager' OR region_id IS NOT NULL)
);

CREATE TABLE locations (
    id              SERIAL PRIMARY KEY,
    region_id       INT NOT NULL REFERENCES regions(id),
    name            TEXT NOT NULL,
    country_code    CHAR(2) NOT NULL,
    latitude        NUMERIC(8,5) NOT NULL CHECK (latitude BETWEEN -90 AND 90),
    longitude       NUMERIC(8,5) NOT NULL CHECK (longitude BETWEEN -180 AND 180),
    time_zone       TEXT NOT NULL,                  -- IANA id, display only
    provider_key    TEXT,                           -- for providers that identify places by id
    is_active       BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_locations_name UNIQUE (country_code, name)
);

-- One row per location, updated in place: operational state, not history.
CREATE TABLE location_fetch_status (
    location_id             INT PRIMARY KEY REFERENCES locations(id),
    last_attempt_at         TIMESTAMPTZ,
    last_success_at         TIMESTAMPTZ,
    consecutive_failures    INT NOT NULL DEFAULT 0,
    last_error              TEXT
);

CREATE TABLE storage_rooms (
    id                  SERIAL PRIMARY KEY,
    location_id         INT NOT NULL REFERENCES locations(id),
    code                TEXT NOT NULL UNIQUE,
    name                TEXT NOT NULL,
    capacity_m3         NUMERIC(12,3) NOT NULL CHECK (capacity_m3 > 0),
    status              TEXT NOT NULL CHECK (status IN ('Active', 'Maintenance', 'Offline', 'Decommissioned')),
    heat_buffer_c       NUMERIC(5,2) NOT NULL CHECK (heat_buffer_c >= 0),
    cold_buffer_c       NUMERIC(5,2) NOT NULL CHECK (cold_buffer_c >= 0),
    humidity_buffer_pct NUMERIC(5,2) NOT NULL CHECK (humidity_buffer_pct >= 0),
    created_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at          TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX ix_storage_rooms_location ON storage_rooms(location_id);

CREATE TABLE room_operator_assignments (
    user_id     INT NOT NULL REFERENCES users(id),
    room_id     INT NOT NULL REFERENCES storage_rooms(id),
    PRIMARY KEY (user_id, room_id)
);

-- Append-only. The requirement in force at time T is the row with the latest effective_from <= T.
CREATE TABLE room_requirements (
    id                  SERIAL PRIMARY KEY,
    room_id             INT NOT NULL REFERENCES storage_rooms(id),
    min_temp_c          NUMERIC(5,2) NOT NULL,
    max_temp_c          NUMERIC(5,2) NOT NULL,
    min_humidity_pct    NUMERIC(5,2) NOT NULL CHECK (min_humidity_pct BETWEEN 0 AND 100),
    max_humidity_pct    NUMERIC(5,2) NOT NULL CHECK (max_humidity_pct BETWEEN 0 AND 100),
    effective_from      TIMESTAMPTZ NOT NULL,
    created_by          INT NOT NULL REFERENCES users(id),
    created_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_req_temp CHECK (min_temp_c < max_temp_c),
    CONSTRAINT ck_req_hum CHECK (min_humidity_pct < max_humidity_pct),
    CONSTRAINT uq_req_room_from UNIQUE (room_id, effective_from)
);

CREATE TABLE products (
    id                  SERIAL PRIMARY KEY,
    sku                 TEXT NOT NULL UNIQUE,
    name                TEXT NOT NULL,
    unit_of_measure     TEXT NOT NULL,
    volume_per_unit_m3  NUMERIC(12,6) NOT NULL CHECK (volume_per_unit_m3 > 0),
    min_temp_c          NUMERIC(5,2) NOT NULL,
    max_temp_c          NUMERIC(5,2) NOT NULL,
    min_humidity_pct    NUMERIC(5,2) CHECK (min_humidity_pct BETWEEN 0 AND 100),
    max_humidity_pct    NUMERIC(5,2) CHECK (max_humidity_pct BETWEEN 0 AND 100),
    is_active           BOOLEAN NOT NULL DEFAULT TRUE,
    CONSTRAINT ck_prod_temp CHECK (min_temp_c < max_temp_c)
);

-- Append-only ledger. Stock on hand is SUM(in) - SUM(out); there is no editable "quantity" column.
-- A mistake is corrected with a compensating movement, so the history stays truthful.
CREATE TABLE stock_movements (
    id              BIGSERIAL PRIMARY KEY,
    room_id         INT NOT NULL REFERENCES storage_rooms(id),
    product_id      INT NOT NULL REFERENCES products(id),
    quantity        NUMERIC(14,3) NOT NULL CHECK (quantity > 0),
    direction       TEXT NOT NULL CHECK (direction IN ('In', 'Out')),
    occurred_at     TIMESTAMPTZ NOT NULL,
    recorded_by     INT NOT NULL REFERENCES users(id),
    reference       TEXT,
    note            TEXT
);
CREATE INDEX ix_stock_room_time ON stock_movements(room_id, occurred_at);

-- Every reading ever fetched. A forecast is stored once per fetch, so we can answer
-- "what did we believe at the time?" when explaining an old alert.
CREATE TABLE weather_readings (
    id              BIGSERIAL PRIMARY KEY,
    location_id     INT NOT NULL REFERENCES locations(id),
    kind            TEXT NOT NULL CHECK (kind IN ('Observation', 'Forecast')),
    valid_at        TIMESTAMPTZ NOT NULL,   -- the moment the value describes
    fetched_at      TIMESTAMPTZ NOT NULL,   -- when we downloaded it
    temperature_c   NUMERIC(5,2) NOT NULL,
    humidity_pct    NUMERIC(5,2) NOT NULL CHECK (humidity_pct BETWEEN 0 AND 100),
    provider        TEXT NOT NULL
);
-- The same observation fetched twice is the same fact: keep one.
CREATE UNIQUE INDEX uq_weather_observation ON weather_readings(location_id, valid_at) WHERE kind = 'Observation';
-- Forecast revisions are kept: same hour, different fetch time.
CREATE UNIQUE INDEX uq_weather_forecast ON weather_readings(location_id, valid_at, fetched_at) WHERE kind = 'Forecast';
CREATE INDEX ix_weather_latest ON weather_readings(location_id, kind, fetched_at DESC);

CREATE TABLE alert_rules (
    id                      SERIAL PRIMARY KEY,
    code                    TEXT NOT NULL UNIQUE,
    name                    TEXT NOT NULL,
    metric                  TEXT NOT NULL CHECK (metric IN ('Temperature', 'Humidity', 'DataFreshness')),
    direction               TEXT NOT NULL CHECK (direction IN ('High', 'Low', 'None')),
    basis                   TEXT NOT NULL CHECK (basis IN ('Observation', 'Forecast')),
    margin                  NUMERIC(6,2) NOT NULL,
    forecast_horizon_hours  INT CHECK (forecast_horizon_hours BETWEEN 1 AND 168),
    severity                TEXT NOT NULL CHECK (severity IN ('Warning', 'Critical')),
    is_active               BOOLEAN NOT NULL DEFAULT TRUE,
    description             TEXT,
    CONSTRAINT ck_rule_horizon CHECK (basis = 'Observation' OR forecast_horizon_hours IS NOT NULL)
);

CREATE TABLE alerts (
    id                      BIGSERIAL PRIMARY KEY,
    location_id             INT NOT NULL REFERENCES locations(id),
    room_id                 INT REFERENCES storage_rooms(id),       -- NULL = location-wide (missing weather data)
    alert_rule_id           INT NOT NULL REFERENCES alert_rules(id),
    metric                  TEXT NOT NULL,
    direction               TEXT NOT NULL,
    severity                TEXT NOT NULL CHECK (severity IN ('Warning', 'Critical')),
    basis                   TEXT NOT NULL CHECK (basis IN ('Observation', 'Forecast', 'System')),
    state                   TEXT NOT NULL CHECK (state IN ('Open', 'Acknowledged', 'Resolved')),
    message                 TEXT NOT NULL,
    raised_at               TIMESTAMPTZ NOT NULL,
    last_triggered_at       TIMESTAMPTZ NOT NULL,
    last_notified_at        TIMESTAMPTZ NOT NULL,
    clear_since             TIMESTAMPTZ,
    trigger_reading_id      BIGINT REFERENCES weather_readings(id),  -- the evidence; kept forever
    trigger_valid_at        TIMESTAMPTZ,
    latest_reading_id       BIGINT REFERENCES weather_readings(id),
    trigger_value           NUMERIC(8,2),
    threshold_value         NUMERIC(8,2),
    peak_value              NUMERIC(8,2),
    occurrence_count        INT NOT NULL DEFAULT 1,
    room_requirement_id     INT REFERENCES room_requirements(id),
    evaluation_snapshot     JSONB,
    resolved_at             TIMESTAMPTZ,
    resolution_reason       TEXT,
    resolved_by             INT REFERENCES users(id),
    CONSTRAINT ck_alert_resolved CHECK ((state = 'Resolved') = (resolved_at IS NOT NULL))
);
-- The storm guard, enforced by the database: at most one unresolved alert per room per condition.
CREATE UNIQUE INDEX uq_alert_unresolved_key
    ON alerts(location_id, COALESCE(room_id, 0), metric, direction)
    WHERE state <> 'Resolved';
CREATE INDEX ix_alerts_room_state ON alerts(room_id, state);
CREATE INDEX ix_alerts_raised ON alerts(raised_at DESC);

CREATE TABLE alert_acknowledgements (
    id                  BIGSERIAL PRIMARY KEY,
    alert_id            BIGINT NOT NULL REFERENCES alerts(id),
    user_id             INT NOT NULL REFERENCES users(id),
    acknowledged_at     TIMESTAMPTZ NOT NULL,
    note                TEXT
);
CREATE INDEX ix_ack_alert ON alert_acknowledgements(alert_id);

-- Append-only history of every alert, and the outbox for delivery: consumers poll it with a cursor
-- (id > last seen) and the webhook dispatcher reads from it.
CREATE TABLE alert_events (
    id              BIGSERIAL PRIMARY KEY,
    alert_id        BIGINT NOT NULL REFERENCES alerts(id),
    event_type      TEXT NOT NULL CHECK (event_type IN ('Raised', 'Escalated', 'ForecastConfirmed', 'Reminder', 'Acknowledged', 'Resolved', 'Reopened')),
    occurred_at     TIMESTAMPTZ NOT NULL,
    actor_user_id   INT REFERENCES users(id),
    severity        TEXT NOT NULL,
    state           TEXT NOT NULL,
    reading_id      BIGINT REFERENCES weather_readings(id),
    details         JSONB,
    -- Id of the writing transaction. Ids from BIGSERIAL are handed out before commit, so a slow
    -- transaction can commit id 10 after id 11 is already visible. Readers of the feed only take
    -- events whose transaction is older than every transaction still running (see AlertRepository.FeedAsync),
    -- which makes "give me everything after id N" safe.
    tx_id           XID8 NOT NULL DEFAULT pg_current_xact_id()
);
CREATE INDEX ix_events_alert ON alert_events(alert_id, id);

CREATE TABLE webhook_subscriptions (
    id                      SERIAL PRIMARY KEY,
    name                    TEXT NOT NULL,
    url                     TEXT NOT NULL,
    secret                  TEXT NOT NULL,
    min_severity            TEXT NOT NULL CHECK (min_severity IN ('Warning', 'Critical')),
    is_active               BOOLEAN NOT NULL DEFAULT TRUE,
    last_enqueued_event_id  BIGINT NOT NULL DEFAULT 0,
    created_at              TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE webhook_deliveries (
    id                  BIGSERIAL PRIMARY KEY,
    subscription_id     INT NOT NULL REFERENCES webhook_subscriptions(id),
    alert_event_id      BIGINT NOT NULL REFERENCES alert_events(id),
    status              TEXT NOT NULL CHECK (status IN ('Pending', 'Delivered', 'Failed')),
    attempt_count       INT NOT NULL DEFAULT 0,
    next_attempt_at     TIMESTAMPTZ,
    last_status_code    INT,
    last_error          TEXT,
    delivered_at        TIMESTAMPTZ,
    CONSTRAINT uq_delivery UNIQUE (subscription_id, alert_event_id)
);
CREATE INDEX ix_deliveries_due ON webhook_deliveries(next_attempt_at) WHERE status = 'Pending';
