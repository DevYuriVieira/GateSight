# GateSight

<div align="center">

[![C# 14](https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/apps/aspnet)
[![SQLite WAL](https://img.shields.io/badge/SQLite-WAL%20Mode-003B57?logo=sqlite&logoColor=white)](https://sqlite.org/wal.html)
[![ONNX Runtime](https://img.shields.io/badge/ONNX%20Runtime-1.23-005CED?logo=onnx&logoColor=white)](https://onnxruntime.ai/)
[![OpenTelemetry](https://img.shields.io/badge/OpenTelemetry-Metrics%20%26%20Tracing-000000?logo=opentelemetry&logoColor=white)](https://opentelemetry.io/)
[![Prometheus](https://img.shields.io/badge/Prometheus%20%2B%20Grafana-Observability-E6522C?logo=prometheus&logoColor=white)](https://prometheus.io/)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://www.docker.com/)
[![CI](https://github.com/DevYuriVieira/GateSight/actions/workflows/ci.yml/badge.svg)](https://github.com/DevYuriVieira/GateSight/actions/workflows/ci.yml)
[![Automated Tests](https://img.shields.io/badge/Tests-180%20Passing-brightgreen?logo=xunit&logoColor=white)](#21-automated-testing-strategy-istqb-matrix)
[![Benchmarks](https://img.shields.io/badge/Hot%20Path-22.05ns%20%7C%200%20B-blue?logo=dotnet&logoColor=white)](#31-empirical-benchmarks-benchmarkdotnet--k6-load-suite)
[![Quality Gate](https://img.shields.io/badge/Quality%20Gate-Principal%20Hardened-success)](#21-automated-testing-strategy-istqb-matrix)

**Offline-First Edge ANPR / LPR Gate Control Engine — Sub-50ms Deterministic Barrier Architecture**  
*A single-node, low-GC .NET 10 edge inference and access-control engine combining zero-allocation Mercosul plate normalization, lock-free L1 `FrozenDictionary` lookups, pooled ONNX Runtime / synthetic inference, SQLite WAL transactional outbox durability, and optional `ParkMesh` downstream integration.*

[🇺🇸 English](#-english) &nbsp;•&nbsp; [🇧🇷 Português](#-português)

</div>

---

<a name="-english"></a>
# 🇺🇸 English

## Executive Engineering Summary

| Engineering Area | Implementation in GateSight |
|---|---|
| **Architecture** | Clean Architecture + Domain-Driven Design (DDD) packaged as a deterministic single-node edge host (`GateSight.Domain` has zero NuGet dependencies) |
| **Runtime & Language** | .NET 10 (`net10.0`) / C# 14 / ASP.NET Core 10 Minimal APIs (`TreatWarningsAsErrors=true`) |
| **Hot-Path Memory Discipline** | Zero-LOH ingestion via `ArrayPool<byte>.Shared` (`Convert.TryFromBase64Chars`), NCHW tensor pooling via `ArrayPool<float>.Shared`, in-place `Span<Detection>` NMS (`0 B`), and `ReadOnlySpan<char>` normalization (`0 B` on `TryNormalize` and noisy reads) |
| **L1 Policy Cache** | Immutable `FrozenDictionary<string, PlatePolicy>` read lock-free via `Volatile.Read` (`4.65 ns` string / `11.46 ns` Span hit across 10k policies) and swapped atomically via `Interlocked.Exchange` behind `PolicySyncGate` |
| **ANPR Inference Engine** | Dual-stage Detector + CTC OCR via pooled `Microsoft.ML.OnnxRuntime` (`OnnxSessionPool` with atomic reference counting + mandatory warmup) and out-of-the-box `DeterministicAnprEngine` + zero-dependency `Rgb24PngEncoder` |
| **Plate Normalization** | Strict Brazilian **Mercosul (`LLLNLNN`)** and **Legacy (`LLLNNNN`)** grammar over `ReadOnlySpan<char>`, immutable position-4 disambiguation, max 2 OCR confusion corrections (`-0.03` confidence penalty each) |
| **Multi-Frame Consensus** | Sliding temporal window (`450 ms`) with confidence-weighted voting, runner-up tie protection, 2-frame consecutive fast-track (`>= 0.97`), `MaxClockSkewMs = 2000` skew clamping, and `MaxTrackedGates = 64` LRU eviction |
| **Anti-Passback & Locking** | Per-`(GateId, Plate)` `15 s` cooldown (`AntiPassbackGuard` capped at `4,096` entries with 64-write auto-purge) + fixed 64-stripe lock table in `GateDecisionEngine` (`O(1)` lock footprint) |
| **Data Persistence** | Disk-backed SQLite in `WAL` mode (`synchronous = NORMAL`, `busy_timeout = 3000`) with a persistent serialized writer connection (`SemaphoreSlim(1, 1)`) and atomic `RETURNING version` policy upserts |
| **Single-Process Safety** | Exclusive OS file lock (`<db>.lock` via `FileShare.None`, `FileOptions.DeleteOnClose`) acquired on `InitializeAsync` to prevent accidental multi-process split-brain |
| **Transactional Outbox** | `gate_passages` and `outbox_events` committed in the exact same SQLite ACID transaction (`sqliteCommitMs` accurately measured and persisted) |
| **Outbox Concurrency & Offline Zero-Churn** | `GetDueOutboxMessagesAsync` executes an atomic transactional `next_attempt_utc` 30s claim lease; offline outages pause worker polling and defer rows to `MaxDelay` (`30 s`) without burning `max_attempts` or disk writes |
| **Downstream Integration** | Decoupled `ISyncTarget` port: standalone `LocalSinkTarget` by default, or `ParkMeshAllocationSyncTarget` (`IHttpClientFactory`, `POST /api/parking/allocations` with `X-Tenant-Id` and `Idempotency-Key`, treating `409 Conflict` as idempotent success) |
| **Delivery Semantics & Retries** | Bounded at-least-once delivery with `Guid.CreateVersion7`, `SyncRetryPolicy` exponential backoff (`1s → 30s`, `±20%` jitter), terminal `DeadLetter` isolation, and `/api/sync/dead-letter/replay` |
| **Actuation Ordering Policy** | Configurable physical **Fail-Open** (`Gate:RequireAuditBeforeOpen=false`, default) vs. high-security **Audit-First / Fail-Closed** (`true`, requires durable WAL commit before barrier pulse) |
| **Error Handling** | Standardized RFC 9457 `ProblemDetails` (`application/problem+json`) with `traceId` across `400`, `401`, `404`, `413`, `429`, and `503` responses |
| **Authentication & Zero-Trust Privacy** | Constant-time `CryptographicOperations.FixedTimeEquals` `X-Api-Key` on all mutating/actuation routes, optional `Security:ProtectReadEndpoints` for LGPD/Zero-Trust read & SSE protection, and HTML escaping against Stored XSS |
| **Runtime Defense** | Kestrel `16 MB` ceiling + per-route `MaxRequestBodySize` guard (`512 KB` default JSON, `2 MB` bulk policy, `16 MB` frame ingestion → HTTP `413`) + `TokenBucketRateLimiter` (`300 req/s` → HTTP `429` + `Retry-After`, exempting `/health/*` & `/metrics`) |
| **Real-Time Streaming** | Header-authenticated `fetch` + `ReadableStream` SSE client (`X-Api-Key` header only, zero URL secrets) consuming `/api/gate/stream` with `DropOldest` per-subscriber channels |
| **Observability & Tracing** | OpenTelemetry `Meter` (`GateSight.Metrics`, bounded 64-gate Prometheus cardinality) + `ActivitySource` (`GateSight.Tracing`, OTLP export) + pre-provisioned Grafana dashboard + `/health/live` & `/health/ready` |
| **Visual Edge Console** | Zero-build HTML5 Canvas 2D console (`web/`) with real-time bounding-box rendering, animated barrier arm, sub-50ms stage budget bar, offline WAL toggle, and L1 Policy Manager |
| **Automated Testing & Quality Gates** | **180 / 180 passing tests** (`140` unit + `40` integration, system, acceptance, chaos, NFR, contract, regression, maintenance) tagged with ISTQB traits (`TestLevel`, `TestType`, `TestTechnique`) + Cobertura CI coverage + `BenchmarkDotNet` + `k6` |

---

## Table of Contents

<details open>
<summary><b>Click to expand / collapse full table of contents</b></summary>

### Part I: Strategic Architecture & Domain Foundations
- [1. Overview](#1-overview)
- [2. Core Capabilities](#2-core-capabilities)
- [3. System Architecture](#3-system-architecture)
- [4. Clean Architecture](#4-clean-architecture)
- [5. Domain Model](#5-domain-model)
- [6. Business Rules & Consistency](#6-business-rules--consistency)
- [7. SQLite WAL & Edge Persistence](#7-sqlite-wal--edge-persistence)
- [8. Concurrency Control & Low-GC Engineering](#8-concurrency-control--low-gc-engineering)

### Part II: Inference Pipeline, Offline Sync & Resilience
- [9. Embedded ONNX Runtime & Synthetic Fallback](#9-embedded-onnx-runtime--synthetic-fallback)
- [10. Transactional Outbox & Atomic Claim Lease](#10-transactional-outbox--atomic-claim-lease)
- [11. Integration Events & ParkMesh Adapter](#11-integration-events--parkmesh-adapter)
- [12. Delivery Semantics & Idempotency](#12-delivery-semantics--idempotency)
- [13. Retry Policy & Dead Letter Queue (DLQ)](#13-retry-policy--dead-letter-queue-dlq)
- [14. Failure Scenarios Matrix](#14-failure-scenarios-matrix)

### Part III: API Surface, Security, Streaming & Observability
- [15. REST API Endpoints Inventory & Live SSE Catalog](#15-rest-api-endpoints-inventory--live-sse-catalog)
- [16. Error Handling & ProblemDetails (RFC 9457)](#16-error-handling--problemdetails-rfc-9457)
- [17. Security, Zero-Trust Read Auth & Runtime Defense](#17-security-zero-trust-read-auth--runtime-defense)
- [18. Observability, OpenTelemetry, Prometheus & Grafana](#18-observability-opentelemetry-prometheus--grafana)
- [19. Zero-Build Visual Edge Console (`web/`)](#19-zero-build-visual-edge-console-web)
- [20. Project Structure](#20-project-structure)

### Part IV: Quality Gates, Operations, Benchmarks & SRE
- [21. Automated Testing Strategy (ISTQB Matrix)](#21-automated-testing-strategy-istqb-matrix)
- [22. Containerized Environment (Docker & Compose)](#22-containerized-environment-docker--compose)
- [23. Technology Stack](#23-technology-stack)
- [24. Getting Started](#24-getting-started)
- [25. Configuration & Environment Variables](#25-configuration--environment-variables)
- [26. Architectural Decisions & Deliberate Scope](#26-architectural-decisions--deliberate-scope)
- [27. End-to-End Reliability Model](#27-end-to-end-reliability-model)
- [28. Architecture Decision Records (ADRs)](#28-architecture-decision-records-adrs)
- [29. Operational SRE Runbooks](#29-operational-sre-runbooks)
- [30. Service Level Objectives (SLOs) & Error Budgets](#30-service-level-objectives-slos--error-budgets)
- [31. Empirical Benchmarks (`BenchmarkDotNet` & `k6` Load Suite)](#31-empirical-benchmarks-benchmarkdotnet--k6-load-suite)
- [32. Roadmap](#32-roadmap)
- [33. Author](#33-author)

</details>

---

## 1. Overview

**GateSight** is an offline-first edge ANPR/LPR (Automatic Number Plate Recognition) barrier and lane-control engine engineered to deliver deterministic **sub-50ms** access decisions under intermittent WAN connectivity, camera bursts, and noisy optical conditions.

Physical parking barriers, commercial fleet gates, and logistics checkpoints cannot tolerate cloud-style latency spikes or synchronous remote dependencies:

1. **Network Dependency on the Critical Path:** Calling a remote backend synchronously before raising a barrier stalls vehicle lanes during fiber cuts, DNS hiccups, or upstream HTTP 503 degradation.
2. **Single-Frame Optical False Negatives:** Motion blur, headlight glare, and oblique camera angles misread visually ambiguous characters (`ABC1D28` instead of `ABC1D23`, `4BC1D23` instead of `ABC1D23`) and wrongly trap authorized drivers.
3. **GC Pause Tail Latency at 15–30 FPS:** Naive per-frame `byte[]`, `float[]`, and `string` allocations push buffers onto the .NET Large Object Heap (LOH, threshold `85,000 B`) and trigger unpredictable Gen2 stop-the-world pauses.
4. **Audit & Sync Loss Across Outages:** Volatile in-memory queues silently drop passage audits and downstream billing/allocation events if edge host power cycles while offline.

GateSight resolves all four failure modes inside a single self-contained `.NET 10` edge process backed by lock-free L1 reads, pooled zero-LOH memory buffers, multi-frame weighted consensus, and atomic SQLite `WAL` persistence.

---

## 2. Core Capabilities

### Plate Grammar & OCR Recovery (`GateSight.Domain.Plates`)
- Validates Brazilian **Mercosul (`LLLNLNN`)** and **Legacy (`LLLNNNN`)** plates strictly over `ReadOnlySpan<char>`.
- Recovers single-frame OCR glyph confusions (`0↔O`, `8↔B`, `1↔I`, `5↔S`, `2↔Z`, `4↔A`, `6↔G`) while keeping format-defining position 4 immutable.

### Multi-Frame Sliding Consensus (`GateSight.Domain.Consensus`)
- Aggregates observations over a `450 ms` sliding window per `gateId` with confidence-weighted voting (`MinVotesRequired = 3`, `MinWeightedScore = 2.40`).
- Short-circuits via **2-frame consecutive fast-track** when confidence reaches `>= 0.97`, guards against exact-score runner-up ties, and clamps camera clock skew (`MaxClockSkewMs = 2000`).

### Lock-Free L1 Policy Management (`GateSight.Storage.Cache`)
- Holds active `Authorized`, `Vip`, and `Blacklisted` rules (with `VehicleType`, `OwnerLabel`, and optional `ValidUntilUtc`) in an immutable `FrozenDictionary<string, PlatePolicy>`.
- Supports single-plate upserts (`PUT /api/policies/{plate}`), transactional batch sync up to 5,000 policies (`POST /api/policies/bulk`), and linearizable L2→L1 updates via `PolicySyncGate`.

### Anti-Passback & Access Engine (`GateSight.Domain.Policies` & `Decisions`)
- Enforces configurable `StrictWhitelistOnly` vs. `OpenVisitorAllowed` lane policies (blacklisted plates remain blocked in both modes).
- Prevents duplicate barrier actuations and audit flooding while a vehicle sits on an inductive loop (`15 s` per-`(GateId, Plate)` cooldown via `AntiPassbackGuard`).

### Offline-First SQLite WAL & `ParkMesh` Sync (`GateSight.Storage` & `Application.Sync`)
- Commits `gate_passages` and `outbox_events` in one atomic SQLite `WAL` transaction (`SqliteEdgeStore`).
- Drains events asynchronously via `OutboxSyncWorker` to `LocalSinkTarget` or `ParkMeshAllocationSyncTarget` with deterministic `Idempotency-Key`, lease claiming, exponential backoff, DLQ replay, and WAL retention cleanup.

### Zero-Build Visual Edge Simulator (`web/`)
- Ships an embedded HTML5 Canvas 2D operator console served directly at `/` featuring live bounding boxes, raw vs. corrected OCR telemetry, animated barrier arm, latency stage breakdown bar, offline fault toggle, and L1 Policy Manager.

---

## 3. System Architecture

```mermaid
flowchart LR
    Cam["Camera / Synthetic Burst"] -->|"16 MB max body"| Ch["BoundedChannel (DropOldest, cap=16)"]
    Ch --> Pre["RgbToTensorPreprocessor (ArrayPool&lt;float&gt;)"]
    Pre --> Inf{"ONNX Runtime / Synthetic Engine"}
    Inf -->|"Raw OCR + BBox"| Norm["MercosulPlateNormalizer (ReadOnlySpan)"]
    Norm --> Cons["MultiFrameConsensusAggregator (450ms Window)"]
    Cons -->|"ConsensusReached"| Dec["GateDecisionEngine (64-Stripe Lock)"]
    Cache["FrozenPolicyCache (L1 FrozenDictionary)"] -.->|"Volatile.Read / 0 B"| Dec
    Dec -->|"ActuateAsync"| Bar["IBarrierActuator (Closed / Open / Denied)"]
    Dec -->|"Single ACID TX"| Wal[("SQLite WAL (passages + outbox + .db.lock)")]
    Wal -->|"Atomic 30s Lease Claim"| Sync["OutboxSyncWorker (Backoff + Jitter)"]
    Sync -.->|"Online + ParkMesh Mode"| Target["ParkMesh API / LocalSink"]
    Dec -.->|"header-auth fetch SSE"| Web["Visual Edge Console (web/)"]
    Metrics["OpenTelemetry Meter + Tracing"] -.-> Prom["Prometheus /metrics + Grafana"]
```

---

## 4. Clean Architecture

GateSight separates business invariants from hardware/runtime adapters across five strictly layered projects:

```mermaid
flowchart TB
    Edge["GateSight.Edge.Api (Minimal APIs, Workers, RateLimiter, SSE, ParkMesh Adapter)"]
    App["GateSight.Application (Pipeline, BoundedChannel, OutboxSyncService, Metrics)"]
    Inf["GateSight.Inference (ArrayPool Preprocessor, Span NMS, CTC Decoder, ONNX & Synthetic)"]
    Sto["GateSight.Storage (FrozenPolicyCache L1, SqliteEdgeStore WAL, SchemaInitializer)"]
    Dom["GateSight.Domain (Zero Dependencies: Plates, Consensus, AntiPassback, Decisions, Events)"]

    Edge --> App
    Edge --> Inf
    Edge --> Sto
    App --> Dom
    Inf --> App
    Inf --> Dom
    Sto --> App
    Sto --> Dom
```

- **`GateSight.Domain`:** Zero external NuGet packages. Houses value objects, Mercosul/Legacy normalization, sliding-window consensus, anti-passback guard, decision engine, and immutable domain events.
- **`GateSight.Application`:** Defines ports (`IAnprEngine`, `IPolicyCache`, `IEdgeStorage`, `IBarrierActuator`, `ISyncTarget`), orchestrates the processing pipeline, bounded backpressure channel, retry policy, OpenTelemetry instruments, and outbox draining.
- **`GateSight.Inference`:** Implements NCHW preprocessing (`ArrayPool<float>`), in-place NMS (`Span<Detection>`), greedy CTC decoding, pooled `OnnxSessionPool` + `OnnxAnprEngine`, deterministic `SyntheticPlateFrameGenerator` (`ArrayPool<byte>`), and native `Rgb24PngEncoder`.
- **`GateSight.Storage`:** Implements lock-free `FrozenPolicyCache`, exclusive OS `.db.lock` guarding, WAL SQLite initialization, atomic `passage + outbox` persistence, outbox lease claiming, and WAL retention checkpoints.
- **`GateSight.Edge.Api`:** Exposes RFC 9457 Minimal APIs, constant-time `X-Api-Key` guards, payload/rate limiters, background workers (`EdgeBootstrapHostedService`, `FrameConsumerWorker`, `OutboxSyncWorker`, `EdgeRetentionWorker`), SSE hub, OpenAPI, Prometheus, OTLP tracing, and `web/` static console.

---

## 5. Domain Model

| Component | Kind | Core Responsibility | Key Invariants |
|---|---|---|---|
| `LicensePlate` / `MercosulPlateNormalizer` | Value Object / Normalizer | Validates and canonicalizes `LLLNLNN` / `LLLNNNN` plates | Position 4 is never mutated; max 2 OCR corrections (`-0.03` penalty each); `0 B` on invalid/span paths |
| `MultiFrameConsensusAggregator` | Domain Coordinator | Accumulates weighted votes inside `450 ms` per-gate sliding window | Clamps timestamps beyond `now + MaxClockSkewMs`; evicts least active gate at `MaxTrackedGates = 64`; rejects exact ties |
| `PlatePolicy` | Entity / L1 Record | Authorization rule (`Authorized`, `Vip`, `Blacklisted`) + `VehicleType` + expiry | Optional `ValidUntilUtc`; monotonically versioned in SQLite (`RETURNING version`) |
| `AntiPassbackGuard` | Domain Guard | Debounces repeated reads for `(GateId, Plate)` within `15 s` | Bounded at `4,096` entries; auto-purges expired entries every 64 writes |
| `GateDecisionEngine` | Domain Service | Produces deterministic `GateDecision` (`Allow`, `DenyBlacklisted`, `DenyUnknown`, `DebounceIgnored`) | Serialized per gate via fixed 64-stripe lock array (`0 B` per-gate allocation) |
| `VehicleAdmittedEvent` / `VehicleDeniedEvent` | Integration Events | Immutable JSON payloads persisted inside `outbox_events` | Versioned with `Guid.CreateVersion7` and `GateId:PassageId` idempotency key |

```mermaid
stateDiagram-v2
    [*] --> Pending: Frame Valid & Confidence >= 0.65
    [*] --> DroppedInvalid: Invalid Grammar or > 2 Corrections
    [*] --> DroppedLowConfidence: Raw Confidence Too Low or NaN
    Pending --> Reached: 2 Consecutive Frames >= 0.97 (Fast-Track)
    Pending --> Reached: Votes >= 3 & WeightedScore >= 2.40 (No Tie)
    Reached --> DebounceIgnored: Active Cooldown in AntiPassbackGuard
    Reached --> DenyBlacklisted: Rule == Blacklisted
    Reached --> Allow: Authorized / VIP / OpenVisitorMode
    Reached --> DenyUnknown: StrictWhitelistOnly & Missing/Expired Policy
```

---

## 6. Business Rules & Consistency

1. **Positional OCR Disambiguation Table:**
   - **Positions `0–2` (Letters):** `0→O`, `1→I`, `2→Z`, `4→A`, `5→S`, `6→G`, `8→B`.
   - **Position `3`, `5–6` (Digits):** `O/Q/D→0`, `I/L→1`, `Z→2`, `A→4`, `S→5`, `G→6`, `T→7`, `B→8`.
   - **Position `4` (Format Discriminator):** Immutable (`A–Z` → `PlateFormat.Mercosul`, `0–9` → `PlateFormat.Legacy`), verified by regression test `REG01`.
2. **Tie & Clock-Skew Protection:** If top two candidates share identical `WeightedScore` (within `1e-9`) and `Votes`, consensus remains `Pending` until a tie-breaker frame arrives. Future timestamps beyond `wallNow + MaxClockSkewMs (2000 ms)` clamp to wall clock so skewed camera clocks cannot blind a lane.
3. **Physical Fail-Open vs. Audit-First Actuation (`Gate:RequireAuditBeforeOpen`):**
   - `false` *(default)*: Opens the barrier immediately after decision, then commits `gate_passages + outbox_events` to SQLite WAL (~`0.12 ms`) so drivers are never trapped if flash media fails.
   - `true`: Commits durable audit + outbox first, aborting barrier actuation if persistence fails (verified in `REG04`).
4. **Debounce Non-Persistence:** `DebounceIgnored` decisions neither re-pulse the barrier nor pollute `gate_passages` or `outbox_events`.

---

## 7. SQLite WAL & Edge Persistence

GateSight initializes disk-backed SQLite once at startup via `SqliteConnectionFactory` and `SchemaInitializer`:

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -16000;
```

### Physical Schema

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

- **Dedicated Writer Discipline (`ADR-008`):** `SqliteEdgeStore` keeps one open `_writerConnection` serialized by `SemaphoreSlim(1, 1)` for zero per-write WAL setup overhead, while concurrent read queries open lightweight WAL connections.
- **Exact Persisted Commit Latency:** `RecordPassageAndOutboxAsync` measures wall-clock transaction commit duration (`Stopwatch.GetTimestamp`) and persists full `total_latency_ms` (`Preprocess + Detect + OCR + Decision + SqliteCommitMs`) so historical `/api/gate/passages` telemetry matches live SSE events (`REG03`).
- **Retention & WAL Checkpoint (`EdgeRetentionWorker`):** Periodically purges `Sent` outbox rows older than `SentOutboxRetentionDays` (`7`), purges passages older than `PassageRetentionDays` (`30`), and executes `PRAGMA wal_checkpoint(TRUNCATE)` (`MAINT03`).

---

## 8. Concurrency Control & Low-GC Engineering

- **Zero-LOH Frame Ingestion (`GateEndpoints` & `SyntheticPlateFrameGenerator`):** Raw base64 RGB24 payloads decode directly into `ArrayPool<byte>.Shared` via `Convert.TryFromBase64Chars` (`FrameEnvelope.IsPooledBuffer = true`), avoiding `172,800 B` LOH allocations and returning buffers deterministically in `finally`, `DropOldest` eviction, or `FrameConsumerWorker` shutdown.
- **Lock-Free L1 + Serialized L2↔L1 Sync:** `FrozenPolicyCache` executes hot-path lookups with `Volatile.Read` (`GetAlternateLookup<ReadOnlySpan<char>>()` allocates `0 B`), while administrative mutations (`POST /bulk`, `PUT`, `DELETE`) acquire `PolicySyncGate` and validate monotonic `version` from SQLite `RETURNING version`.
- **Bounded Memory Ceilings:** `MultiFrameConsensusAggregator` caps tracked gates at `64`; `GateDecisionEngine` uses a static `Lock[64]` stripe array (`0 B` allocation); `AntiPassbackGuard` caps entries at `4,096`; `FrameIngestionChannel` caps queued frames at `16` (`DropOldest`).
- **Exclusive Single-Process Lock:** `SqliteEdgeStore.InitializeAsync` opens `<db>.lock` with `FileShare.None` and `FileOptions.DeleteOnClose`, preventing two OS processes from corrupting or splitting state over the same SQLite database (`REG05`).
- **Atomic ONNX Pool Lifecycle:** `OnnxSessionPool` uses lock-free reference counting (`TryRetain` / `ReleaseRef`) so `Dispose()` waits for in-flight `InferenceSession.Run` calls before releasing native C++ handles and cleans up partially constructed pools on startup exceptions.

---

## 9. Embedded ONNX Runtime & Synthetic Fallback

| Mode | Trigger (`Inference:Provider`) | Execution Path |
|---|---|---|
| **Embedded ONNX** | `"Onnx"` or (`"Auto"` when `models/plate-detector.onnx` and `models/plate-ocr.onnx` exist) | Pooled `InferenceSession` (`ORT_ENABLE_ALL`, `ORT_SEQUENTIAL`), `ArrayPool<float>` NCHW tensors, `NonMaxSuppression.FilterInPlace` (`Span<Detection>`), `CtcGreedyDecoder` (`stackalloc`, `long` index math, NaN/Infinity guard), mandatory `OnnxWarmupHostedService` startup runs |
| **Deterministic Synthetic Fallback** | `"Synthetic"` or (`"Auto"` without local `.onnx` files) | `SyntheticPlateFrameGenerator` (`ArrayPool<byte>` + `Rgb24PngEncoder`) + `DeterministicAnprEngine` running the exact same NCHW tensor preprocessing, NMS, normalization, consensus, and SQLite WAL pipeline |

Real `Microsoft.ML.OnnxRuntime` execution is verified continuously in CI using minimal ONNX protobuf graphs built dynamically in memory (`MinimalOnnxModelBuilder` + `OnnxRuntimeInferenceTests`).

---

## 10. Transactional Outbox & Atomic Claim Lease

Every admitted or denied passage writes its audit row and integration event inside one SQLite `WAL` transaction:

1. **Atomic Write:** `INSERT INTO gate_passages ...` + `INSERT INTO outbox_events ...` (`COMMIT` or full rollback verified by `REG02`).
2. **Atomic Claim Lease (`GetDueOutboxMessagesAsync`):** Acquires `_writeLock`, selects due `Pending` rows (`next_attempt_utc <= $now`), and updates `next_attempt_utc = utcNow + 30s` inside the same transaction so concurrent claimers never receive overlapping batches (`REG05`).
3. **Offline Zero-Churn Optimization:** When `NetworkFaultToggle.IsOfflineSimulated` is `true`, `OutboxSyncWorker` suspends DB polling and `OutboxSyncService` defers events to `MaxDelay` (`30 s`) without incrementing `attempt_count` (`CONF03`). Reconnecting resets `next_attempt_utc` to `now` and signals `SemaphoreSlim` immediately.

---

## 11. Integration Events & `ParkMesh` Adapter

By default GateSight runs fully standalone (`Sync:Target = "LocalSink"`). Setting `Sync:Target = "ParkMesh"` forwards `VehicleAdmitted` events through `ParkMeshAllocationSyncTarget` (backed by `IHttpClientFactory`, avoiding captive HTTP handlers):

- **Endpoint:** `POST {BaseUrl}/api/parking/allocations`
- **Headers:** `X-Tenant-Id`, `Idempotency-Key` (`{GateId}:{PassageId}`), optional `X-Api-Key`
- **Payload:**

```json
{
  "gateId": "GATE-N1",
  "vehicleSessionId": "GS-ABC1D23-019a2f3e",
  "vehicleType": "EV",
  "leaseSeconds": 90
}
```

- **Status Semantics:** `2xx` and `409 Conflict` mark the outbox row `Sent`; `408`, `429`, `5xx`, timeouts, and `HttpRequestException` trigger exponential retry; other `4xx` or malformed payloads transition immediately to `DeadLetter`. `VehicleDenied` events stay audited locally without allocating a bay.

---

## 12. Delivery Semantics & Idempotency

- **Delivery Guarantee:** **Bounded at-least-once delivery** up to `MaxAttempts = 10` per message (`Guid.CreateVersion7` time-ordered event IDs).
- **Idempotency Surface:** Unique `idempotency_key` (`{GateId}:{PassageId:D}`) indexed in SQLite and propagated as the HTTP `Idempotency-Key` header alongside deterministic `vehicleSessionId` (`GS-{Plate}-{EventId[..8]}`).

---

## 13. Retry Policy & Dead Letter Queue (DLQ)

`SyncRetryPolicy` computes bounded exponential delays with `±20%` jitter:

- **Schedule:** Attempt 1 = `1 s` → Attempt 2 = `2 s` → Attempt 3 = `4 s` → Attempt 4 = `8 s` → Attempt 5 = `16 s` → Attempt 6+ = capped at `30 s` (`MaxDelay`).
- **Terminal DLQ Isolation:** Exhausting `MaxAttempts` or receiving a non-retryable downstream error marks `status = 'DeadLetter'` with `last_error` preserved for operator triage.
- **Operator Replay:** Calling `POST /api/sync/dead-letter/replay` resets all `DeadLetter` rows back to `Pending` (`attempt_count = 0`) and wakes `OutboxSyncWorker` immediately (`MAINT02`).

---

## 14. Failure Scenarios Matrix

| Failure Scenario | System Behavior | Verified Guarantee |
|---|---|---|
| **Total WAN Outage** | L1 `FrozenDictionary` decides in `< 50 ms`; SQLite WAL stores passages + `Pending` outbox; `OutboxSyncWorker` pauses polling | Zero barrier stalls & zero offline disk churn |
| **Power Loss Mid-Outage** | WAL `COMMIT` persists on disk; `<db>.lock` clears on OS process exit; startup drains all pending outbox rows | Zero lost confirmed events |
| **Skewed Future Camera Clock** | `MultiFrameConsensusAggregator` clamps timestamps beyond `now + 2000 ms` to wall clock | Lane never freezes waiting for future clock catch-up |
| **Downstream HTTP 503 / 429 / Timeout** | Isolated off critical path; retries with identical `Idempotency-Key` and jittered backoff | Zero duplicate allocations (`409` treated as success) |
| **Camera Burst Flood (`> 16` queued)** | `BoundedChannel(DropOldest)` evicts stale frames, immediately calls `ReleaseBuffer()`, increments drop counter | Bounded RAM & fresh frames prioritized |
| **Accidental Second Edge Instance** | `<db>.lock` (`FileShare.None`) rejects second host with `IOException` on `InitializeAsync` | Zero SQLite split-brain (`REG05`) |
| **Giant HTTP Payload / Integer Overflow** | Body middleware enforces `512 KB` / `2 MB` / `16 MB` → `413`; dimension guard uses `long` + `4096×4096` cap → `400` | Immune to parser amplification & LOH DoS |
| **API Flood / Brute Force** | `TokenBucketRateLimiter` returns `429` + `Retry-After` while exempting `/health/*` & `/metrics` | Orchestrator probes never fail during traffic spikes |
| **Flash Failure Under Strict Audit Mode** | `Gate:RequireAuditBeforeOpen = true` throws before `IBarrierActuator.ActuateAsync` | Zero un-audited gate openings (`REG04`) |

---

## 15. REST API Endpoints Inventory & Live SSE Catalog

### REST API Surface

| Method | Route | Auth Filter | Body Cap | Description | Responses |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `POST` | `/api/gate/frames` | `X-Api-Key` | `16 MB` | Synchronous single-frame RGB24 / synthetic ANPR evaluation | `200`/`400`/`401`/`413`/`429` |
| `POST` | `/api/gate/frames/async` | `X-Api-Key` | `16 MB` | Enqueues frame into `BoundedChannel(DropOldest)` | `202`/`400`/`401`/`413`/`503` |
| `POST` | `/api/gate/simulate/vehicle` | `X-Api-Key` | `512 KB` | Generates and processes an `N`-frame vehicle burst | `200`/`400`/`401`/`413`/`429` |
| `POST` | `/api/gate/simulate/burst` | `X-Api-Key` | `512 KB` | Sequential mixed burst (`1..30` vehicles) | `200`/`400`/`401`/`413`/`429` |
| `GET` | `/api/gate/state` | Optional Read | — | Provider, barrier state, outbox counts, recent passages, rolling P50/P95/P99 | `200`/`401` |
| `GET` | `/api/gate/passages?limit=50` | Optional Read | — | Persisted audit log from SQLite WAL (`1..500`) | `200`/`401` |
| `GET` | `/api/gate/stream` | Optional Read | — | Live SSE event stream (`text/event-stream`, header auth only) | `200`/`401` |
| `GET` | `/api/policies` | Optional Read | — | Lists L1 `FrozenPolicyCache` snapshot items & version | `200`/`401` |
| `POST` | `/api/policies/bulk` | `X-Api-Key` | `2 MB` | Single-TX SQLite batch upsert (up to `5,000` rules) + atomic L1 swap | `200`/`400`/`401`/`413` |
| `PUT` | `/api/policies/{plate}` | `X-Api-Key` | `512 KB` | Upserts normalized policy (`RETURNING version`) + atomic L1 update | `200`/`400`/`401`/`413` |
| `DELETE` | `/api/policies/{plate}` | `X-Api-Key` | — | Normalized deletion across SQLite WAL & L1 snapshot | `204`/`401`/`404` |
| `POST` | `/api/sync/network-mode` | `X-Api-Key` | `512 KB` | Toggles simulated outage (`{"offline": true\|false}`) & drains on reconnect | `200`/`401` |
| `GET` | `/api/sync/outbox?limit=50` | Optional Read | — | Returns outbox counts (`pending`, `sent`, `deadLetter`) and items | `200`/`401` |
| `POST` | `/api/sync/drain` | `X-Api-Key` | `512 KB` | Resets pending timestamps & wakes `OutboxSyncWorker` immediately | `202`/`401` |
| `POST` | `/api/sync/dead-letter/replay` | `X-Api-Key` | `512 KB` | Re-queues all `DeadLetter` events back to `Pending` | `200`/`401` |
| `GET` | `/metrics` \| `/openapi/v1.json` \| `/health/live` \| `/health/ready` | Exempt | — | Prometheus metrics, OpenAPI v1 JSON, liveness & readiness (`WAL` + warmup) | `200`/`503` |

### Quick API Examples

```bash
# 1. Simulate a noisy Mercosul vehicle passage (blur + OCR confusion recovery)
curl -X POST http://localhost:5250/api/gate/simulate/vehicle \
  -H "Content-Type: application/json" \
  -d '{"gateId":"GATE-N1","plate":"ABC1D23","frameCount":4,"injectBlurryFrames":1,"injectOcrConfusion":true}'

# 2. Bulk upsert fleet policies atomically in one WAL transaction + L1 swap
curl -X POST http://localhost:5250/api/policies/bulk \
  -H "Content-Type: application/json" -H "X-Api-Key: your-secret" \
  -d '{"items":[{"plate":"FLE1A23","accessRule":"Authorized","vehicleType":"EV","ownerLabel":"Fleet #1"}]}'
```

### Live SSE Catalog (`/api/gate/stream`)

| Event Name | Payload Fields | Purpose |
|---|---|---|
| `frame.processed` | `gateId, frameIndex, rawOcr, normalizedPlate, plateFormat, correctionCount, confidence, bbox, imageDataUrl, timingsMs` | Canvas frame + bounding box + raw vs. corrected OCR strip |
| `consensus.updated` | `gateId, status, winningPlate, isFastTrack, candidates[]` | Real-time sliding-window vote bars |
| `gate.decision` | `passageId, gateId, plate, plateFormat, vehicleType, decision, reason, barrierState, barrierOpened, offlineMode, confidence, votesCount, totalLatencyMs, decidedAtUtc` | Barrier arm animation + live audit row |
| `sync.state` | `offlineSimulated, pendingCount, sentCount, deadLetterCount, targetMode` | Online/offline status & outbox counters |
| `metrics.tick` | `p50Ms, p95Ms, p99Ms, stageAveragesMs, framesProcessed, totalAllowed, totalDenied, totalDebounced, totalCorrections` | Rolling KPI cards & sub-50ms stage budget bar |

---

## 16. Error Handling & ProblemDetails (RFC 9457)

All error responses (`400`, `401`, `404`, `413`, `429`, `503`) emit strict `application/problem+json` with `traceId` and zero SQL/stack-trace leakage:

```json
{
  "type": "https://gatesight.edge/errors/rate-limit-exceeded",
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Edge API rate limit exceeded.",
  "traceId": "0HN9A7B2C1D4E:00000001"
}
```

---

## 17. Security, Zero-Trust Read Auth & Runtime Defense

1. **Constant-Time API Key Validation:** `ApiKeyEndpointFilter` validates `X-Api-Key` via `CryptographicOperations.FixedTimeEquals` on all mutating/actuation routes when `Security:ApiKey` is set.
2. **Optional Zero-Trust Read & SSE Protection (`Security:ProtectReadEndpoints`):** Protects `GET /api/gate/*`, `GET /api/policies`, and `GET /api/sync/outbox` against unauthorized plate/PII inspection (LGPD). Query-string secrets (`?api_key=`) are strictly rejected; the browser console uses a header-authenticated `fetch` + `ReadableStream` SSE client instead of `EventSource`.
3. **Stored XSS Prevention:** `web/app.js` sanitizes every dynamic string (`plate`, `ownerLabel`, `decision`, `accessRule`) through `escapeHtml()` before DOM insertion, complemented by backend `OwnerLabel <= 128` length limits.
4. **Payload & Rate Abuse Protection:** Kestrel `16 MB` ceiling, per-route request body middleware (`512 KB` / `2 MB` / `16 MB` → `413`), `Int32` overflow-safe frame validation (`4096×4096` max), ASCII-constrained `GateId` (`<= 64` chars), and `TokenBucketRateLimiter` (`300 req/s` → `429` + `Retry-After`).

---

## 18. Observability, OpenTelemetry, Prometheus & Grafana

### Prometheus Series (`/metrics`)

| Metric Name | Type | Bounded Labels | Description |
|---|---|---|---|
| `gatesight_pipeline_stage_duration_ms` | Histogram | `stage` (`preprocess`, `detect`, `ocr`, `decision`, `sqlite_commit`) | Stage latency distribution in ms |
| `gatesight_pipeline_total_duration_ms` | Histogram | `provider`, `decision` | End-to-end edge processing latency in ms |
| `gatesight_decisions_total` | Counter | `gate_id` *(capped at 64 + `"other"`)*, `outcome`, `offline_mode` | Cumulative access decisions |
| `gatesight_frames_dropped_total` | Counter | `reason` (`backpressure`, `invalid_plate`, `low_confidence`) | Dropped frame counters |
| `gatesight_ocr_corrections_total` | Counter | `format` (`mercosul`, `legacy`) | Frames recovered by positional OCR |
| `gatesight_outbox_sync_attempts_total` | Counter | `target`, `result` | Sync outcomes (`success`, `retry`, `dead_letter`) |
| `gatesight_outbox_pending` | Gauge | — | Current queued outbox rows |

- **Distributed Tracing:** `GateSightTelemetry.ActivitySource` (`"GateSight.Tracing"`) emits `gate.process_frame` spans with `gate.id`, `anpr.provider`, `consensus.status`, `offline.mode`, `pipeline.total_ms`, and `decision.*` tags (exported via OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is configured).
- **Grafana Provisioning:** `deploy/grafana-dashboard.json` renders P50/P95/P99 latency, per-stage P95 breakdown, decision throughput, outbox pending count, OCR recoveries, and frame drops out of the box.

---

## 19. Zero-Build Visual Edge Console (`web/`)

Served directly by `GateSight.Edge.Api` at `http://localhost:5250/` with zero Node/bundler dependencies:
- **Camera Viewport & Actuator (`gate-canvas.js`):** Renders frames, color-coded ROI bounding boxes, OCR confidence tags, and animated barrier arm (`CLOSED` / `OPEN` / `DENIED`).
- **Live Consensus & Controls:** Sliding-window candidate progress bars + one-click Authorized, Blacklisted, Blur+OCR Confusion, Anti-Passback (`2×`), 10-Vehicle Burst, Async Channel (`202`), Custom Plate, and Offline WAL toggle.
- **Latency Budget & Audit Panels:** Real-time rolling P50/P95/P99 cards, stacked sub-50ms stage bar, `Pending / Sent / DLQ` outbox counters, L1 Policy Manager (`Snapshot v#`), and header-based `X-Api-Key` session input (`sessionStorage`).

---

## 20. Project Structure

```text
GateSight.sln
├── .github/workflows/ci.yml         # Release build + Unit/Integration tests + XPlat Cobertura coverage
├── Dockerfile                       # Multi-stage .NET 10 container running as non-root `app` user
├── docker-compose.yml               # Default edge node + `observability` (Prometheus/Grafana) + `loadtest` (k6) profiles
├── deploy/                          # Prometheus scrape config & pre-provisioned Grafana dashboard
├── docs/                            # Architecture, Domain, Storage, API Contracts, ADRs (001-010), Testing Matrix, Benchmarks
├── models/                          # Drop-in directory for local detector & CTC OCR `.onnx` weights
├── src/
│   ├── GateSight.Domain/            # Zero-dependency domain core
│   ├── GateSight.Application/       # Ports, pipeline, BoundedChannel, outbox sync, OTEL metrics/tracing
│   ├── GateSight.Inference/         # ArrayPool NCHW preprocessor, Span NMS, CTC decoder, ONNX & Synthetic engines
│   ├── GateSight.Storage/           # FrozenPolicyCache (L1) & SqliteEdgeStore (WAL, .db.lock, lease claim)
│   └── GateSight.Edge.Api/          # Minimal APIs, rate/body limits, workers, SSE hub & ParkMesh adapter
├── web/                             # Zero-build Canvas 2D simulator + header-auth fetch SSE client
└── tests/
    ├── GateSight.UnitTests/         # 140 tests (Unit, ONNX Runtime, Black-Box EP/BVA/DT/State, White-Box)
    ├── GateSight.IntegrationTests/  # 40 tests (Integration, System, Acceptance, Smoke, Contract, Chaos, NFR, Regression)
    ├── GateSight.Benchmarks/        # BenchmarkDotNet latency & allocation suite (16 benchmarks)
    └── k6/                          # k6 smoke, load, 40-VU spike, and offline-WAL chaos scripts
```

---

## 21. Automated Testing Strategy (ISTQB Matrix)

- **Total Automated .NET Tests:** **180 / 180 passing** (`0` failed, `0` skipped; `140` in `GateSight.UnitTests` + `40` in `GateSight.IntegrationTests`).
- **Measured Code Coverage Baseline (`coverlet.collector`, Cobertura XML):**
  - `GateSight.Storage`: **98.0% line / 91.2% branch**
  - `GateSight.Domain`: **94.0% line / 92.6% branch**
  - `GateSight.Application`: **92.2% line / 71.4% branch**
  - `GateSight.Inference`: **91.5% line / 72.8% branch** *(includes real `Microsoft.ML.OnnxRuntime` inference)*
  - `GateSight.Edge.Api`: **80.9% line / 54.5% branch**

Run any orthogonal ISTQB slice directly via xUnit traits (see [docs/TESTING-STRATEGY-AND-MATRIX.md](docs/TESTING-STRATEGY-AND-MATRIX.md)):

```bash
dotnet test GateSight.sln --filter "TestLevel=Unit"
dotnet test GateSight.sln --filter "TestLevel=Integration"
dotnet test GateSight.sln --filter "TestLevel=System"
dotnet test GateSight.sln --filter "TestLevel=Acceptance"
dotnet test GateSight.sln --filter "TestType=Smoke|TestType=Contract"
dotnet test GateSight.sln --filter "TestType=NonFunctional"
dotnet test GateSight.sln --filter "TestType=Confirmation|TestType=Regression|TestType=Maintenance"
dotnet test GateSight.sln --filter "TestTechnique=BlackBox"
dotnet test GateSight.sln --filter "TestTechnique=WhiteBox"
```

---

## 22. Containerized Environment (Docker & Compose)

```bash
# Edge Node + Visual Console (http://localhost:5250)
docker compose up --build

# Full Observability Stack (Edge :5250 + Prometheus :9090 + Grafana :3000)
docker compose --profile observability up --build

# Automated k6 Load Suite against containerized Edge API
docker compose --profile loadtest up --build
```

---

## 23. Technology Stack

| Layer | Technology |
|---|---|
| **Runtime & API** | .NET 10 (`net10.0`), C# 14, ASP.NET Core Minimal APIs, `System.Threading.RateLimiting`, `TimeProvider` |
| **Computer Vision & ML** | `Microsoft.ML.OnnxRuntime` (`1.23.0`), `System.Buffers.ArrayPool<T>`, `Span<T>`, native `ZLibStream` PNG encoder |
| **Persistence & Caching** | `Microsoft.Data.Sqlite` (`10.0.15`), SQLite `WAL` (`SQLitePCLRaw.lib.e_sqlite3 2.1.14`), `FrozenDictionary<string, T>` |
| **Observability** | `OpenTelemetry.Exporter.Prometheus.AspNetCore`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, Prometheus, Grafana |
| **Testing & Benchmarks** | xUnit (`2.9.3`), `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.Extensions.TimeProvider.Testing`, Coverlet, `BenchmarkDotNet 0.14.0`, `k6` |

---

## 24. Getting Started

```bash
# 1. Build entire solution in Release (TreatWarningsAsErrors=true)
dotnet build GateSight.sln -c Release

# 2. Run all 180 automated tests
dotnet test GateSight.sln -c Release --no-build

# 3. Start Edge API & Visual Simulator on http://localhost:5250
dotnet run --project src/GateSight.Edge.Api/GateSight.Edge.Api.csproj

# 4. Run BenchmarkDotNet stage & hot-path microbenchmarks
dotnet run --project tests/GateSight.Benchmarks/GateSight.Benchmarks.csproj -c Release -- --filter * --job short

# 5. Run k6 suites (with API running on :5250)
k6 run tests/k6/smoke.js
k6 run tests/k6/load.js
k6 run tests/k6/stress-and-spike.js
k6 run tests/k6/offline-chaos.js
```

---

## 25. Configuration & Environment Variables

| Variable / Key | Default | Purpose |
|---|---|---|
| `Storage__DatabasePath` | `data/gatesight-edge.db` | Disk path for SQLite WAL database & exclusive `.db.lock` |
| `Storage__EnforceSingleProcessLock` | `true` | Enforces OS-level `FileShare.None` lock preventing dual-process split-brain |
| `Storage__OutboxClaimLeaseSeconds` | `30` | Lease duration claimed atomically in `GetDueOutboxMessagesAsync` |
| `Storage__SeedDemoPolicies` | `true` | Seeds 6 sample policies on initial empty database boot |
| `Gate__Mode` | `StrictWhitelistOnly` | `StrictWhitelistOnly` or `OpenVisitorAllowed` |
| `Gate__AntiPassbackCooldownSeconds` | `15` | Per-`(GateId, Plate)` debounce window |
| `Gate__RequireAuditBeforeOpen` | `false` | `false` = fail-open traffic priority; `true` = require SQLite commit before relay pulse |
| `Consensus__WindowDurationMs` | `450` | Sliding voting window (`MaxClockSkewMs=2000`, `MaxTrackedGates=64`) |
| `Inference__Provider` | `Auto` | `Auto`, `Onnx`, or `Synthetic` (`DetectorModelPath` / `OcrModelPath`) |
| `Sync__Target` | `LocalSink` | `LocalSink` (standalone) or `ParkMesh` (`Sync__ParkMesh__BaseUrl`, `TenantId`) |
| `Security__ApiKey` | `""` | Enables constant-time `X-Api-Key` enforcement on mutating/actuation routes |
| `Security__ProtectReadEndpoints` | `false` | Extends header-only `X-Api-Key` auth to read & SSE endpoints (LGPD/Zero-Trust) |
| `Security__RateLimitPermitLimit` | `300` | Global TokenBucket permits per `RateLimitWindowSeconds` (`0` disables) |
| `Retention__SentOutboxRetentionDays` | `7` | Purges `Sent` outbox rows & runs `PRAGMA wal_checkpoint(TRUNCATE)` (`PassageRetentionDays=30`) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(unset)* | Enables OpenTelemetry OTLP distributed span export |

---

## 26. Architectural Decisions & Deliberate Scope

- **Why NOT Microservices / RabbitMQ / PostgreSQL at the Barrier?** Adding inter-process network serialization or heavy broker containers on local lane hardware breaks the sub-50ms P95 budget and shrinks MTBF during power/WAN outages (`ADR-001`, `ADR-002`).
- **Why NOT EF Core or MediatR on the Hot Path?** Reflection-heavy ORMs and mediator dispatch pipelines allocate per frame; raw `Microsoft.Data.Sqlite` parameterized commands and direct in-process calls keep commits at `~121 µs` and consensus+decision at `~444 ns`.
- **Why NOT Redis for L1 Policies?** `FrozenDictionary<string, PlatePolicy>` sits directly inside process L1 memory (`4.65 ns` lookup, `0 B` allocated) with zero socket round-trips and atomic `Interlocked.Exchange` swaps (`ADR-003`).
- **Why NOT `SixLabors.ImageSharp` for Synthetic Preview Encoding?** Eliminated commercial licensing constraints and historical CVEs by writing a 100-line zero-dependency `ZLibStream` + CRC32 `Rgb24PngEncoder`.

---

## 27. End-to-End Reliability Model

```mermaid
sequenceDiagram
    autonumber
    actor Vehicle as Vehicle at Barrier
    participant Pipe as GateProcessingPipeline
    participant Cache as FrozenPolicyCache (L1)
    participant Bar as IBarrierActuator
    participant DB as SQLite WAL (Disk)
    participant Sync as OutboxSyncWorker
    participant PM as ParkMesh / LocalSink

    Note over Vehicle,DB: Immediate Edge Consistency Boundary (< 50 ms)
    Vehicle->>Pipe: Multi-frame camera burst
    Pipe->>Cache: Lock-free Span lookup (0 B, ~11 ns)
    Pipe->>Bar: Pulse barrier actuator (when Fail-Open; or after DB commit if Strict)
    Pipe->>DB: BEGIN TX -> INSERT gate_passages + INSERT outbox_events -> COMMIT
    Note over Sync,PM: Eventual Downstream Consistency Boundary
    Sync->>DB: Atomic 30s claim lease (WHERE status='Pending' AND next_attempt_utc <= now)
    Sync->>PM: POST /api/parking/allocations (Header: Idempotency-Key)
    PM-->>Sync: HTTP 201 Created / 409 Conflict
    Sync->>DB: UPDATE outbox_events SET status = 'Sent'
```

---

## 28. Architecture Decision Records (ADRs)

Full rationale, rejected alternatives, and trade-offs are maintained in [docs/ADRS.md](docs/ADRS.md):

| ADR | Decision | Architectural Focus |
|---|---|---|
| [ADR-001](docs/ADRS.md#adr-001-single-node-edge-process-instead-of-microservices) | Single-Node Edge Process | Zero inter-process hop overhead under `< 50 ms` latency budget |
| [ADR-002](docs/ADRS.md#adr-002-disk-backed-sqlite-in-wal-mode-instead-of-memory) | Disk-Backed SQLite WAL | Power-cycle & restart survival during extended WAN outages |
| [ADR-003](docs/ADRS.md#adr-003-lock-free-frozendictionary-with-atomic-snapshot-swap-for-l1-policies) | Lock-Free `FrozenDictionary` L1 Cache | Nanosecond zero-allocation policy reads (`Volatile.Read`) + atomic swaps |
| [ADR-004](docs/ADRS.md#adr-004-multi-frame-consensus-with-positional-mercosul-ocr-correction) | Multi-Frame Consensus + Mercosul Rules | Defeats single-frame optical blur/confusion while preserving position-4 grammar |
| [ADR-005](docs/ADRS.md#adr-005-embedded-onnx-runtime-with-deterministic-synthetic-fallback) | Embedded ONNX + Synthetic Fallback | Runs identically with pluggable `.onnx` models or zero-setup synthetic frames |
| [ADR-006](docs/ADRS.md#adr-006-low-gc-hot-path-verified-empirically-with-benchmarkdotnet) | Low-GC Hot Path Verified via BenchmarkDotNet | `Span<T>`, `stackalloc`, `ArrayPool`, backed by `[MemoryDiagnoser]` measurements |
| [ADR-007](docs/ADRS.md#adr-007-optional-decoupled-parkmesh-integration-via-outbox-adapter) | Decoupled `ParkMesh` Outbox Adapter | Zero coupling + end-to-end idempotent allocation forwarding |
| [ADR-008](docs/ADRS.md#adr-008-dedicated-serialized-sqlite-wal-writer-and-bounded-dropoldest-frame-consumer) | Dedicated WAL Writer + `DropOldest` Channel | Eliminates per-write PRAGMA overhead & bounds camera burst RAM |
| [ADR-009](docs/ADRS.md#adr-009-configurable-fail-open-vs-strict-audit-first-actuation-and-zero-loh-frame-ingestion) | Fail-Open vs. Audit-First & Zero-LOH Pooling | Configurable safety ordering + `ArrayPool<byte>` base64 decoding + `PolicySyncGate` |
| [ADR-010](docs/ADRS.md#adr-010-header-only-fetch-sse-granular-requestrate-limits-and-single-process-db-lock--lease-claim) | Header-Only Fetch SSE, Limits & `.db.lock` | Eliminates URL secrets, adds `413`/`429` defense, OS DB lock, and atomic outbox lease |

---

## 29. Operational SRE Runbooks

| Incident / Symptom | Detection Signal | Mitigation Action |
|---|---|---|
| **Process Startup Blocked by `.db.lock`** | `IOException` referencing `<db>.lock` | Verify no orphaned `GateSight.Edge.Api` instance is holding the SQLite file; stop duplicate container/PID before restarting |
| **Extended WAN Outage / Outbox Backlog** | `gatesight_outbox_pending` rising; SSE `sync.state` offline | No gate impact (`SQLite WAL` absorbs writes); restore connectivity or call `POST /api/sync/network-mode {"offline": false}` / `/api/sync/drain` |
| **Events Accumulating in `DeadLetter`** | `deadLetterCount > 0` in `/api/sync/outbox` | Inspect `lastError` in outbox items, repair downstream `ParkMesh` schema/auth/network, then invoke `POST /api/sync/dead-letter/replay` |
| **ONNX Model Initialization Failure** | Startup exception in `OnnxSessionPool` | Verify `models/plate-detector.onnx` & `models/plate-ocr.onnx` integrity or switch `Inference:Provider=Synthetic` for immediate fallback |

---

## 30. Service Level Objectives (SLOs) & Error Budgets

| Service Flow | Service Level Indicator (SLI) | SLO Target | Guard Mechanism |
|---|---|---|---|
| **Edge Decision Latency** | End-to-end processing time per frame/burst (`stageTimingsMs.total`) | **P95 `< 50 ms`** (synthetic/ONNX pooled hot path) | `ArrayPool`, `FrozenDictionary`, dedicated SQLite WAL writer, `NonFunctionalQualityTests` SLA gate |
| **Offline Durability** | Confirmed passages preserved across outages & host restarts | **0% audit/outbox loss** | Single-transaction SQLite WAL + offline `attempt_count` preservation + `.db.lock` |
| **Host Stability Under Burst** | HTTP `5xx` / `SQLITE_BUSY` rate during concurrent lanes + L1 swaps | **0.00% `5xx`** | `BoundedChannel(DropOldest)`, 64-stripe locks, `TokenBucketRateLimiter` (`429`), payload caps (`413`) |

---

## 31. Empirical Benchmarks (`BenchmarkDotNet` & `k6` Load Suite)

### `BenchmarkDotNet v0.14.0` (`[MemoryDiagnoser]`, `.NET 10.0.11`, X64 RyuJIT AVX2, 10,000 L1 Policies)

Full report in [docs/BENCHMARKS-PHASE1.md](docs/BENCHMARKS-PHASE1.md):

| Benchmark | Mean | Gen0 | Allocated |
|---|---:|---:|---:|
| `Normalizer: Invalid short (target: 0 B)` | **3.15 ns** | — | **0 B** |
| `Normalizer: Invalid noise (target: 0 B)` | **8.29 ns** | — | **0 B** |
| `Normalizer: Span TryNormalize (target: 0 B)` | **12.47 ns** | — | **0 B** |
| `Normalizer: Valid Legacy clean` | **15.88 ns** | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul clean` | **16.60 ns** | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul + OCR correction` | **23.48 ns** | 0.0063 | **40 B** |
| `L1 FrozenPolicyCache lookup (10k policies, string hit)` | **4.65 ns** | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span hit)` | **11.46 ns** | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span miss)` | **12.17 ns** | — | **0 B** |
| `Hot Path: Span Normalize + L1 Policy Lookup (10k policies)` | **22.05 ns** | — | **0 B** |
| `GateDecisionEngine: Evaluate authorized plate` | **123.75 ns** | 0.0203 | **128 B** |
| `Consensus: 3-frame weighted quorum cycle` | **320.20 ns** | 0.0610 | **384 B** |
| `Postprocess: Span NonMaxSuppression in-place (10 boxes)` | **53.92 ns** | — | **0 B** |
| `OCR Postprocess: CtcGreedyDecoder (24x37 logits)` | **1.35 µs** | 0.0057 | **40 B** |
| `Preprocess: 320x180 RGB24 -> 320x320 NCHW (ArrayPool)` | **137.22 µs** | — | **0 B** |
| `Storage: SQLite WAL atomic passage + outbox commit` | **120.94 µs** | 1.3428 | **9,179 B** |

### `k6` Load, Stress & Offline-Chaos Suite (`tests/k6/`)

| Script | Workload Profile | Enforced Thresholds |
|---|---|---|
| [tests/k6/smoke.js](tests/k6/smoke.js) | 1 VU / 10s health probes + noisy vehicle simulation + `/metrics` | `http_req_failed == 0`, `gatesight_edge_total_latency_ms p(95) < 50ms` |
| [tests/k6/load.js](tests/k6/load.js) | Ramping `5 → 15` VUs across 4 gates with mixed Mercosul plates | `http_req_failed < 1%`, `http_req_duration p(95) < 120ms`, `edge p(95) < 50ms` |
| [tests/k6/stress-and-spike.js](tests/k6/stress-and-spike.js) | `40`-VU rush-hour spike + concurrent atomic L1 policy swaps | `http_req_failed < 1%`, zero `5xx`, `edge p(95) < 50ms` |
| [tests/k6/offline-chaos.js](tests/k6/offline-chaos.js) | Cuts WAN (`offline: true`), runs traffic, reconnects & verifies drain (`pending == 0`) | `http_req_failed == 0`, `edge p(95) < 50ms` |

---

## 32. Roadmap

- [x] **Zero-Dependency Domain & Mercosul Normalizer:** Positional OCR correction over `ReadOnlySpan<char>` (`0 B` on invalid/span paths).
- [x] **Multi-Frame Sliding Consensus & Anti-Passback:** Fast-track, tie guard, clock-skew clamp, fixed 64-stripe locks, and bounded memory caps.
- [x] **Lock-Free L1 `FrozenDictionary` + Bulk Policy Sync:** Zero-allocation lookups, `PolicySyncGate` linearizability, and single-TX upserts.
- [x] **Zero-LOH Inference & Embedded ONNX Runtime:** Pooled RGB24 & NCHW buffers, atomic session ref-counting, NaN-safe NMS/CTC, and synthetic engine.
- [x] **SQLite WAL Outbox + Exclusive `.db.lock` & Lease Claim:** Atomic `passage + outbox`, real persisted `sqliteCommitMs`, DLQ replay, and retention checkpoint.
- [x] **Principal-Grade Edge Security & Observability:** Header-only `fetch` SSE, RFC 9457 `413`/`429`, optional `ProtectReadEndpoints`, OpenTelemetry Prometheus/Grafana, and 180 ISTQB tests.
- [ ] **Production Edge Hardware Drivers:** Trained INT8 Mercosul/Legacy `.onnx` weights, live RTSP/V4L2 frame grabber, and physical Modbus TCP / GPIO barrier relay with inductive loop sensor feedback.

---

## 33. Author

**Author:** Yuri Vieira  
**GitHub:** [https://github.com/DevYuriVieira](https://github.com/DevYuriVieira)  
**License:** [MIT](LICENSE)

---

<a name="-português"></a>
# 🇧🇷 Português

## Resumo Executivo de Engenharia

| Área de Engenharia | Implementação no GateSight |
|---|---|
| **Arquitetura** | Clean Architecture + Domain-Driven Design (DDD) empacotados como processo edge determinístico de nó único (`GateSight.Domain` com zero dependências NuGet) |
| **Runtime & Linguagem** | .NET 10 (`net10.0`) / C# 14 / ASP.NET Core 10 Minimal APIs (`TreatWarningsAsErrors=true`) |
| **Disciplina de Memória (Low-GC)** | Ingestão zero-LOH via `ArrayPool<byte>.Shared` (`Convert.TryFromBase64Chars`), tensores NCHW via `ArrayPool<float>.Shared`, NMS *in-place* em `Span<Detection>` (`0 B`) e normalização via `ReadOnlySpan<char>` (`0 B` em `TryNormalize` e ruídos) |
| **Cache L1 de Políticas** | `FrozenDictionary<string, PlatePolicy>` imutável com leitura *lock-free* via `Volatile.Read` (`4.65 ns` string / `11.46 ns` Span em 10 mil placas) e troca atômica via `Interlocked.Exchange` serializada por `PolicySyncGate` |
| **Motor de Inferência ANPR** | Pipeline Detector + OCR CTC em `Microsoft.ML.OnnxRuntime` (`OnnxSessionPool` com *reference counting* atômico + *warmup* obrigatório) e fallback `DeterministicAnprEngine` + `Rgb24PngEncoder` nativo sem dependências |
| **Normalização de Placas** | Gramática estrita brasileira **Mercosul (`LLLNLNN`)** e **Antiga (`LLLNNNN`)** sobre `ReadOnlySpan<char>`, posição 4 imutável e até 2 correções posicionais de OCR (`-0.03` de confiança por correção) |
| **Consenso Multi-Frame** | Janela deslizante (`450 ms`) por cancela com votação ponderada por confiança, proteção contra empate, *fast-track* em 2 frames consecutivos (`>= 0.97`), clamp de *clock skew* (`2000 ms`) e teto de `64` cancelas rastreadas |
| **Anti-Passback & Locks** | Cooldown de `15 s` por `(GateId, Plate)` (`AntiPassbackGuard` limitado a `4.096` entradas com auto-expurgo a cada 64 escritas) + tabela fixa de 64 *lock stripes* em `GateDecisionEngine` (`O(1)` em memória) |
| **Persistência Edge** | SQLite em disco no modo `WAL` (`synchronous = NORMAL`, `busy_timeout = 3000`) com conexão *writer* serializada (`SemaphoreSlim(1, 1)`) e `RETURNING version` atômico nas policies |
| **Segurança Single-Process** | Trava exclusiva de sistema operacional (`<db>.lock` com `FileShare.None`, `FileOptions.DeleteOnClose`) adquirida em `InitializeAsync` contra *split-brain* acidental |
| **Transactional Outbox** | `gate_passages` e `outbox_events` gravados na mesma transação ACID do SQLite WAL (`sqliteCommitMs` medido e persistido com exatidão) |
| **Concorrência no Outbox & Modo Offline** | `GetDueOutboxMessagesAsync` executa *claim* transacional com *lease* de 30s (`next_attempt_utc`); durante quedas simuladas de rede, o worker pausa o polling e adia eventos sem queimar `max_attempts` ou gerar *churn* de disco |
| **Integração Downstream** | Porta `ISyncTarget` desacoplada: `LocalSinkTarget` por padrão (standalone) ou `ParkMeshAllocationSyncTarget` (`IHttpClientFactory`, `POST /api/parking/allocations` com `X-Tenant-Id`, `Idempotency-Key` e `409 Conflict` idempotente) |
| **Semântica de Entrega & Retries** | Entrega *bounded at-least-once* com `Guid.CreateVersion7`, backoff exponencial (`1s → 30s`, jitter `±20%`), fila `DeadLetter` terminal e `/api/sync/dead-letter/replay` |
| **Ordenação de Atuação na Cancela** | Modo físico **Fail-Open** configurável (`Gate:RequireAuditBeforeOpen=false`, padrão) ou **Audit-First / Fail-Closed** (`true`, exige commit WAL durável antes do pulso no relé) |
| **Tratamento de Erros** | `ProblemDetails` padronizado RFC 9457 (`application/problem+json`) com `traceId` em `400`, `401`, `404`, `413`, `429` e `503` |
| **Autenticação & Privacidade Zero-Trust** | Validação em tempo constante (`CryptographicOperations.FixedTimeEquals`) de `X-Api-Key` em rotas mutáveis/atuadoras, `Security:ProtectReadEndpoints` opcional (LGPD) e escape HTML contra Stored XSS |
| **Defesa de Runtime** | Teto Kestrel de `16 MB` + middleware granular por rota (`512 KB` JSON padrão, `2 MB` bulk policy, `16 MB` frames → HTTP `413`) + `TokenBucketRateLimiter` (`300 req/s` → HTTP `429` + `Retry-After`, isentando `/health/*` e `/metrics`) |
| **Streaming em Tempo Real** | Cliente SSE via `fetch` + `ReadableStream` autenticado por cabeçalho (`X-Api-Key`, zero credencial em URL) consumindo `/api/gate/stream` com backpressure `DropOldest` por assinante |
| **Observabilidade & Tracing** | OpenTelemetry `Meter` (`GateSight.Metrics`, cardinalidade limitada a 64 cancelas) + `ActivitySource` (`GateSight.Tracing`, exportação OTLP) + dashboard Grafana pré-provisionado + `/health/live` e `/health/ready` |
| **Console Visual Edge** | Simulador *zero-build* em HTML5 Canvas 2D (`web/`) com bounding boxes ao vivo, cancela animada, barra de orçamento sub-50ms, botão offline WAL e Gerenciador L1 de Políticas |
| **Testes Automatizados & Quality Gates** | **180 / 180 testes aprovados** (`140` unidade + `40` integração, sistema, aceitação, caos, não-funcionais, contrato, regressão e manutenção) com traits ISTQB + cobertura Cobertura no CI + `BenchmarkDotNet` + `k6` |

---

## Índice Geral de Conteúdos

<details open>
<summary><b>Clique para expandir / recolher o índice completo</b></summary>

### Parte I: Arquitetura Estratégica e Fundamentos de Domínio
- [1. Visão Geral (Overview)](#1-visão-geral-overview)
- [2. Capacidades do Domínio (Core Capabilities)](#2-capacidades-do-domínio-core-capabilities)
- [3. Arquitetura do Sistema (System Architecture)](#3-arquitetura-do-sistema-system-architecture)
- [4. Arquitetura em Camadas (Clean Architecture)](#4-arquitetura-em-camadas-clean-architecture)
- [5. Modelo de Domínio (Domain Model)](#5-modelo-de-domínio-domain-model)
- [6. Regras de Negócio e Consistência (Business Rules & Consistency)](#6-regras-de-negócio-e-consistência-business-rules--consistency)
- [7. SQLite WAL e Persistência Edge](#7-sqlite-wal-e-persistência-edge)
- [8. Controle de Concorrência e Engenharia Low-GC](#8-controle-de-concorrência-e-engenharia-low-gc)

### Parte II: Pipeline de Inferência, Sync Offline e Resiliência
- [9. ONNX Runtime Embarcado e Fallback Sintético](#9-onnx-runtime-embarcado-e-fallback-sintético)
- [10. Transactional Outbox e Claim Atômico por Lease](#10-transactional-outbox-e-claim-atômico-por-lease)
- [11. Eventos de Integração e Adaptador ParkMesh](#11-eventos-de-integração-e-adaptador-parkmesh)
- [12. Semântica de Entrega e Idempotência](#12-semântica-de-entrega-e-idempotência)
- [13. Política de Retry e Dead Letter Queue (DLQ)](#13-política-de-retry-e-dead-letter-queue-dlq)
- [14. Matriz de Cenários de Falha (Failure Scenarios)](#14-matriz-de-cenários-de-falha-failure-scenarios)

### Parte III: Superfície REST, Segurança, Streaming e Observabilidade
- [15. Inventário de Endpoints REST e Catálogo SSE](#15-inventário-de-endpoints-rest-e-catálogo-sse)
- [16. Tratamento de Erros e ProblemDetails (RFC 9457)](#16-tratamento-de-erros-e-problemdetails-rfc-9457)
- [17. Segurança, Zero-Trust em Leituras e Defesa de Runtime](#17-segurança-zero-trust-em-leituras-e-defesa-de-runtime)
- [18. Observabilidade, OpenTelemetry, Prometheus e Grafana](#18-observabilidade-opentelemetry-prometheus-e-grafana)
- [19. Console Visual Zero-Build (`web/`)](#19-console-visual-zero-build-web)
- [20. Estrutura do Repositório (Project Structure)](#20-estrutura-do-repositório-project-structure)

### Parte IV: Quality Gates, Operação, Benchmarks e SRE
- [21. Estratégia de Testes Automatizados (Matriz ISTQB)](#21-estratégia-de-testes-automatizados-matriz-istqb)
- [22. Ambiente Containerizado (Docker & Compose)](#22-ambiente-containerizado-docker--compose)
- [23. Pilha Tecnológica (Technology Stack)](#23-pilha-tecnológica-technology-stack)
- [24. Instruções de Execução (Getting Started)](#24-instruções-de-execução-getting-started)
- [25. Configurações e Variáveis de Ambiente](#25-configurações-e-variáveis-de-ambiente)
- [26. Decisões Arquiteturais e Escopo Deliberado](#26-decisões-arquiteturais-e-escopo-deliberado)
- [27. Modelo de Confiabilidade Ponta a Ponta](#27-modelo-de-confiabilidade-ponta-a-ponta)
- [28. Architecture Decision Records (ADRs)](#28-architecture-decision-records-adrs-1)
- [29. Cadernos Operacionais de Remediação (SRE Runbooks)](#29-cadernos-operacionais-de-remediação-sre-runbooks)
- [30. Objetivos de Nível de Serviço (SLOs) e Error Budgets](#30-objetivos-de-nível-de-serviço-slos-e-error-budgets)
- [31. Benchmarks Empíricos (`BenchmarkDotNet` & Suíte `k6`)](#31-benchmarks-empíricos-benchmarkdotnet--suíte-k6)
- [32. Roadmap](#32-roadmap-1)
- [33. Autor](#33-autor)

</details>

---

## 1. Visão Geral (Overview)

O **GateSight** é um motor *offline-first* de reconhecimento automático de placas (ANPR/LPR) e controle autônomo de cancelas de borda, projetado para entregar decisões determinísticas abaixo de **50 ms** mesmo sob instabilidade de link WAN, rajadas de frames de câmera e leituras ópticas ruidosas.

Cancelas de estacionamento, portarias logísticas e pistas de fluxo livre não toleram picos de latência em nuvem nem acoplamento síncrono a servidores remotos:

1. **Dependência de Rede no Caminho Crítico:** Consultar um backend central antes de acionar o relé trava filas de veículos sempre que há queda de link ou degradação HTTP 503.
2. **Falsos Negativos Ópticos em Frame Único:** Desfoque de movimento, reflexo de farol e ângulo oblíquo confundem glifos parecidos (`ABC1D28` em vez de `ABC1D23`, `4BC1D23` em vez de `ABC1D23`) e bloqueiam motoristas autorizados.
3. **Pausas de Garbage Collector a 15–30 FPS:** Alocar buffers de imagem, tensores `float[]` e strings intermediárias a cada frame promove objetos para a *Large Object Heap (LOH)* e cria caudas P99 imprevisíveis.
4. **Perda de Auditoria em Quedas de Energia:** Filas em memória volátil perdem passagens registradas e eventos de sincronização quando o hardware de borda reinicia desconectado.

O GateSight resolve esses quatro cenários em um único processo `.NET 10` autônomo com leituras L1 *lock-free*, buffers zero-LOH em pool, consenso multi-frame ponderado e persistência transacional atômica em SQLite `WAL`.

---

## 2. Capacidades do Domínio (Core Capabilities)

### Gramática de Placas e Recuperação OCR (`GateSight.Domain.Plates`)
- Valida placas brasileiras **Mercosul (`LLLNLNN`)** e **Antiga (`LLLNNNN`)** diretamente sobre `ReadOnlySpan<char>`.
- Corrige até 2 ambiguidades ópticas posicionais (`0↔O`, `8↔B`, `1↔I`, `5↔S`, `2↔Z`, `4↔A`, `6↔G`) preservando a posição 4 imutável.

### Consenso Temporal Multi-Frame (`GateSight.Domain.Consensus`)
- Consolida leituras em uma janela deslizante de `450 ms` por `gateId` (`MinVotesRequired = 3`, `MinWeightedScore = 2.40`).
- Acelera via **fast-track em 2 frames consecutivos** (`>= 0.97`), protege contra empates exatos de score e faz clamp de relógios adiantados (`MaxClockSkewMs = 2000`).

### Gestão de Políticas L1 Lock-Free (`GateSight.Storage.Cache`)
- Mantém regras `Authorized`, `Vip` e `Blacklisted` (com `VehicleType`, `OwnerLabel` e `ValidUntilUtc` opcional) em um `FrozenDictionary<string, PlatePolicy>` imutável.
- Suporta atualização individual (`PUT /api/policies/{plate}`), carga em lote transacional de até 5.000 placas (`POST /api/policies/bulk`) e linearizabilidade L2→L1 via `PolicySyncGate`.

### Anti-Passback e Motor de Decisão (`GateSight.Domain.Policies` & `Decisions`)
- Suporta operação `StrictWhitelistOnly` e `OpenVisitorAllowed` (mantendo placas em *blacklist* bloqueadas em ambos os modos).
- Evita reaberturas duplicadas e inundação de auditoria enquanto o veículo permanece sobre o laço indutivo (janela de `15 s` por `(GateId, Plate)`).

### SQLite WAL Offline-First e Integração `ParkMesh` (`GateSight.Storage` & `Application.Sync`)
- Grava `gate_passages` e `outbox_events` na mesma transação ACID em disco (`SqliteEdgeStore`).
- Drena eventos em background pelo `OutboxSyncWorker` para `LocalSinkTarget` ou `ParkMeshAllocationSyncTarget` com `Idempotency-Key`, *lease claim* atômico, *backoff* com *jitter*, DLQ e limpeza de retenção + `wal_checkpoint(TRUNCATE)`.

### Simulador Visual Zero-Build (`web/`)
- Interface HTML5 Canvas 2D servida em `/` com bounding boxes ao vivo, comparativo OCR bruto vs. normalizado, braço da cancela animado, gráfico de orçamento sub-50ms, botão de corte de rede e Gerenciador L1 de Políticas.

---

## 3. Arquitetura do Sistema (System Architecture)

```mermaid
flowchart LR
    Cam["Câmera / Burst Sintético"] -->|"máx. 16 MB"| Ch["BoundedChannel (DropOldest, cap=16)"]
    Ch --> Pre["RgbToTensorPreprocessor (ArrayPool&lt;float&gt;)"]
    Pre --> Inf{"ONNX Runtime / Motor Sintético"}
    Inf -->|"OCR Bruto + BBox"| Norm["MercosulPlateNormalizer (ReadOnlySpan)"]
    Norm --> Cons["MultiFrameConsensusAggregator (Janela 450ms)"]
    Cons -->|"Consenso Atingido"| Dec["GateDecisionEngine (64 Lock Stripes)"]
    Cache["FrozenPolicyCache (L1 FrozenDictionary)"] -.->|"Volatile.Read / 0 B"| Dec
    Dec -->|"ActuateAsync"| Bar["IBarrierActuator (Closed / Open / Denied)"]
    Dec -->|"Transação ACID Única"| Wal[("SQLite WAL (passages + outbox + .db.lock)")]
    Wal -->|"Claim Atômico (Lease 30s)"| Sync["OutboxSyncWorker (Backoff + Jitter)"]
    Sync -.->|"Online + Modo ParkMesh"| Target["API ParkMesh / LocalSink"]
    Dec -.->|"fetch SSE via header"| Web["Console Visual Edge (web/)"]
    Metrics["OpenTelemetry Meter + Tracing"] -.-> Prom["Prometheus /metrics + Grafana"]
```

---

## 4. Arquitetura em Camadas (Clean Architecture)

O GateSight separa invariantes de domínio dos adaptadores de runtime em cinco projetos estritamente desacoplados:

```mermaid
flowchart TB
    Edge["GateSight.Edge.Api (Minimal APIs, Workers, RateLimiter, SSE, Adaptador ParkMesh)"]
    App["GateSight.Application (Pipeline, BoundedChannel, OutboxSyncService, Métricas)"]
    Inf["GateSight.Inference (Preprocessador ArrayPool, Span NMS, CTC Decoder, ONNX & Sintético)"]
    Sto["GateSight.Storage (FrozenPolicyCache L1, SqliteEdgeStore WAL, SchemaInitializer)"]
    Dom["GateSight.Domain (Zero Dependências: Placas, Consenso, AntiPassback, Decisões, Eventos)"]

    Edge --> App
    Edge --> Inf
    Edge --> Sto
    App --> Dom
    Inf --> App
    Inf --> Dom
    Sto --> App
    Sto --> Dom
```

- **`GateSight.Domain`:** Zero pacotes NuGet externos. Contém value objects, normalização Mercosul/Antiga, consenso em janela deslizante, guarda anti-passback, motor de decisão e eventos de domínio imutáveis.
- **`GateSight.Application`:** Define as portas (`IAnprEngine`, `IPolicyCache`, `IEdgeStorage`, `IBarrierActuator`, `ISyncTarget`), orquestra o pipeline de inferência/decisão, canal com backpressure, política de retry, métricas OpenTelemetry e dreno do outbox.
- **`GateSight.Inference`:** Implementa pré-processamento NCHW (`ArrayPool<float>`), NMS *in-place* (`Span<Detection>`), decodificação CTC gulosa, `OnnxSessionPool` + `OnnxAnprEngine`, `SyntheticPlateFrameGenerator` (`ArrayPool<byte>`) e `Rgb24PngEncoder` nativo.
- **`GateSight.Storage`:** Implementa cache L1 *lock-free* (`FrozenPolicyCache`), trava exclusiva `<db>.lock`, inicialização SQLite WAL, persistência atômica `passage + outbox`, *claim* por lease e retenção periódica.
- **`GateSight.Edge.Api`:** Expõe Minimal APIs RFC 9457, filtros `X-Api-Key` em tempo constante, limites granulares de payload e taxa, workers em background, hub SSE, OpenAPI, Prometheus, OTLP e o console estático `web/`.

---

## 5. Modelo de Domínio (Domain Model)

| Componente | Tipo | Responsabilidade Central | Invariantes Principais |
|---|---|---|---|
| `LicensePlate` / `MercosulPlateNormalizer` | Value Object / Normalizer | Valida e canoniza placas `LLLNLNN` e `LLLNNNN` | Posição 4 imutável; até 2 correções OCR (`-0.03` cada); `0 B` em caminhos inválidos/span |
| `MultiFrameConsensusAggregator` | Coordenador de Domínio | Acumula votos ponderados em janela de `450 ms` por cancela | Clampa timestamps além de `now + MaxClockSkewMs`; remove cancela menos ativa acima de `64`; bloqueia empates exatos |
| `PlatePolicy` | Entidade / Registro L1 | Regra (`Authorized`, `Vip`, `Blacklisted`) + `VehicleType` + validade | `ValidUntilUtc` opcional; versionamento monotônico via SQLite (`RETURNING version`) |
| `AntiPassbackGuard` | Guarda de Domínio | Suprime leituras repetidas para `(GateId, Plate)` durante `15 s` | Teto de `4.096` registros; expurgo automático a cada 64 gravações |
| `GateDecisionEngine` | Serviço de Domínio | Emite `GateDecision` (`Allow`, `DenyBlacklisted`, `DenyUnknown`, `DebounceIgnored`) | Serializado por cancela via array fixo de 64 *lock stripes* (`0 B` alocados por cancela) |
| `VehicleAdmittedEvent` / `VehicleDeniedEvent` | Eventos de Integração | Payloads JSON imutáveis gravados em `outbox_events` | IDs ordenados no tempo (`Guid.CreateVersion7`) e chave `GateId:PassageId` |

```mermaid
stateDiagram-v2
    [*] --> Pending: Frame Válido & Confiança >= 0.65
    [*] --> DroppedInvalid: Gramática Inválida ou > 2 Correções
    [*] --> DroppedLowConfidence: Confiança Baixa ou NaN
    Pending --> Reached: 2 Frames Consecutivos >= 0.97 (Fast-Track)
    Pending --> Reached: Votos >= 3 & Score Ponderado >= 2.40 (Sem Empate)
    Reached --> DebounceIgnored: Cooldown Ativo no AntiPassbackGuard
    Reached --> DenyBlacklisted: Regra == Blacklisted
    Reached --> Allow: Authorized / VIP / OpenVisitorMode
    Reached --> DenyUnknown: StrictWhitelistOnly & Ausente ou Expirada
```

---

## 6. Regras de Negócio e Consistência (Business Rules & Consistency)

1. **Tabela Posicional de Desambiguação OCR:**
   - **Posições `0–2` (Letras):** `0→O`, `1→I`, `2→Z`, `4→A`, `5→S`, `6→G`, `8→B`.
   - **Posição `3`, `5–6` (Dígitos):** `O/Q/D→0`, `I/L→1`, `Z→2`, `A→4`, `S→5`, `G→6`, `T→7`, `B→8`.
   - **Posição `4` (Discriminador de Formato):** Nunca alterada (`A–Z` → `PlateFormat.Mercosul`, `0–9` → `PlateFormat.Legacy`), verificada por `REG01`.
2. **Proteção contra Empate e *Clock Skew*:** Empates exatos entre 1º e 2º colocados mantêm o estado `Pending` até o desempate. Timestamps acima de `wallNow + MaxClockSkewMs (2000 ms)` são limitados ao relógio local para impedir travamento da pista.
3. **Ordenação Física Fail-Open vs. Audit-First (`Gate:RequireAuditBeforeOpen`):**
   - `false` *(padrão)*: Abre a cancela primeiro e grava `gate_passages + outbox_events` no WAL (~`0.12 ms`), priorizando fluxo contínuo em caso de falha de flash.
   - `true`: Exige commit durável no WAL antes de acionar `IBarrierActuator` (verificado por `REG04`).
4. **Não-Persistência de Debounce:** Decisões `DebounceIgnored` não acionam a cancela nem geram registros duplicados em `gate_passages` ou `outbox_events`.

---

## 7. SQLite WAL e Persistência Edge

O banco em disco é inicializado uma única vez por `SqliteConnectionFactory` + `SchemaInitializer`:

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -16000;
```

- **Conexão *Writer* Dedicada (`ADR-008`):** `SqliteEdgeStore` mantém uma conexão `_writerConnection` aberta protegida por `SemaphoreSlim(1, 1)` enquanto leitores abrem conexões WAL concorrentes.
- **Latência Real Persistida:** `RecordPassageAndOutboxAsync` mede o tempo real do commit WAL e grava o `total_latency_ms` completo (`Preprocess + Detect + OCR + Decision + SqliteCommitMs`) para total consistência entre SSE ao vivo e consultas históricas (`REG03`).
- **Retenção e Checkpoint (`EdgeRetentionWorker`):** Remove eventos `Sent` acima de `SentOutboxRetentionDays` (`7`), remove passagens acima de `PassageRetentionDays` (`30`) e executa `PRAGMA wal_checkpoint(TRUNCATE)` (`MAINT03`).

---

## 8. Controle de Concorrência e Engenharia Low-GC

- **Ingestão Zero-LOH (`GateEndpoints` & `SyntheticPlateFrameGenerator`):** Payloads base64 RGB24 são decodificados diretamente para buffers do `ArrayPool<byte>.Shared` via `Convert.TryFromBase64Chars` (`IsPooledBuffer = true`), evitando alocações de `172.800 B` na LOH e devolvendo os arrays no `finally`, na evicção `DropOldest` ou no shutdown do `FrameConsumerWorker`.
- **Leitura L1 Lock-Free + Escrita Linearizável:** `FrozenPolicyCache` atende leituras com `Volatile.Read` (`GetAlternateLookup<ReadOnlySpan<char>>()` com `0 B`), enquanto mutações administrativas passam por `PolicySyncGate` e usam `RETURNING version` do SQLite.
- **Limites Rígidos em Memória:** Máximo de `64` cancelas no agregador, array fixo `Lock[64]` no motor de decisão, teto de `4.096` registros no anti-passback e canal limitado a `16` frames (`DropOldest`).
- **Trava Física Single-Process:** `SqliteEdgeStore.InitializeAsync` abre `<db>.lock` com `FileShare.None` e `FileOptions.DeleteOnClose`, impedindo dois processos simultâneos sobre o mesmo SQLite (`REG05`).
- **Ciclo de Vida Seguro no ONNX:** `OnnxSessionPool` usa *reference counting* atômico (`TryRetain` / `ReleaseRef`) aguardando inferências em execução antes de destruir sessões nativas C++.

---

## 9. ONNX Runtime Embarcado e Fallback Sintético

| Modo | Condição (`Inference:Provider`) | Caminho de Execução |
|---|---|---|
| **ONNX Embarcado** | `"Onnx"` ou (`"Auto"` com `models/plate-detector.onnx` e `plate-ocr.onnx`) | Pool de `InferenceSession` (`ORT_ENABLE_ALL`, `ORT_SEQUENTIAL`), tensores `ArrayPool<float>`, `NonMaxSuppression.FilterInPlace` (`Span<Detection>`), `CtcGreedyDecoder` (`stackalloc`, proteção contra `NaN`/`Infinity` e overflow) e warmup obrigatório |
| **Fallback Sintético Determinístico** | `"Synthetic"` ou (`"Auto"` sem arquivos `.onnx`) | `SyntheticPlateFrameGenerator` (`ArrayPool<byte>` + `Rgb24PngEncoder`) + `DeterministicAnprEngine` exercitando exatamente o mesmo pipeline de preprocessamento NCHW, NMS, normalização, consenso e SQLite WAL |

A execução real do `Microsoft.ML.OnnxRuntime` é validada continuamente nos testes com grafos ONNX mínimos montados em memória (`MinimalOnnxModelBuilder` + `OnnxRuntimeInferenceTests`).

---

## 10. Transactional Outbox e Claim Atômico por Lease

1. **Escrita Atômica:** `gate_passages` e `outbox_events` são inseridos na mesma transação SQLite (`COMMIT` ou rollback completo verificado em `REG02`).
2. **Claim Atômico por Lease (`GetDueOutboxMessagesAsync`):** Sob `_writeLock`, seleciona os eventos pendentes vencidos (`next_attempt_utc <= $now`) e atualiza `next_attempt_utc = utcNow + 30s` na mesma transação, garantindo ausência de duplicidade entre *claimers* (`REG05`).
3. **Zero Write Churn em Modo Offline:** Quando `NetworkFaultToggle.IsOfflineSimulated` está ativo, `OutboxSyncWorker` suspende o polling periódico e `OutboxSyncService` adia eventos para `MaxDelay` (`30 s`) sem consumir `max_attempts` (`CONF03`).

---

## 11. Eventos de Integração e Adaptador ParkMesh

Por padrão o GateSight opera 100% autônomo (`Sync:Target = "LocalSink"`). Configurando `Sync:Target = "ParkMesh"`, eventos `VehicleAdmitted` são enviados via `ParkMeshAllocationSyncTarget` (com `IHttpClientFactory`, sem handler cativo) para `POST {BaseUrl}/api/parking/allocations` com `X-Tenant-Id`, `Idempotency-Key` e `vehicleSessionId = GS-{Plate}-{EventId[..8]}` — tratando `2xx` e `409 Conflict` como sucesso idempotente. Eventos `VehicleDenied` ficam auditados localmente sem alocar vaga.

---

## 12. Semântica de Entrega e Idempotência

- **Garantia de Entrega:** **Bounded at-least-once** com até `MaxAttempts = 10` tentativas e identificadores ordenados `Guid.CreateVersion7`.
- **Chave Idempotente:** Índice único `idempotency_key` (`{GateId}:{PassageId:D}`) persistido no SQLite e propagado no cabeçalho HTTP `Idempotency-Key`.

---

## 13. Política de Retry e Dead Letter Queue (DLQ)

- **Agendamento Exponencial (`SyncRetryPolicy`):** `1 s → 2 s → 4 s → 8 s → 16 s → 30 s` com *jitter* de `±20%`.
- **Isolamento em `DeadLetter`:** Falhas não-retentáveis (`4xx` exceto `408/409/429`) ou esgotamento de `max_attempts` movem a mensagem para `DeadLetter` preservando `last_error`.
- **Replay Operacional:** `POST /api/sync/dead-letter/replay` retorna todos os registros `DeadLetter` para `Pending` (`attempt_count = 0`) e acorda o worker imediatamente (`MAINT02`).

---

## 14. Matriz de Cenários de Falha (Failure Scenarios)

| Cenário de Falha | Comportamento do Sistema | Garantia Verificada |
|---|---|---|
| **Queda Total de WAN** | Cache L1 decide em `< 50 ms`; WAL grava passagem + outbox; `OutboxSyncWorker` pausa polling | Zero bloqueio de cancela & zero *write churn* offline |
| **Queda de Energia no Borda** | Commit WAL sobrevive em disco; `<db>.lock` é liberado pelo SO; boot retoma o dreno | Zero perda de passagens confirmadas |
| **Relógio Adiantado na Câmera** | `MultiFrameConsensusAggregator` limita timestamps futuros a `now + 2000 ms` | Cancela nunca congela por *clock skew* |
| **Downstream HTTP 503 / 429 / Timeout** | Isolado fora da fila crítica; reenvia com mesma `Idempotency-Key` e backoff | Zero alocações duplicadas (`409` = sucesso) |
| **Rajada Acima da Capacidade (`> 16`)** | `BoundedChannel(DropOldest)` descarta antigos, chama `ReleaseBuffer()` e contabiliza drops | Memória limitada & frames sempre recentes |
| **Segundo Processo no Mesmo Banco** | `<db>.lock` (`FileShare.None`) bloqueia inicialização duplicada com `IOException` | Zero *split-brain* no SQLite (`REG05`) |
| **Payload Gigante / Integer Overflow** | Middleware corta acima de `512 KB` / `2 MB` / `16 MB` (`413`); validação `long` + teto `4096×4096` (`400`) | Imune a amplificação de JSON & DoS em LOH |
| **Inundação / Força Bruta de API** | `TokenBucketRateLimiter` responde `429` + `Retry-After` isentando `/health/*` e `/metrics` | Probes de orquestração nunca caem sob pico |
| **Falha de Disco em Modo Estrito** | `Gate:RequireAuditBeforeOpen = true` aborta abertura se commit WAL falhar | Zero passagens sem auditoria (`REG04`) |

---

## 15. Inventário de Endpoints REST e Catálogo SSE

### Rotas REST

| Método | Rota | Autenticação | Limite Corpo | Descrição | Respostas |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `POST` | `/api/gate/frames` | `X-Api-Key` | `16 MB` | Avalia frame único (`rgb24Base64` / sintético) de forma síncrona | `200`/`400`/`401`/`413`/`429` |
| `POST` | `/api/gate/frames/async` | `X-Api-Key` | `16 MB` | Enfileira frame no `BoundedChannel(DropOldest)` | `202`/`400`/`401`/`413`/`503` |
| `POST` | `/api/gate/simulate/vehicle` | `X-Api-Key` | `512 KB` | Gera e executa rajada de `N` frames do veículo | `200`/`400`/`401`/`413`/`429` |
| `POST` | `/api/gate/simulate/burst` | `X-Api-Key` | `512 KB` | Simula `1..30` veículos mistos em sequência | `200`/`400`/`401`/`413`/`429` |
| `GET` | `/api/gate/state` | Leitura Opcional | — | Provedor, cancela, contadores outbox, passagens e P50/P95/P99 | `200`/`401` |
| `GET` | `/api/gate/passages?limit=50` | Leitura Opcional | — | Histórico persistido no SQLite WAL (`1..500`) | `200`/`401` |
| `GET` | `/api/gate/stream` | Leitura Opcional | — | Stream SSE (`text/event-stream`, apenas header HTTP) | `200`/`401` |
| `GET` | `/api/policies` | Leitura Opcional | — | Snapshot atual da cache L1 `FrozenPolicyCache` | `200`/`401` |
| `POST` | `/api/policies/bulk` | `X-Api-Key` | `2 MB` | Upsert em lote (até `5.000` placas) em 1 TX + troca atômica L1 | `200`/`400`/`401`/`413` |
| `PUT` | `/api/policies/{plate}` | `X-Api-Key` | `512 KB` | Upsert normalizado (`RETURNING version`) + swap atômico L1 | `200`/`400`/`401`/`413` |
| `DELETE` | `/api/policies/{plate}` | `X-Api-Key` | — | Remoção normalizada no SQLite WAL e L1 | `204`/`401`/`404` |
| `POST` | `/api/sync/network-mode` | `X-Api-Key` | `512 KB` | Alterna modo offline e drena outbox ao reconectar | `200`/`401` |
| `GET` | `/api/sync/outbox?limit=50` | Leitura Opcional | — | Contadores (`pending`, `sent`, `deadLetter`) e fila recente | `200`/`401` |
| `POST` | `/api/sync/drain` | `X-Api-Key` | `512 KB` | Rearma pendentes e sinaliza `OutboxSyncWorker` | `202`/`401` |
| `POST` | `/api/sync/dead-letter/replay` | `X-Api-Key` | `512 KB` | Reenfileira registros `DeadLetter` para `Pending` | `200`/`401` |
| `GET` | `/metrics` \| `/openapi/v1.json` \| `/health/live` \| `/health/ready` | Isento | — | Métricas Prometheus, OpenAPI v1, liveness & readiness (`WAL` + warmup) | `200`/`503` |

### Catálogo de Eventos SSE (`/api/gate/stream`)

| Evento | Campos Principais | Finalidade no Console |
|---|---|---|
| `frame.processed` | `gateId, frameIndex, rawOcr, normalizedPlate, plateFormat, correctionCount, confidence, bbox, imageDataUrl, timingsMs` | Canvas da câmera + bounding box + comparativo OCR |
| `consensus.updated` | `gateId, status, winningPlate, isFastTrack, candidates[]` | Barras de votação na janela deslizante |
| `gate.decision` | `passageId, gateId, plate, plateFormat, vehicleType, decision, reason, barrierState, barrierOpened, offlineMode, confidence, votesCount, totalLatencyMs, decidedAtUtc` | Animação da cancela + tabela de auditoria ao vivo |
| `sync.state` | `offlineSimulated, pendingCount, sentCount, deadLetterCount, targetMode` | Status online/offline e contadores do outbox |
| `metrics.tick` | `p50Ms, p95Ms, p99Ms, stageAveragesMs, framesProcessed, totalAllowed, totalDenied, totalDebounced, totalCorrections` | KPIs de latência e barra de estágios sub-50ms |

---

## 16. Tratamento de Erros e ProblemDetails (RFC 9457)

Todas as respostas de erro (`400`, `401`, `404`, `413`, `429`, `503`) retornam `application/problem+json` com `traceId` e zero vazamento de SQL ou stack traces:

```json
{
  "type": "https://gatesight.edge/errors/rate-limit-exceeded",
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Edge API rate limit exceeded.",
  "traceId": "0HN9A7B2C1D4E:00000001"
}
```

---

## 17. Segurança, Zero-Trust em Leituras e Defesa de Runtime

1. **Validação de Chave em Tempo Constante:** `ApiKeyEndpointFilter` valida `X-Api-Key` via `CryptographicOperations.FixedTimeEquals` em todas as rotas de mutação e atuação quando `Security:ApiKey` está configurado.
2. **Proteção Opcional de Leituras & SSE (`Security:ProtectReadEndpoints`):** Protege rotas de leitura com dados de placas/auditoria (conformidade LGPD / *Zero-Trust*). Credenciais em query string (`?api_key=`) são rejeitadas com `401`; o console web usa cliente SSE baseado em `fetch` + `ReadableStream` enviando apenas cabeçalhos HTTP.
3. **Proteção contra Stored XSS:** `web/app.js` sanitiza textos dinâmicos (`plate`, `ownerLabel`, `decision`, `accessRule`) com `escapeHtml()` antes da inserção no DOM, aliado ao limite de 128 caracteres no backend.
4. **Defesa contra Abuso de Payload e Taxa:** Teto Kestrel (`16 MB`), limites granulares por rota (`512 KB` / `2 MB` / `16 MB` → `413`), proteção contra *integer overflow* em dimensões (`4096×4096` máx.), `GateId` restrito a ASCII (`<= 64` chars) e `TokenBucketRateLimiter` (`300 req/s` → `429` + `Retry-After`).

---

## 18. Observabilidade, OpenTelemetry, Prometheus e Grafana

- **Métricas Prometheus (`/metrics`):** `gatesight_pipeline_stage_duration_ms`, `gatesight_pipeline_total_duration_ms`, `gatesight_decisions_total` (label `gate_id` limitada a 64 valores + `"other"`), `gatesight_frames_dropped_total`, `gatesight_ocr_corrections_total`, `gatesight_outbox_sync_attempts_total` e `gatesight_outbox_pending`.
- **Rastreamento Distribuído (`GateSightTelemetry`):** Spans `gate.process_frame` exportáveis via OTLP (`OTEL_EXPORTER_OTLP_ENDPOINT`).
- **Grafana Pré-Provisionado:** Dashboard em [deploy/grafana-dashboard.json](deploy/grafana-dashboard.json) pronto para uso via Docker Compose (`--profile observability`).

---

## 19. Console Visual Zero-Build (`web/`)

Servido diretamente em `http://localhost:5250/` sem Node.js ou bundler: viewport Canvas 2D com bounding box e cancela animada, comparativo OCR bruto vs. normalizado, barras de consenso em tempo real, orçamento visual sub-50ms por estágio, controle de queda de rede WAL, Gerenciador L1 de Políticas e campo de sessão `X-Api-Key`.

---

## 20. Estrutura do Repositório (Project Structure)

```text
GateSight.sln
├── .github/workflows/ci.yml         # Build Release + Testes Unitários/Integração + Cobertura Cobertura
├── Dockerfile                       # Build multi-stage .NET 10 com usuário não-root `app`
├── docker-compose.yml               # Nó edge padrão + perfis `observability` e `loadtest` (k6)
├── deploy/                          # Configuração Prometheus + Dashboard Grafana pré-provisionado
├── docs/                            # Arquitetura, Domínio, Storage, Contratos API, ADRs (001-010), Matriz ISTQB, Benchmarks
├── models/                          # Diretório plug-and-play para modelos `.onnx` de detecção e OCR CTC
├── src/
│   ├── GateSight.Domain/            # Núcleo de domínio sem dependências externas
│   ├── GateSight.Application/       # Portas, pipeline, BoundedChannel, outbox sync, métricas e tracing
│   ├── GateSight.Inference/         # Preprocessador ArrayPool, Span NMS, CTC decoder, ONNX e motor sintético
│   ├── GateSight.Storage/           # FrozenPolicyCache (L1) e SqliteEdgeStore (WAL, .db.lock, lease claim)
│   └── GateSight.Edge.Api/          # Minimal APIs, rate/body limits, workers, hub SSE e adaptador ParkMesh
├── web/                             # Simulador Canvas 2D zero-build + cliente fetch SSE via header
└── tests/
    ├── GateSight.UnitTests/         # 140 testes (Unidade, ONNX Runtime, Caixa-Preta EP/BVA/DT/Estado, Caixa-Branca)
    ├── GateSight.IntegrationTests/  # 40 testes (Integração, Sistema, Aceitação, Smoke, Contrato, Caos, NFR, Regressão)
    ├── GateSight.Benchmarks/        # BenchmarkDotNet de latência e alocações (16 benchmarks)
    └── k6/                          # Scripts k6: smoke, load, spike 40 VUs e offline-chaos
```

---

## 21. Estratégia de Testes Automatizados (Matriz ISTQB)

- **Total de Testes .NET Executados:** **180 / 180 aprovados** (`0` falhas, `0` ignorados; `140` em `GateSight.UnitTests` + `40` em `GateSight.IntegrationTests`).
- **Baseline de Cobertura (`coverlet.collector`, Cobertura XML):**
  - `GateSight.Storage`: **98.0% linhas / 91.2% branches**
  - `GateSight.Domain`: **94.0% linhas / 92.6% branches**
  - `GateSight.Application`: **92.2% linhas / 71.4% branches**
  - `GateSight.Inference`: **91.5% linhas / 72.8% branches** *(inclui inferência real no `Microsoft.ML.OnnxRuntime`)*
  - `GateSight.Edge.Api`: **80.9% linhas / 54.5% branches**

Execute qualquer recorte ortogonal da matriz ISTQB via traits xUnit (detalhes em [docs/TESTING-STRATEGY-AND-MATRIX.md](docs/TESTING-STRATEGY-AND-MATRIX.md)):

```bash
dotnet test GateSight.sln --filter "TestLevel=Unit"
dotnet test GateSight.sln --filter "TestLevel=Integration"
dotnet test GateSight.sln --filter "TestLevel=System"
dotnet test GateSight.sln --filter "TestLevel=Acceptance"
dotnet test GateSight.sln --filter "TestType=Smoke|TestType=Contract"
dotnet test GateSight.sln --filter "TestType=NonFunctional"
dotnet test GateSight.sln --filter "TestType=Confirmation|TestType=Regression|TestType=Maintenance"
dotnet test GateSight.sln --filter "TestTechnique=BlackBox"
dotnet test GateSight.sln --filter "TestTechnique=WhiteBox"
```

---

## 22. Ambiente Containerizado (Docker & Compose)

```bash
# Nó Edge + Console Visual (http://localhost:5250)
docker compose up --build

# Stack Completa de Observabilidade (Edge :5250 + Prometheus :9090 + Grafana :3000)
docker compose --profile observability up --build

# Execução automatizada dos testes de carga k6 contra o container
docker compose --profile loadtest up --build
```

---

## 23. Pilha Tecnológica (Technology Stack)

| Camada | Tecnologia |
|---|---|
| **Runtime & API** | .NET 10 (`net10.0`), C# 14, ASP.NET Core Minimal APIs, `System.Threading.RateLimiting`, `TimeProvider` |
| **Visão Computacional & ML** | `Microsoft.ML.OnnxRuntime` (`1.23.0`), `System.Buffers.ArrayPool<T>`, `Span<T>`, encoder PNG nativo `ZLibStream` |
| **Persistência & Cache** | `Microsoft.Data.Sqlite` (`10.0.15`), SQLite `WAL` (`SQLitePCLRaw.lib.e_sqlite3 2.1.14`), `FrozenDictionary<string, T>` |
| **Observabilidade** | `OpenTelemetry.Exporter.Prometheus.AspNetCore`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, Prometheus, Grafana |
| **Testes & Benchmarks** | xUnit (`2.9.3`), `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.Extensions.TimeProvider.Testing`, Coverlet, `BenchmarkDotNet 0.14.0`, `k6` |

---

## 24. Instruções de Execução (Getting Started)

```bash
# 1. Compilar em modo Release (TreatWarningsAsErrors=true)
dotnet build GateSight.sln -c Release

# 2. Executar todos os 180 testes automatizados
dotnet test GateSight.sln -c Release --no-build

# 3. Iniciar API Edge e Simulador Visual em http://localhost:5250
dotnet run --project src/GateSight.Edge.Api/GateSight.Edge.Api.csproj

# 4. Executar microbenchmarks com BenchmarkDotNet
dotnet run --project tests/GateSight.Benchmarks/GateSight.Benchmarks.csproj -c Release -- --filter * --job short

# 5. Executar cenários k6 (com a API rodando na porta 5250)
k6 run tests/k6/smoke.js
k6 run tests/k6/load.js
k6 run tests/k6/stress-and-spike.js
k6 run tests/k6/offline-chaos.js
```

---

## 25. Configurações e Variáveis de Ambiente

| Variável / Chave | Padrão | Finalidade |
|---|---|---|
| `Storage__DatabasePath` | `data/gatesight-edge.db` | Caminho em disco do banco SQLite WAL e trava `<db>.lock` |
| `Storage__EnforceSingleProcessLock` | `true` | Ativa trava exclusiva de SO (`FileShare.None`) contra *split-brain* |
| `Storage__OutboxClaimLeaseSeconds` | `30` | Duração do *lease* transacional obtido em `GetDueOutboxMessagesAsync` |
| `Storage__SeedDemoPolicies` | `true` | Carrega 6 políticas demonstrativas quando o banco nasce vazio |
| `Gate__Mode` | `StrictWhitelistOnly` | `StrictWhitelistOnly` ou `OpenVisitorAllowed` |
| `Gate__AntiPassbackCooldownSeconds` | `15` | Janela de debounce por `(GateId, Plate)` |
| `Gate__RequireAuditBeforeOpen` | `false` | `false` = prioridade física *fail-open*; `true` = exige commit WAL antes do pulso na cancela |
| `Consensus__WindowDurationMs` | `450` | Janela deslizante (`MaxClockSkewMs=2000`, `MaxTrackedGates=64`) |
| `Inference__Provider` | `Auto` | `Auto`, `Onnx` ou `Synthetic` (`DetectorModelPath` / `OcrModelPath`) |
| `Sync__Target` | `LocalSink` | `LocalSink` (autônomo) ou `ParkMesh` (`Sync__ParkMesh__BaseUrl`, `TenantId`) |
| `Security__ApiKey` | `""` | Habilita autenticação `X-Api-Key` em tempo constante nas rotas de mutação |
| `Security__ProtectReadEndpoints` | `false` | Estende `X-Api-Key` apenas via cabeçalho para leituras e stream SSE (LGPD) |
| `Security__RateLimitPermitLimit` | `300` | Limite global do TokenBucket por `RateLimitWindowSeconds` (`0` desativa) |
| `Retention__SentOutboxRetentionDays` | `7` | Expurga eventos `Sent` e executa `PRAGMA wal_checkpoint(TRUNCATE)` (`PassageRetentionDays=30`) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(vazio)* | Ativa exportação distribuída de traces via OTLP |

---

## 26. Decisões Arquiteturais e Escopo Deliberado

- **Por que NÃO Microsserviços / RabbitMQ / PostgreSQL na Cancela?** Serialização de rede entre processos ou containers pesados em hardware local compromete o orçamento sub-50ms e aumenta pontos de falha em quedas de energia (`ADR-001`, `ADR-002`).
- **Por que NÃO EF Core ou MediatR no Caminho Crítico?** ORMs e pipelines baseados em reflexão alocam por frame; comandos parametrizados no `Microsoft.Data.Sqlite` mantêm o commit em `~121 µs` e o ciclo de decisão em `~444 ns`.
- **Por que NÃO Redis para Políticas L1?** O `FrozenDictionary` reside na memória L1 do próprio processo (`4.65 ns` por leitura, `0 B` alocados), sem ida à rede e com troca atômica `Interlocked.Exchange` (`ADR-003`).
- **Por que NÃO `SixLabors.ImageSharp`?** Removido para eliminar dependências com restrições comerciais/CVEs, substituído por um encoder PNG nativo (`ZLibStream` + CRC32) em ~100 linhas.

---

## 27. Modelo de Confiabilidade Ponta a Ponta

```mermaid
sequenceDiagram
    autonumber
    actor Veiculo as Veículo na Cancela
    participant Pipe as GateProcessingPipeline
    participant Cache as FrozenPolicyCache (L1)
    participant Bar as IBarrierActuator
    participant DB as SQLite WAL (Disco)
    participant Sync as OutboxSyncWorker
    participant PM as ParkMesh / LocalSink

    Note over Veiculo,DB: Fronteira de Consistência Imediata (< 50 ms)
    Veiculo->>Pipe: Rajada multi-frame da câmera
    Pipe->>Cache: Consulta lock-free via Span (0 B, ~11 ns)
    Pipe->>Bar: Pulsa atuador (modo Fail-Open; ou após commit no modo Estrito)
    Pipe->>DB: BEGIN TX -> INSERT gate_passages + INSERT outbox_events -> COMMIT
    Note over Sync,PM: Fronteira de Consistência Eventual Downstream
    Sync->>DB: Claim atômico com lease 30s (status='Pending' AND next_attempt_utc <= now)
    Sync->>PM: POST /api/parking/allocations (Header: Idempotency-Key)
    PM-->>Sync: HTTP 201 Created / 409 Conflict
    Sync->>DB: UPDATE outbox_events SET status = 'Sent'
```

---

## 28. Architecture Decision Records (ADRs)

Documentação completa com alternativas descartadas e trade-offs em [docs/ADRS.md](docs/ADRS.md):

| ADR | Decisão | Foco Arquitetural |
|---|---|---|
| [ADR-001](docs/ADRS.md#adr-001-single-node-edge-process-instead-of-microservices) | Processo Edge Único | Zero saltos de rede internos dentro do orçamento de `< 50 ms` |
| [ADR-002](docs/ADRS.md#adr-002-disk-backed-sqlite-in-wal-mode-instead-of-memory) | SQLite WAL em Disco | Sobrevivência a reinicializações durante quedas prolongadas de WAN |
| [ADR-003](docs/ADRS.md#adr-003-lock-free-frozendictionary-with-atomic-snapshot-swap-for-l1-policies) | Cache L1 `FrozenDictionary` Lock-Free | Leituras em nanossegundos sem alocação (`Volatile.Read`) + swap atômico |
| [ADR-004](docs/ADRS.md#adr-004-multi-frame-consensus-with-positional-mercosul-ocr-correction) | Consenso Multi-Frame + Correção Mercosul | Elimina falsos negativos ópticos mantendo a posição 4 imutável |
| [ADR-005](docs/ADRS.md#adr-005-embedded-onnx-runtime-with-deterministic-synthetic-fallback) | ONNX Embarcado + Fallback Sintético | Funciona com `.onnx` reais ou frames sintéticos determinísticos sem setup externo |
| [ADR-006](docs/ADRS.md#adr-006-low-gc-hot-path-verified-empirically-with-benchmarkdotnet) | Hot Path Low-GC Validado por BenchmarkDotNet | `Span<T>`, `stackalloc`, `ArrayPool` comprovados com `[MemoryDiagnoser]` |
| [ADR-007](docs/ADRS.md#adr-007-optional-decoupled-parkmesh-integration-via-outbox-adapter) | Adaptador Outbox Desacoplado (`ParkMesh`) | Zero acoplamento de build/deploy + encaminhamento idempotente |
| [ADR-008](docs/ADRS.md#adr-008-dedicated-serialized-sqlite-wal-writer-and-bounded-dropoldest-frame-consumer) | Writer WAL Dedicado + Canal `DropOldest` | Remove overhead de PRAGMA por escrita e limita memória sob rajadas |
| [ADR-009](docs/ADRS.md#adr-009-configurable-fail-open-vs-strict-audit-first-actuation-and-zero-loh-frame-ingestion) | Fail-Open vs. Audit-First & Zero-LOH | Ordenação configurável + decodificação base64 em `ArrayPool` + `PolicySyncGate` |
| [ADR-010](docs/ADRS.md#adr-010-header-only-fetch-sse-granular-requestrate-limits-and-single-process-db-lock--lease-claim) | SSE via Header, Limites & Trava `.db.lock` | Zero segredos em URL, proteção `413`/`429`, lock exclusivo de SO e lease atômico |

---

## 29. Cadernos Operacionais de Remediação (SRE Runbooks)

| Incidente / Sintoma | Sinal de Detecção | Ação de Mitigação |
|---|---|---|
| **Boot Bloqueado por `.db.lock`** | `IOException` citando `<db>.lock` | Confirmar que não há outro container/PID do `GateSight.Edge.Api` ativo no mesmo arquivo antes de reiniciar |
| **Queda Prolongada de WAN / Backlog** | `gatesight_outbox_pending` subindo; SSE `sync.state` offline | Cancela continua operando (`SQLite WAL`); restaurar link ou acionar `POST /api/sync/network-mode {"offline": false}` / `/api/sync/drain` |
| **Acúmulo de Eventos em `DeadLetter`** | `deadLetterCount > 0` em `/api/sync/outbox` | Inspecionar `lastError`, corrigir schema/autenticação no `ParkMesh` e executar `POST /api/sync/dead-letter/replay` |
| **Falha ao Carregar Modelo ONNX** | Exceção no startup em `OnnxSessionPool` | Validar integridade dos arquivos `.onnx` em `models/` ou alternar `Inference:Provider=Synthetic` |

---

## 30. Objetivos de Nível de Serviço (SLOs) e Error Budgets

| Fluxo de Serviço | Indicador (SLI) | Meta de SLO | Mecanismo de Proteção |
|---|---|---|---|
| **Latência de Decisão Edge** | Duração ponta a ponta por frame/rajada (`stageTimingsMs.total`) | **P95 `< 50 ms`** (modo sintético / ONNX em pool) | `ArrayPool`, `FrozenDictionary`, writer WAL dedicado, gate de SLA em `NonFunctionalQualityTests` |
| **Durabilidade Offline** | Passagens confirmadas preservadas entre quedas e restarts | **0% de perda de auditoria/outbox** | Transação única SQLite WAL + preservação de `attempt_count` offline + `.db.lock` |
| **Estabilidade sob Pico** | Taxa de HTTP `5xx` / `SQLITE_BUSY` sob concorrência e troca de policies | **0.00% `5xx`** | `BoundedChannel(DropOldest)`, 64 lock stripes, `TokenBucketRateLimiter` (`429`), tetos `413` |

---

## 31. Benchmarks Empíricos (`BenchmarkDotNet` & Suíte `k6`)

### `BenchmarkDotNet v0.14.0` (`[MemoryDiagnoser]`, `.NET 10.0.11`, X64 RyuJIT AVX2, 10.000 Políticas L1)

Relatório completo em [docs/BENCHMARKS-PHASE1.md](docs/BENCHMARKS-PHASE1.md):

| Benchmark | Média | Gen0 | Alocado |
|---|---:|---:|---:|
| `Normalizer: Invalid short (target: 0 B)` | **3.15 ns** | — | **0 B** |
| `Normalizer: Invalid noise (target: 0 B)` | **8.29 ns** | — | **0 B** |
| `Normalizer: Span TryNormalize (target: 0 B)` | **12.47 ns** | — | **0 B** |
| `Normalizer: Valid Legacy clean` | **15.88 ns** | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul clean` | **16.60 ns** | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul + OCR correction` | **23.48 ns** | 0.0063 | **40 B** |
| `L1 FrozenPolicyCache lookup (10k policies, string hit)` | **4.65 ns** | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span hit)` | **11.46 ns** | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span miss)` | **12.17 ns** | — | **0 B** |
| `Hot Path: Span Normalize + L1 Policy Lookup (10k policies)` | **22.05 ns** | — | **0 B** |
| `GateDecisionEngine: Evaluate authorized plate` | **123.75 ns** | 0.0203 | **128 B** |
| `Consensus: 3-frame weighted quorum cycle` | **320.20 ns** | 0.0610 | **384 B** |
| `Postprocess: Span NonMaxSuppression in-place (10 boxes)` | **53.92 ns** | — | **0 B** |
| `OCR Postprocess: CtcGreedyDecoder (24x37 logits)` | **1.35 µs** | 0.0057 | **40 B** |
| `Preprocess: 320x180 RGB24 -> 320x320 NCHW (ArrayPool)` | **137.22 µs** | — | **0 B** |
| `Storage: SQLite WAL atomic passage + outbox commit` | **120.94 µs** | 1.3428 | **9,179 B** |

### Suíte de Carga, Stress e Caos Offline `k6` (`tests/k6/`)

| Script | Perfil de Carga | Thresholds Aplicados |
|---|---|---|
| [tests/k6/smoke.js](tests/k6/smoke.js) | 1 VU / 10s probes + simulação ruidosa + `/metrics` | `http_req_failed == 0`, `gatesight_edge_total_latency_ms p(95) < 50ms` |
| [tests/k6/load.js](tests/k6/load.js) | Rampa `5 → 15` VUs em 4 cancelas com placas Mercosul variadas | `http_req_failed < 1%`, `http_req_duration p(95) < 120ms`, `edge p(95) < 50ms` |
| [tests/k6/stress-and-spike.js](tests/k6/stress-and-spike.js) | Pico de `40` VUs + swaps atômicos concorrentes de políticas L1 | `http_req_failed < 1%`, zero `5xx`, `edge p(95) < 50ms` |
| [tests/k6/offline-chaos.js](tests/k6/offline-chaos.js) | Corta rede (`offline: true`), sustenta tráfego, reconecta e valida dreno (`pending == 0`) | `http_req_failed == 0`, `edge p(95) < 50ms` |

---

## 32. Roadmap

- [x] **Domínio Zero-Dependências e Normalizador Mercosul:** Correção posicional sobre `ReadOnlySpan<char>` (`0 B` em leituras inválidas/span).
- [x] **Consenso Multi-Frame e Anti-Passback:** Fast-track, proteção contra empate, clamp de *clock skew*, 64 lock stripes e tetos em memória.
- [x] **Cache L1 `FrozenDictionary` + Bulk Policy Sync:** Leituras `0 B`, linearizabilidade via `PolicySyncGate` e upserts em transação única.
- [x] **Inferência Zero-LOH e ONNX Runtime Embarcado:** Buffers RGB24 e NCHW em `ArrayPool`, *reference counting* atômico, NMS/CTC seguros contra `NaN` e motor sintético.
- [x] **Outbox SQLite WAL + `.db.lock` Exclusivo & Lease Claim:** `passage + outbox` atômicos, `sqliteCommitMs` real persistido, replay de DLQ e retenção com checkpoint.
- [x] **Segurança & Observabilidade Nível Principal:** SSE via `fetch` autenticado por header, defesa `413`/`429` RFC 9457, `ProtectReadEndpoints`, Prometheus/Grafana e 180 testes ISTQB.
- [ ] **Drivers Físicos de Borda em Campo:** Pesos `.onnx` Mercosul/Antiga treinados em INT8, captura de vídeo RTSP/V4L2 em tempo real e acionamento físico Modbus TCP / GPIO com retorno de laço indutivo.

---

## 33. Autor

**Autor:** Yuri Vieira  
**GitHub:** [https://github.com/DevYuriVieira](https://github.com/DevYuriVieira)  
**Licença:** [MIT](LICENSE)
