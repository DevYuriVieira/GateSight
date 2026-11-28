# GateSight — Edge Storage (SQLite WAL) & Offline-First Synchronization

Specification of local durability, atomic transactional outbox persistence, lock-free L1 policy caching, retry backoff, and failure behavior.

---

## 1. Disk-Backed SQLite `WAL` Configuration

GateSight persists local state to disk (`data/gatesight-edge.db` by default). During schema initialization (`SqliteConnectionFactory` + `SchemaInitializer`), `SqliteEdgeStore` acquires an exclusive OS process lock (`<db>.lock` via `FileShare.None`) to prevent split-brain access, places the database in Write-Ahead Logging mode once, and serializes mutations through a dedicated writer connection under `SemaphoreSlim(1, 1)` while concurrent readers open lightweight WAL connections:

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -16000;
```

- **`WAL`:** Readers (`OutboxSyncWorker`, REST queries, health checks) never block writers (barrier passage commits) and vice versa.
- **`synchronous = NORMAL`:** Crash-safe durability in WAL mode with low commit latency (~1–4 ms on SSD/NVMe).
- **`busy_timeout = 3000`:** Prevents spurious `SQLITE_BUSY` errors during bursts.

---

## 2. Database Schema (`SchemaInitializer.cs`)

### 2.1. `plate_policies`

```sql
CREATE TABLE IF NOT EXISTS plate_policies (
    plate             TEXT    PRIMARY KEY,
    access_rule       TEXT    NOT NULL,
    vehicle_type      TEXT    NOT NULL DEFAULT 'Standard',
    owner_label       TEXT    NULL,
    valid_until_utc   TEXT    NULL,
    version           INTEGER NOT NULL DEFAULT 1,
    updated_at_utc    TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_plate_policies_rule
    ON plate_policies (access_rule);
```

### 2.2. `gate_passages`

```sql
CREATE TABLE IF NOT EXISTS gate_passages (
    passage_id         TEXT    PRIMARY KEY,
    gate_id            TEXT    NOT NULL,
    plate              TEXT    NOT NULL,
    plate_format       TEXT    NOT NULL,
    vehicle_type       TEXT    NOT NULL,
    decision           TEXT    NOT NULL,
    confidence         REAL    NOT NULL,
    votes_count        INTEGER NOT NULL,
    offline_mode       INTEGER NOT NULL DEFAULT 0,
    preprocess_ms      REAL    NOT NULL,
    detect_ms          REAL    NOT NULL,
    ocr_ms             REAL    NOT NULL,
    decision_ms        REAL    NOT NULL,
    total_latency_ms   REAL    NOT NULL,
    captured_at_utc    TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_gate_passages_captured_at
    ON gate_passages (captured_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_gate_passages_plate
    ON gate_passages (plate, captured_at_utc DESC);
```

### 2.3. `outbox_events`

Written in the **same SQLite transaction** as `gate_passages` to eliminate dual-write hazards (verified by regression test `REG02`):

```sql
CREATE TABLE IF NOT EXISTS outbox_events (
    event_id           TEXT    PRIMARY KEY,
    idempotency_key    TEXT    NOT NULL UNIQUE,
    event_type         TEXT    NOT NULL,
    payload_json       TEXT    NOT NULL,
    status             TEXT    NOT NULL DEFAULT 'Pending',
    attempt_count      INTEGER NOT NULL DEFAULT 0,
    max_attempts       INTEGER NOT NULL DEFAULT 10,
    next_attempt_utc   TEXT    NOT NULL,
    last_error         TEXT    NULL,
    created_at_utc     TEXT    NOT NULL,
    sent_at_utc        TEXT    NULL
);

CREATE INDEX IF NOT EXISTS ix_outbox_events_pending
    ON outbox_events (status, next_attempt_utc)
    WHERE status = 'Pending';
```

---

## 3. Lock-Free L1 Policy Cache (`FrozenPolicyCache`)

1. On startup, `EdgeBootstrapHostedService` initializes the SQLite schema, loads `plate_policies`, and builds an immutable `FrozenDictionary<string, PlatePolicy>` using `StringComparer.Ordinal`.
2. Hot-path lookups read the active snapshot via `Volatile.Read(ref _snapshot)` without taking any lock, supporting both `string` and zero-allocation `ReadOnlySpan<char>` lookups (`GetAlternateLookup<ReadOnlySpan<char>>()`).
3. Mutations (`PUT/DELETE /api/policies/{plate}`) persist to SQLite first, construct the replacement `FrozenDictionary` off the hot path, and publish it atomically via `Interlocked.Exchange`.

---

## 4. `OutboxSyncWorker` & Exponential Backoff

```mermaid
sequenceDiagram
    autonumber
    participant Dec as GateDecisionEngine
    participant DB as SQLite WAL (Disk)
    participant Worker as OutboxSyncWorker
    participant Net as NetworkFaultToggle
    participant Target as ParkMesh / LocalSink

    Dec->>DB: BEGIN TX -> INSERT gate_passages + INSERT outbox_events -> COMMIT
    Note over Dec: Barrier already opened in < 50ms

    loop Every PollInterval (or signaled via SemaphoreSlim)
        Worker->>DB: SELECT Pending WHERE next_attempt_utc <= now LIMIT 20
        Worker->>Net: IsOfflineSimulated?
        alt Simulated Outage
            Net-->>Worker: Offline
            Worker->>DB: Defer next_attempt_utc (keeps attempt_count intact)
        else Online
            Worker->>Target: POST event (Header: Idempotency-Key)
            alt HTTP 2xx / 409 Conflict
                Target-->>Worker: Success
                Worker->>DB: UPDATE status = 'Sent', sent_at_utc = now
            else Retryable 5xx / 408 / 429 / Timeout
                Target-->>Worker: Transient failure
                Worker->>DB: UPDATE attempt_count+1, next_attempt_utc = backoff (or DeadLetter at max_attempts)
            else Non-retryable 4xx / Malformed Payload
                Target-->>Worker: Rejected
                Worker->>DB: UPDATE status = 'DeadLetter'
            end
        end
    end
```

### Backoff Schedule (`SyncRetryPolicy`)

- Attempt 1: `1 s`, Attempt 2: `2 s`, Attempt 3: `4 s`, Attempt 4: `8 s`, Attempt 5: `16 s`, Attempt 6+: capped at `30 s` with `±20%` random jitter.
- Exhausting `max_attempts` (default `10`) or receiving a non-retryable rejection moves the record to `DeadLetter` (never silently deleted); operators can re-queue via `POST /api/sync/dead-letter/replay`.
- Disabling offline mode (`POST /api/sync/network-mode {"offline": false}`) resets `next_attempt_utc` to `now` for all `Pending` rows and immediately signals `OutboxSyncWorker`.

---

## 5. Failure Mode Matrix

| Failure Scenario | GateSight Behavior | Guarantee |
| :--- | :--- | :--- |
| **Total WAN outage** | L1 `FrozenDictionary` decides in `< 50 ms`; passages and outbox rows commit to SQLite `WAL` (`Pending`). | Zero barrier stalls |
| **Power loss after barrier open** | WAL commit is durable on disk; on restart, `OutboxSyncWorker` drains all pending records. | Zero lost confirmed passages |
| **Downstream HTTP 500/503/429** | Isolated from barrier latency; retries with identical `Idempotency-Key` and jittered backoff. | Fault isolation (bulkhead) |
| **Corrupt frame / invalid base64** | Rejected with RFC 9457 `400 Bad Request` or dropped safely by `FrameConsumerWorker`. | Continuous host availability |
| **Camera burst exceeding capacity** | `BoundedChannel(DropOldest)` evicts oldest frames, returns pooled buffers, and increments `gatesight.frames.dropped_total`. | Bounded memory & fresh frames |
| **Vehicle lingers on inductive loop** | `AntiPassbackGuard` returns `DebounceIgnored` during the 15 s cooldown window. | Zero duplicate openings or outbox flood |
