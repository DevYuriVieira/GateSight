# GateSight

<div align="center">

[![C# 14](https://img.shields.io/badge/C%23-14-239120?logo=csharp&logoColor=white)](https://learn.microsoft.com/dotnet/csharp/)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/apps/aspnet)
[![SQLite WAL](https://img.shields.io/badge/SQLite-WAL%20Mode-003B57?logo=sqlite&logoColor=white)](https://sqlite.org/wal.html)
[![ONNX Runtime](https://img.shields.io/badge/ONNX%20Runtime-1.22.0-005CED?logo=onnx&logoColor=white)](https://onnxruntime.ai/)
[![OpenTelemetry](https://img.shields.io/badge/OpenTelemetry-Metrics%20%26%20Tracing-000000?logo=opentelemetry&logoColor=white)](https://opentelemetry.io/)
[![Prometheus](https://img.shields.io/badge/Prometheus%20%2B%20Grafana-Observability-E6522C?logo=prometheus&logoColor=white)](https://prometheus.io/)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://www.docker.com/)
[![CI](https://github.com/DevYuriVieira/GateSight/actions/workflows/ci.yml/badge.svg)](https://github.com/DevYuriVieira/GateSight/actions/workflows/ci.yml)
[![Automated Tests](https://img.shields.io/badge/Tests-180%20Passing-brightgreen?logo=xunit&logoColor=white)](#21-automated-testing-strategy-istqb-matrix)
[![Benchmarks](https://img.shields.io/badge/Hot%20Path-22.05ns%20%7C%200%20B-blue?logo=dotnet&logoColor=white)](#31-empirical-benchmarks-benchmarkdotnet--k6-load-suite)
[![Quality Gate](https://img.shields.io/badge/Quality%20Gate-Verified-success)](#21-automated-testing-strategy-istqb-matrix)

**Offline-First Edge ANPR / LPR Gate Control Engine — Sub-50ms Deterministic Barrier Architecture**  
*A single-node, low-GC .NET 10 edge inference and access-control engine engineered for deterministic barrier decisions, zero-allocation Mercosul normalization, lock-free L1 `FrozenDictionary` caching, SQLite WAL outbox durability, and optional `ParkMesh` integration.*

[🇺🇸 English](#-english) &nbsp;•&nbsp; [🇧🇷 Português](#-português)

</div>

---

## Visual Preview

<p align="center">
  <img src="docs/screenshots/desktop-console.png" alt="GateSight Edge ANPR/LPR Operator Console" width="92%" />
</p>

---

<a name="-english"></a>
# 🇺🇸 English

## Executive Engineering Summary

| Engineering Area | Implementation in GateSight |
|---|---|
| **Architecture** | Clean Architecture + Domain-Driven Design (DDD) packaged as a single-node edge process (`GateSight.Domain` has zero external NuGet dependencies) |
| **Runtime & Platform** | .NET 10 (`net10.0`) / C# 14 / ASP.NET Core 10 Minimal APIs (`TreatWarningsAsErrors=true`) |
| **Hot-Path Memory Discipline** | Zero-LOH ingestion via `ArrayPool<byte>.Shared` (`Convert.TryFromBase64Chars`), NCHW tensor pooling via `ArrayPool<float>.Shared`, in-place `Span<Detection>` NMS (`0 B`), and `ReadOnlySpan<char>` normalization (`0 B` on `TryNormalize` and noise) |
| **L1 Policy Cache** | Immutable `FrozenDictionary<string, PlatePolicy>` read lock-free via `Volatile.Read` (`4.65 ns` string / `11.46 ns` Span hit across 10k policies) and swapped atomically via `Interlocked.Exchange` behind `PolicySyncGate` |
| **ANPR Inference Engine** | Dual-stage Detector + CTC OCR via pooled `Microsoft.ML.OnnxRuntime` (`OnnxSessionPool` with atomic reference counting + warmup) and zero-setup `DeterministicAnprEngine` + native `Rgb24PngEncoder` |
| **Plate Normalization** | Strict Brazilian **Mercosul (`LLLNLNN`)** and **Legacy (`LLLNNNN`)** grammar over `ReadOnlySpan<char>`, immutable position-4 disambiguation, max 2 OCR confusion corrections (`-0.03` penalty each) |
| **Multi-Frame Consensus** | Sliding temporal window (`450 ms`) per lane with confidence-weighted voting, runner-up tie protection, 2-frame consecutive fast-track (`>= 0.97`), `MaxClockSkewMs = 2000` clamping, and `MaxTrackedGates = 64` LRU eviction |
| **Anti-Passback & Locking** | Per-`(GateId, Plate)` `15 s` cooldown (`AntiPassbackGuard` capped at `4,096` entries with 64-write auto-purge) + fixed 64-stripe lock array in `GateDecisionEngine` (`O(1)` lock memory) |
| **Data Persistence** | Disk-backed SQLite in `WAL` mode (`synchronous = NORMAL`, `busy_timeout = 3000`) with persistent serialized writer connection (`SemaphoreSlim(1, 1)`) and atomic `RETURNING version` policy upserts |
| **Single-Process Safety** | Exclusive OS file lock (`<db>.lock` via `FileShare.None`, `FileOptions.DeleteOnClose`) acquired on `InitializeAsync` to prevent accidental multi-process split-brain |
| **Transactional Outbox** | `gate_passages` and `outbox_events` committed in the exact same SQLite ACID transaction (`sqliteCommitMs` measured and persisted cleanly) |
| **Outbox Concurrency & Offline Zero-Churn** | `GetDueOutboxMessagesAsync` executes a transactional 30s `next_attempt_utc` claim lease; simulated outages pause worker polling and defer pending rows to `MaxDelay` (`30 s`) without burning `max_attempts` or disk writes |
| **Downstream Integration** | Decoupled `ISyncTarget` port: standalone `LocalSinkTarget` by default, or `ParkMeshAllocationSyncTarget` (`IHttpClientFactory`, `POST /api/parking/allocations` with `X-Tenant-Id` and `Idempotency-Key`, treating `409 Conflict` as idempotent success) |
| **Delivery Semantics & Retries** | Bounded at-least-once delivery (`MaxAttempts = 10`, `Guid.CreateVersion7`), `SyncRetryPolicy` exponential backoff (`1s → 30s`, `±20%` jitter), terminal `DeadLetter` isolation, and `/api/sync/dead-letter/replay` |
| **Actuation Ordering Policy** | Configurable physical **Fail-Open** (`Gate:RequireAuditBeforeOpen=false`, default) vs. high-security **Audit-First / Fail-Closed** (`true`, requires durable WAL commit before barrier pulse) |
| **Data Lifecycle & WAL Retention** | `EdgeRetentionWorker` periodically purges `Sent` outbox rows (`> 7 days`), purges historical `gate_passages` (`> 30 days`), and executes `PRAGMA wal_checkpoint(TRUNCATE)` |
| **Error Handling** | Standardized RFC 9457 `ProblemDetails` (`application/problem+json`) with `traceId` across `400`, `401`, `404`, `413`, `429`, and `503` responses (zero SQL or stack-trace leaks) |
| **Authentication & Zero-Trust Privacy** | Constant-time `CryptographicOperations.FixedTimeEquals` `X-Api-Key` on all mutating/actuation routes, optional `Security:ProtectReadEndpoints` for LGPD/Zero-Trust reads & SSE, and `escapeHtml()` Stored XSS protection |
| **Runtime Defense** | Kestrel `16 MB` ceiling + per-route body limit middleware (`512 KB` default JSON, `2 MB` bulk policy, `16 MB` frames → HTTP `413`) + `TokenBucketRateLimiter` (`300 req/s` → HTTP `429` + `Retry-After`, exempting `/health/*` & `/metrics`) |
| **Real-Time Streaming** | Header-authenticated `fetch` + `ReadableStream` SSE client (`X-Api-Key` header only, zero query-string secrets) consuming `/api/gate/stream` with `DropOldest` per-subscriber backpressure |
| **Observability & Tracing** | OpenTelemetry `Meter` (`GateSight.Metrics`, bounded 64-gate Prometheus cardinality) + `ActivitySource` (`GateSight.Pipeline`, OTLP export) + pre-provisioned Grafana dashboard + `/health/live` & `/health/ready` |
| **Visual Edge Console** | Zero-build HTML5 Canvas 2D operator console (`web/`) with real-time bounding boxes, animated barrier arm, sub-50ms stage budget bar, offline WAL toggle, and L1 Policy Manager |
| **Automated Testing & Quality Gates** | **180 / 180 passing tests** (`140` unit + `40` integration, system, acceptance, chaos, NFR, contract, regression, maintenance) organized via ISTQB traits + Coverlet Cobertura coverage (`98.0%` Storage, `94.0%` Domain) |
| **Benchmarks & Load Suite** | Empirical `BenchmarkDotNet v0.14.0` baseline (`22.05 ns | 0 B` Normalize+Lookup, `137.22 µs | 0 B` NCHW Preprocess, `120.94 µs` WAL commit) + 4 `k6` load, 40-VU spike, and offline-chaos scripts |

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

**GateSight** is an offline-first edge ANPR/LPR (Automatic Number Plate Recognition) barrier and access-control engine engineered to withstand the harsh real-world constraints of commercial parking plazas, residential condominiums, logistics hubs, and free-flow toll/gate lanes.

Edge barrier engineering is fundamentally different from conventional cloud CRUD services. At a high-volume shopping center or freight terminal during rush hour, a vehicle approaches the inductive loop every few seconds while the overhead IP camera streams 15–30 RGB24 frames per second. Cellular or broadband links on industrial gates drop unpredictably, night-time headlights glare across wet Mercosul license plates, and low-cost embedded IPCs run with tight CPU/eMMC flash budgets. In this physical reality, typical enterprise architectures fail across four exact failure modes:

1. **Network Dependency on the Critical Path:** Executing a synchronous HTTP or gRPC lookup against a central cloud server before opening a barrier stalls traffic lanes whenever WAN latency spikes, DNS flaps, or upstream dependencies return HTTP `503`. GateSight guarantees autonomous sub-50ms decisions directly at the barrier node with zero network calls on the ingress critical path.
2. **Single-Frame Optical False Negatives:** Motion blur, rain, and oblique camera geometry regularly cause single-frame OCR misreads (such as `ABC1D28` instead of `ABC1D23`, or `4BC1D23` instead of `ABC1D23`). Naively evaluating a single frame either locks out valid monthly subscribers or degrades access accuracy. GateSight solves this through strict positional Mercosul/Legacy normalization combined with a temporal weighted sliding-window consensus engine.
3. **Garbage Collection Tail Latency Under Video Bursts:** Allocating a fresh `320×180×3` pixel array (`172,800 B`), a `320×320×3` float tensor (`1,228,800 B`), and intermediate candidate strings per frame pushes allocations straight onto the .NET Large Object Heap (`>= 85,000 B`), triggering unpredictable Gen2 stop-the-world pauses. GateSight eliminates hot-path GC jitter by pooling RGB24 and NCHW buffers via `ArrayPool<T>` and running normalization, NMS, and L1 lookups directly on `Span<T>`.
4. **Silent Audit Loss Across Power or Link Outages:** Volatile in-memory queues drop passage records and downstream bay allocation events whenever an edge host suffers an abrupt power cycle during an internet blackout. GateSight unifies passage audits and integration events inside a single disk-backed SQLite `WAL` transaction, guarded by an OS-level process lock (`.db.lock`) and drained idempotently when connectivity resumes.

---

## 2. Core Capabilities

### Mercosul & Legacy Plate Grammar Engine (`GateSight.Domain.Plates`)
- Validates Brazilian **Mercosul (`LLLNLNN`)** and **Legacy (`LLLNNNN`)** plates cleanly on `ReadOnlySpan<char>` (`TryNormalize` allocates `0 B`).
- Strips arbitrary separators (`-`, whitespace, punctuation) and enforces an immutable position-4 discriminator so a Mercosul letter (`O`) is never silently rewritten into a Legacy digit (`0`) or vice versa.
- Recovers up to 2 position-specific optical confusions (`0↔O`, `8↔B`, `1↔I`, `5↔S`, `2↔Z`, `4↔A`, `6↔G`) while applying a `-0.03` confidence penalty per correction.

### Sliding-Window Multi-Frame Consensus (`GateSight.Domain.Consensus`)
- Aggregates valid frame observations per `gateId` inside a `450 ms` sliding temporal window (`MinVotesRequired = 3`, `MinWeightedScore = 2.40`).
- Short-circuits via **2-frame consecutive fast-track** when consecutive readings agree with confidence `>= 0.97`.
- Blocks premature barrier actuation on exact runner-up ties and clamps future camera clock skew (`MaxClockSkewMs = 2000`) so a misconfigured NTP clock never blinds a lane.

### Lock-Free L1 Policy Cache & Bulk Sync (`GateSight.Storage.Cache`)
- Serves `Authorized`, `Vip`, and `Blacklisted` access rules (`VehicleType`, `OwnerLabel`, `ValidUntilUtc`) from an immutable `FrozenDictionary<string, PlatePolicy>` read via `Volatile.Read` (`4.65 ns` string / `11.46 ns` Span across 10,000 rules).
- Supports single-plate updates (`PUT /api/policies/{plate}`) with SQLite `RETURNING version`, transactional batch sync up to 5,000 policies (`POST /api/policies/bulk`), and strict L2→L1 linearizability via `PolicySyncGate`.

### Anti-Passback Guard & Striped Decision Engine (`GateSight.Domain.Policies` & `Decisions`)
- Supports both `StrictWhitelistOnly` (corporate/subscriber gates) and `OpenVisitorAllowed` (public ticketed entries while keeping `Blacklisted` vehicles blocked).
- Debounces duplicate triggers for `(GateId, Plate)` during a `15 s` cooldown (`AntiPassbackGuard` capped at `4,096` entries) inside a fixed 64-stripe lock array (`GateDecisionEngine`).

### Offline-First SQLite WAL & Optional `ParkMesh` Sync (`GateSight.Storage` & `Application.Sync`)
- Commits `gate_passages` and `outbox_events` atomically in a single SQLite `WAL` transaction (`~121 µs`) with exact persisted `sqliteCommitMs`.
- Drains queued events asynchronously via `OutboxSyncWorker` (using `30 s` transactional lease claims and jittered exponential backoff) to `LocalSinkTarget` or `ParkMeshAllocationSyncTarget`.

### Zero-Build Visual Edge Console (`web/`)
- Ships a dark-mode operator dashboard served directly at `/` featuring an HTML5 Canvas 2D camera viewport, bounding box overlays, raw vs. corrected OCR strip, animated barrier arm, stacked sub-50ms stage latency bar, offline WAL toggle, and inline L1 Policy Manager.

---

## 3. System Architecture

GateSight executes inside a single cohesive `.NET 10` edge host process where ingress, inference, domain consensus, L1 lookup, actuator dispatch, and durable WAL commits stay isolated from external network conditions:

```mermaid
flowchart TD
    subgraph IngressLayer ["1. Ingress & Runtime Defense Layer"]
        Client["IP Camera / HTTP Producer / Edge Console"]
        RateLimit["TokenBucketRateLimiter (300 req/s → HTTP 429)"]
        BodyGuard["Per-Route MaxRequestBody Guard (512KB / 2MB / 16MB → HTTP 413)"]
        AuthFilter["ApiKey / ReadApiKey Filter (FixedTimeEquals)"]
    end

    subgraph InferencePipeline ["2. Bounded Ingestion & ANPR Pipeline"]
        SyncRoute["POST /api/gate/frames & /simulate/*"]
        AsyncChannel["FrameIngestionChannel (Bounded DropOldest, cap=16)"]
        Worker["FrameConsumerWorker (Graceful Drain)"]
        Preproc["RgbToTensorPreprocessor (ArrayPool(byte) and ArrayPool(float))"]
        Engine{"OnnxAnprEngine (Pooled) / DeterministicAnprEngine"}
        NmsCtc["NonMaxSuppression (Span) + CtcGreedyDecoder (NaN-Safe)"]
    end

    subgraph DomainCore ["3. Zero-Dependency Domain Core"]
        Normalizer["MercosulPlateNormalizer (ReadOnlySpan, 0 B)"]
        Consensus["MultiFrameConsensusAggregator (450ms Window, Skew Clamp)"]
        PolicyL1["FrozenPolicyCache (Volatile.Read / Interlocked.Exchange)"]
        AntiPass["AntiPassbackGuard (15s Cooldown, max=4096)"]
        Decision["GateDecisionEngine (64-Stripe Lock)"]
    end

    subgraph PersistenceAndActuation ["4. Hardware Actuation & Durable SQLite WAL"]
        Actuator["IBarrierActuator (Simulated / Physical Relay Hook)"]
        Store[("SqliteEdgeStore (WAL + Dedicated Writer + .db.lock)")]
        Passages["gate_passages (Full Stage Latency Audit)"]
        Outbox["outbox_events (Pending / Sent / DeadLetter)"]
    end

    subgraph AsyncTelemetry ["5. Async Outbox Relay & Observability"]
        SyncWorker["OutboxSyncWorker (30s Atomic Lease Claim)"]
        Retry["SyncRetryPolicy (1s..30s + 20% Jitter)"]
        Target["ParkMeshAllocationSyncTarget (IHttpClientFactory) / LocalSink"]
        Retention["EdgeRetentionWorker (Purge + WAL TRUNCATE Checkpoint)"]
        Obs["SSE Stream (/api/gate/stream) + Prometheus (/metrics) + OTLP"]
    end

    Client --> RateLimit --> BodyGuard --> AuthFilter
    AuthFilter --> SyncRoute
    AuthFilter -->|"HTTP 202"| AsyncChannel --> Worker
    SyncRoute --> Preproc
    Worker --> Preproc
    Preproc --> Engine --> NmsCtc --> Normalizer --> Consensus --> Decision
    PolicyL1 -.->|"0 B Span Lookup"| Decision
    AntiPass -.->|"Cooldown Check"| Decision
    Decision -->|"Fail-Open or Audit-First"| Actuator
    Decision -->|"Single ACID TX"| Store
    Store --> Passages
    Store --> Outbox
    SyncWorker -->|"1. Claim Lease"| Outbox
    SyncWorker -->|"2. Dispatch (Idempotency-Key)"| Target
    Target -.->|"5xx / Timeout"| Retry --> Outbox
    Retention -.->|"Periodic Cleanup"| Store
    Decision -.-> Obs
```

---

## 4. Clean Architecture

GateSight enforces strict inward-pointing dependencies across five modular assemblies so domain invariants never depend on SQLite, ONNX Runtime, or ASP.NET Core:

```text
      ┌────────────────────────────────────────────────────────────┐
      │                    GateSight.Edge.Api                      │
      │  Minimal APIs, Rate/Payload Guards, Workers, SSE, ParkMesh │
      └───────┬──────────────────────────┬──────────────────┬──────┘
              │                          │                  │
              ▼                          ▼                  ▼
 ┌─────────────────────┐    ┌───────────────────────┐   ┌───────────────────────┐
 │ GateSight.Inference │    │   GateSight.Storage   │   │ GateSight.Application │
 │  ArrayPool, NMS,    │    │  FrozenPolicyCache L1 │   │  Pipeline, Channel,   │
 │  CTC, ONNX, PNG     │───▶│  SqliteEdgeStore WAL  │◄──│  OutboxSync, Metrics  │
 └────────────┬────────┘    └────────────┬──────────┘   └──────────┬────────────┘
              │                          │                         │
              └──────────────────────────┼─────────────────────────┘
                                         ▼
                        ┌──────────────────────────────────┐
                        │         GateSight.Domain         │
                        │  Zero External NuGet Packages    │
                        │  Plates, Consensus, AntiPassback │
                        └──────────────────────────────────┘
```

### Layer Breakdown

- **[GateSight.Domain](src/GateSight.Domain):** Contains [`MercosulPlateNormalizer`](src/GateSight.Domain/Plates/MercosulPlateNormalizer.cs), [`MultiFrameConsensusAggregator`](src/GateSight.Domain/Consensus/MultiFrameConsensusAggregator.cs), [`AntiPassbackGuard`](src/GateSight.Domain/Policies/AntiPassbackGuard.cs), [`GateDecisionEngine`](src/GateSight.Domain/Decisions/GateDecisionEngine.cs), and domain event contracts. Zero NuGet dependencies and pure `TimeProvider` determinism.
- **[GateSight.Application](src/GateSight.Application):** Defines ports (`IAnprEngine`, `IPolicyCache`, `IEdgeStorage`, `IBarrierActuator`, `ISyncTarget`) and orchestrates [`GateProcessingPipeline`](src/GateSight.Application/Pipeline/GateProcessingPipeline.cs), [`FrameIngestionChannel`](src/GateSight.Application/Pipeline/FrameIngestionChannel.cs), [`PipelineMetrics`](src/GateSight.Application/Pipeline/PipelineMetrics.cs), and [`OutboxSyncService`](src/GateSight.Application/Sync/OutboxSyncService.cs).
- **[GateSight.Inference](src/GateSight.Inference):** Houses [`RgbToTensorPreprocessor`](src/GateSight.Inference/Preprocessing/RgbToTensorPreprocessor.cs), [`NonMaxSuppression`](src/GateSight.Inference/Postprocessing/NonMaxSuppression.cs), [`CtcGreedyDecoder`](src/GateSight.Inference/Postprocessing/CtcGreedyDecoder.cs), [`OnnxSessionPool`](src/GateSight.Inference/Onnx/OnnxSessionPool.cs), [`OnnxAnprEngine`](src/GateSight.Inference/Onnx/OnnxAnprEngine.cs), [`SyntheticPlateFrameGenerator`](src/GateSight.Inference/Synthetic/SyntheticPlateFrameGenerator.cs), and [`Rgb24PngEncoder`](src/GateSight.Inference/Synthetic/Rgb24PngEncoder.cs).
- **[GateSight.Storage](src/GateSight.Storage):** Implements L1 [`FrozenPolicyCache`](src/GateSight.Storage/Cache/FrozenPolicyCache.cs) and L2 [`SqliteEdgeStore`](src/GateSight.Storage/Sqlite/SqliteEdgeStore.cs) with [`SchemaInitializer`](src/GateSight.Storage/Sqlite/SchemaInitializer.cs) and [`SqliteConnectionFactory`](src/GateSight.Storage/Sqlite/SqliteConnectionFactory.cs).
- **[GateSight.Edge.Api](src/GateSight.Edge.Api):** Host process wiring Minimal API endpoints, `ApiKeyEndpointFilter`, `ReadApiKeyEndpointFilter`, Kestrel body/rate guards, hosted workers (`FrameConsumerWorker`, `OutboxSyncWorker`, `EdgeRetentionWorker`, `EdgeBootstrapHostedService`), `SseEventStreamHub`, `ParkMeshAllocationSyncTarget`, and `web/`.

---

## 5. Domain Model

```mermaid
classDiagram
    class LicensePlate {
        <<Value Object>>
        +string Value
        +PlateFormat Format
        +TryParse(raw) bool
    }

    class PlateNormalizationResult {
        <<Value Object>>
        +bool IsValid
        +string NormalizedPlate
        +PlateFormat Format
        +int CorrectionCount
        +double AdjustedConfidence
    }

    class FrameObservation {
        <<Value Object>>
        +string GateId
        +string Plate
        +PlateFormat Format
        +double AdjustedConfidence
        +BoundingBox BoundingBox
        +DateTimeOffset TimestampUtc
        +bool IsValid
    }

    class ConsensusResult {
        <<Value Object>>
        +ConsensusStatus Status
        +string GateId
        +string WinningPlate
        +int VotesCount
        +double WeightedScore
        +double ConsolidatedConfidence
        +bool IsFastTrack
    }

    class PlatePolicy {
        <<Entity>>
        +string Plate
        +AccessRule AccessRule
        +VehicleType VehicleType
        +string OwnerLabel
        +Nullable~DateTimeOffset~ ValidUntilUtc
        +int Version
        +IsExpiredAt(utcNow) bool
    }

    class GateDecision {
        <<Aggregate Outcome>>
        +Guid PassageId
        +string GateId
        +string Plate
        +DecisionOutcome Outcome
        +DecisionReason Reason
        +BarrierState BarrierState
        +bool ShouldOpenBarrier
        +bool ShouldPersistAudit
        +bool ShouldEnqueueOutbox
        +DateTimeOffset DecidedAtUtc
    }

    class VehicleAdmittedEvent {
        <<Domain Event>>
        +Guid EventId
        +Guid PassageId
        +string GateId
        +string Plate
        +string VehicleType
        +DateTimeOffset CapturedAtUtc
    }

    class VehicleDeniedEvent {
        <<Domain Event>>
        +Guid EventId
        +Guid PassageId
        +string GateId
        +string Plate
        +string Reason
        +DateTimeOffset CapturedAtUtc
    }

    FrameObservation --> PlateNormalizationResult : normalized from OCR
    ConsensusResult "1" o-- "0..*" FrameObservation : aggregates window
    GateDecision --> ConsensusResult : evaluates winner
    GateDecision --> PlatePolicy : matches L1 rule
    GateDecision --> VehicleAdmittedEvent : emits on Allow
    GateDecision --> VehicleDeniedEvent : emits on Deny
```

### Decision Lifecycle State Machine

```mermaid
stateDiagram-v2
    [*] --> Pending: Valid Plate and Confidence ≥ 0.65
    [*] --> DroppedInvalid: Invalid Format or above 2 OCR Corrections
    [*] --> DroppedLowConfidence: Confidence below 0.65 or NaN
    Pending --> Pending: Evict Entries Older Than 450ms
    Pending --> Reached: 2 Consecutive Reads ≥ 0.97 (Fast-Track)
    Pending --> Reached: Votes ≥ 3 and WeightedScore ≥ 2.40 (No Tie)
    Reached --> DebounceIgnored: Cooldown Active in AntiPassbackGuard
    Reached --> DenyBlacklisted: Rule == Blacklisted
    Reached --> Allow: Rule == Authorized / Vip or OpenVisitorAllowed
    Reached --> DenyUnknown: StrictWhitelistOnly and Missing / Expired
    DebounceIgnored --> [*]: Ignored (No Barrier Pulse / No DB Write)
    Allow --> [*]: Open Barrier + WAL Audit + Outbox Pending
    DenyBlacklisted --> [*]: Keep Closed + WAL Audit + Outbox Pending
    DenyUnknown --> [*]: Keep Closed + WAL Audit + Outbox Pending
```

---

## 6. Business Rules & Consistency

GateSight applies a dual-tier consistency model separating lock-free hot-path evaluation from ACID edge persistence:

```text
Incoming Camera Frame (RGB24 / Base64)
       │
       ▼
[ Domain In-Memory Hot Path ] ── Zero-allocation Span grammar, 450ms sliding consensus,
       │                         clock-skew clamping, tie protection, L1 FrozenDictionary,
       │                         15s Anti-Passback guard (< 1 ms combined latency)
       ▼
[ SQLite WAL ACID Engine ]    ── Exclusive OS .db.lock, single-TX gate_passages + outbox_events,
                                 UNIQUE idempotency_key, atomic RETURNING version
```

### Positional OCR Disambiguation Rules

| Character Position | Valid Domain Set | Automatic Ambiguity Corrections | Mutation Penalty |
| :---: | :---: | :--- | :---: |
| `0`, `1`, `2` | `A–Z` | `0→O`, `1→I`, `2→Z`, `4→A`, `5→S`, `6→G`, `8→B` | `-0.03` per char |
| `3` | `0–9` | `O/Q/D→0`, `I/L→1`, `Z→2`, `A→4`, `S→5`, `G→6`, `T→7`, `B→8` | `-0.03` per char |
| `4` *(Format Pivot)* | `A–Z` *(Mercosul)* or `0–9` *(Legacy)* | **Never corrected** (immutable discriminator) | `0` |
| `5`, `6` | `0–9` | `O/Q/D→0`, `I/L→1`, `Z→2`, `A→4`, `S→5`, `G→6`, `T→7`, `B→8` | `-0.03` per char |

### Core Engineering Rationales

#### 1. Why Position-4 Immutability Matters
In Brazil, old Legacy plates (`ABC1023`) and Mercosul plates (`ABC1O23`) share identical prefix/suffix positions except at index `4`. Mutating index `4` across letters and digits creates cross-format collisions between distinct registered vehicles. Fixing position `4` as an immutable format discriminator guarantees deterministic separation between Legacy and Mercosul fleets (verified in `REG01`).

#### 2. Why Clock-Skew Clamping Prevents Lane Freeze
Sliding-window consensus tracks `LatestTimestamp` to prune stale frames (`< referenceNow - 450ms`). Without bounds checking, a single frame carrying a skewed future camera timestamp (`+10 minutes`) would push `cutoff` into the future, causing all normal wall-clock frames to be discarded as expired until real time caught up. Clamping incoming timestamps above `wallNow + MaxClockSkewMs (2000 ms)` keeps lanes immune to NTP jumps.

#### 3. Physical Fail-Open vs. Strict Audit-First (`Gate:RequireAuditBeforeOpen`)
- **`false` *(Default — Commercial Parking Priority)*:** Actuates `IBarrierActuator` immediately once consensus decides `Allow`, then commits the audit + outbox row to SQLite WAL (~`0.12 ms`). Drivers are never physically trapped inside a lane if SD/eMMC flash storage wears out.
- **`true` *(High-Security / Bonded Gates)*:** Commits `gate_passages + outbox_events` to SQLite WAL before pulsing the barrier relay, guaranteeing zero un-audited openings even if disk storage fails mid-transaction (verified in `REG04`).

---

## 7. SQLite WAL & Edge Persistence

GateSight initializes SQLite in `WAL` mode once per host boot inside [`SqliteConnectionFactory`](src/GateSight.Storage/Sqlite/SqliteConnectionFactory.cs) and [`SchemaInitializer`](src/GateSight.Storage/Sqlite/SchemaInitializer.cs):

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -16000;
```

### Physical Database Schema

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

### Storage Design Rationales

#### 1. Dedicated Serialized Writer Connection (`ADR-008`)
Opening a fresh pooled connection and executing `PRAGMA journal_mode = WAL` on every passage adds avoidable lock/header verification overhead under high burst rates. `SqliteEdgeStore` keeps one dedicated `_writerConnection` protected by `SemaphoreSlim(1, 1)` while concurrent HTTP reads and metrics queries use lightweight WAL reader connections (`0` read-vs-write blocking).

#### 2. Partial Indexing for Outbox Polling (`ix_outbox_events_pending`)
Even after months of edge operation with hundreds of thousands of `Sent` audit records, the partial index `WHERE status = 'Pending'` keeps only active undelivered rows indexed in memory (`O(log P)` where `P` is backlog size), guaranteeing sub-millisecond outbox claims during normal traffic.

#### 3. Exact Persisted `SqliteCommitMs` & Dual-Table Flash Retention
`RecordPassageAndOutboxAsync` measures full transaction commit duration with `Stopwatch.GetTimestamp()` and writes the exact `total_latency_ms` (`Preprocess + Detect + OCR + Decision + SqliteCommitMs`) so historical `/api/gate/passages` reports match live SSE events (`REG03`). Meanwhile, `EdgeRetentionWorker` periodically deletes aged `Sent` outbox rows (`> 7 days`), deletes aged `gate_passages` (`> 30 days`), and issues `PRAGMA wal_checkpoint(TRUNCATE)` so `.db-wal` never exhausts embedded eMMC capacity (`MAINT03`).

---

## 8. Concurrency Control & Low-GC Engineering

### 1. Lock-Free L1 Policy Lookups & Linearizable L2↔L1 Sync
`FrozenPolicyCache` keeps active authorization rules in a read-optimized `FrozenDictionary<string, PlatePolicy>` using `StringComparer.Ordinal`:
- **Read path (`0 B` allocated):** Reads `_snapshot` via `Volatile.Read` and queries `snapshot.GetAlternateLookup<ReadOnlySpan<char>>()` directly from normalized stack characters without allocating a temporary `string`.
- **Write path (`PolicySyncGate`):** `POST /api/policies/bulk`, `PUT /api/policies/{plate}`, and `DELETE /api/policies/{plate}` acquire `PolicySyncGate`, commit to SQLite using atomic `INSERT ... ON CONFLICT DO UPDATE ... RETURNING version`, ignore stale version regressions, and swap `_snapshot` via `Interlocked.Exchange` (`REG04`).

### 2. Fixed 64-Stripe Locking & Bounded State Ceilings
- `GateDecisionEngine` serializes per-lane decisions over a pre-allocated `Lock[64]` stripe array hashed by `GateId` (`0 B` heap allocation regardless of how many gates appear).
- `MultiFrameConsensusAggregator` enforces `MaxGateIdLength = 64` and `MaxTrackedGates = 64` (evicting the least active gate on saturation).
- `AntiPassbackGuard` bounds tracked cooldowns at `MaxTrackedEntries = 4,096` and auto-purges expired entries every 64 writes.

### 3. Zero-LOH Frame Ingestion (`ArrayPool<byte>` + `ArrayPool<float>`)
A standard `320×180` RGB24 frame occupies `172,800 bytes` (`> 85,000 B` .NET LOH threshold). Both [`GateEndpoints`](src/GateSight.Edge.Api/Endpoints/GateEndpoints.cs) (using `Convert.TryFromBase64Chars` directly into pooled buffers) and [`SyntheticPlateFrameGenerator`](src/GateSight.Inference/Synthetic/SyntheticPlateFrameGenerator.cs) rent pixel arrays from `ArrayPool<byte>.Shared` (`IsPooledBuffer = true`) and guarantee `ReleaseBuffer()` on synchronous completion, `BoundedChannel` `DropOldest` eviction, or `FrameConsumerWorker` exit.

### 4. Exclusive OS Single-Process Lock (`.db.lock`) & ONNX Ref-Counting
```csharp
_instanceLockStream = new FileStream(
    $"{_connectionFactory.DatabaseFullPath}.lock",
    FileMode.OpenOrCreate,
    FileAccess.ReadWrite,
    FileShare.None,
    bufferSize: 1,
    FileOptions.DeleteOnClose);
```
- Prevents two local container instances or processes from accidentally mounting the same SQLite database (`REG05`).
- `OnnxSessionPool` tracks active rentals with lock-free atomic reference counting (`TryRetain` / `ReleaseRef`), guaranteeing native C++ `InferenceSession` objects are never disposed while executing `Run()`.

---

## 9. Embedded ONNX Runtime & Synthetic Fallback

```mermaid
flowchart LR
    Frame["RGB24 Frame (W x H)"] --> DetPre["RgbToTensorPreprocessor (320x320 NCHW, ArrayPool(float))"]
    DetPre --> DetRun["ONNX Detector Session Pool (IntraOp Threads + Warmup)"]
    DetRun --> Nms["NonMaxSuppression.FilterInPlace (Span(Detection), NaN-Safe)"]
    Nms -->|"Best Plate ROI"| OcrPre["ROI Crop Preprocess (128x64 NCHW, ArrayPool(float))"]
    OcrPre --> OcrRun["ONNX OCR Session Pool"]
    OcrRun --> Ctc["CtcGreedyDecoder (stackalloc, long bounds, NaN-Safe)"]
    Ctc --> Result["AnprInferenceResult (Raw OCR + Combined Confidence + Stage Timings)"]
```

- **Pluggable Local Weights (`models/`):** Setting `Inference:Provider = "Auto"` (default) automatically activates real `Microsoft.ML.OnnxRuntime` inference whenever `models/plate-detector.onnx` and `models/plate-ocr.onnx` exist.
- **Startup Warmup (`EdgeBootstrapHostedService`):** Invokes `IAnprEngine.WarmupAsync` (`WarmupIterations = 3`) on boot before `/health/ready` transitions to `200 OK` (`OnnxWarmupHostedService` is also provided in `GateSight.Inference` for standalone worker hosting).
- **Zero-Setup Synthetic Fallback (`DeterministicAnprEngine`):** Renders real Mercosul plates onto RGB24 frames (with deterministic box blur, sensor noise, and OCR confusion) and runs the exact same `ArrayPool` tensor preprocessing, `Span` NMS, consensus, decision, and SQLite WAL commit path — allowing instant cloning, `dotnet test`, and visual simulation without large model downloads.

---

## 10. Transactional Outbox & Atomic Claim Lease

```text
❌ FLAWED APPROACH (DUAL-WRITE HAZARD):
1. SqliteTransaction.Commit()  ──> GatePassage persisted locally
2. HttpClient.PostAsync()      ──> Network drop or host crash!
Result: Vehicle entered the lane, downstream system never allocated a bay.

✅ ATOMIC TRANSACTIONAL OUTBOX:
1. Same SQLite WAL transaction inserts 'gate_passages' + 'outbox_events' (or rolls back both).
2. OutboxSyncWorker claims due rows atomically with a 30-second lease in 'next_attempt_utc'.
3. ParkMeshAllocationSyncTarget posts with deterministic 'Idempotency-Key'.
4. Row updates to 'Sent' (or schedules backoff retry / terminal DeadLetter).
```

### Atomic Lease Claim (`GetDueOutboxMessagesAsync`)

```sql
BEGIN TRANSACTION;
SELECT event_id, idempotency_key, event_type, payload_json,
       status, attempt_count, max_attempts, next_attempt_utc,
       last_error, created_at_utc, sent_at_utc
FROM outbox_events
WHERE status = 'Pending' AND next_attempt_utc <= $now
ORDER BY next_attempt_utc ASC, created_at_utc ASC
LIMIT $batchSize;

UPDATE outbox_events
SET next_attempt_utc = $leaseUntil
WHERE event_id = $eventId;
COMMIT;
```

- Eliminates duplicate in-flight claims across concurrent drain callers (`REG05`).
- In simulated offline mode (`NetworkFaultToggle`), `OutboxSyncWorker` suspends DB polling and `OutboxSyncService` defers rows to `MaxDelay` (`30 s`) without incrementing `attempt_count`, achieving **zero SQLite write churn** during prolonged outages.

---

## 11. Integration Events & `ParkMesh` Adapter

When `Sync:Target = "ParkMesh"`, admitted passages dispatch asynchronously to `POST {BaseUrl}/api/parking/allocations`:

```mermaid
sequenceDiagram
    autonumber
    participant Sync as OutboxSyncService
    participant DB as SQLite WAL (outbox_events)
    participant PMTarget as ParkMeshAllocationSyncTarget
    participant ParkMesh as ParkMesh Core API

    Sync->>DB: Claim Pending Batch (30s Lease)
    Sync->>PMTarget: SendAsync(VehicleAdmittedEvent)
    PMTarget->>ParkMesh: POST /api/parking/allocations (Idempotency-Key + X-Tenant-Id)
    alt HTTP 201 Created or 409 Conflict
        ParkMesh-->>PMTarget: Allocation Confirmed / Already Recorded
        PMTarget-->>Sync: IsSuccess = true
        Sync->>DB: Mark status = 'Sent'
    else HTTP 408 / 429 / 5xx / Timeout
        ParkMesh-->>PMTarget: Transient Failure
        PMTarget-->>Sync: IsSuccess = false, IsRetryable = true
        Sync->>DB: Increment attempt_count + Exponential Backoff
    else Malformed JSON or Non-Retryable 4xx
        PMTarget-->>Sync: IsSuccess = false, IsRetryable = false
        Sync->>DB: Move to 'DeadLetter'
    end
```

### Sample Persisted Outbox Payloads

#### 1. `VehicleAdmittedEvent` (Persisted on `Allow`)
```json
{
  "eventId": "019a2f3e-8b10-7c4d-9e11-2a3b4c5d6e7f",
  "passageId": "019a2f3e-8b09-7120-8a01-7c9d4e5f1a2b",
  "gateId": "GATE-N1",
  "plate": "ABC1D23",
  "plateFormat": "Mercosul",
  "vehicleType": "EV",
  "confidence": 0.94,
  "decision": "Allow",
  "capturedAtUtc": "2026-11-28T18:10:00Z"
}
```

#### 2. Translated `ParkMesh` Request Body (`POST /api/parking/allocations`)
```json
{
  "gateId": "GATE-N1",
  "vehicleSessionId": "GS-ABC1D23-019a2f3e",
  "vehicleType": "EV",
  "leaseSeconds": 90
}
```

---

## 12. Delivery Semantics & Idempotency

GateSight operates under **Bounded At-Least-Once Delivery**:

```text
[ Outbox row claimed (30s lease) ]
               │
               ▼
[ HTTP 201 Created received from ParkMesh ]
               │
       HOST POWER LOSS BEFORE MarkOutboxSentAsync!
               │
               ▼
[ Lease expires after 30s → Worker re-sends identical Idempotency-Key ]
               │
               ▼
[ ParkMesh returns HTTP 409 Conflict → GateSight marks 'Sent' cleanly ]
```

- Every event receives a time-ordered `Guid.CreateVersion7` `eventId` and a `UNIQUE` `idempotency_key` (`{GateId}:{PassageId:D}`), guaranteeing that replayed retries after crashes never create duplicate parking bay leases.

---

## 13. Retry Policy & Dead Letter Queue (DLQ)

```mermaid
flowchart TD
    Claim["Claim Pending Event (30s Lease)"] --> Offline{"Network Simulated Offline?"}
    Offline -- Yes --> Defer["Defer next_attempt_utc = now + 30s (attempt_count unchanged)"]
    Offline -- No --> Send["Invoke ISyncTarget.SendAsync"]
    Send --> Result{"Success or 409 Conflict?"}
    Result -- Yes --> Sent["UPDATE status = 'Sent', sent_at_utc = now"]
    Result -- No --> Retryable{"IsRetryable and nextAttempt below max_attempts?"}
    Retryable -- Yes --> Backoff["ComputeDelay (1s..30s ± 20% jitter) & Mark Pending"]
    Retryable -- No --> Dlq["Mark status = 'DeadLetter' (Retain last_error)"]
    Dlq -.-> Replay["POST /api/sync/dead-letter/replay → Reset Pending"]
```

### Exponential Backoff Schedule (`SyncRetryPolicy`)

| Attempt # | Base Exponential Delay | Jitter Range (`±20%`) | Outbox State Transition |
| :---: | :---: | :---: | :--- |
| `1` | `1 s` | `0.8 s – 1.2 s` | `Pending` (`attempt_count = 1`) |
| `2` | `2 s` | `1.6 s – 2.4 s` | `Pending` (`attempt_count = 2`) |
| `3` | `4 s` | `3.2 s – 4.8 s` | `Pending` (`attempt_count = 3`) |
| `4` | `8 s` | `6.4 s – 9.6 s` | `Pending` (`attempt_count = 4`) |
| `5` | `16 s` | `12.8 s – 19.2 s` | `Pending` (`attempt_count = 5`) |
| `6 – 9` | `30 s` *(capped at `MaxDelay`)* | `24.0 s – 36.0 s` | `Pending` (`attempt_count = 6..9`) |
| `10` | Terminal Threshold | — | Moves to **`DeadLetter`** (`last_error` saved) |

---

## 14. Failure Scenarios Matrix

| Failure Scenario | Expected System Behavior | Architectural Guarantee |
|---|---|---|
| **Total WAN Outage** | L1 `FrozenDictionary` decides `< 50 ms`; SQLite WAL stores passages + `Pending`; `OutboxSyncWorker` pauses DB polling | Zero barrier stalls & zero offline disk churn |
| **Power Loss Mid-Outage** | Committed WAL rows remain durable on disk; `<db>.lock` closes on OS exit; startup drains all queued rows | Zero lost passages (`EdgePipelineAndOfflineSyncTests`) |
| **Skewed Future Camera Clock** | `MultiFrameConsensusAggregator` clamps timestamps beyond `now + 2000 ms` to wall clock | Lane never freezes waiting for skewed timestamp |
| **Downstream HTTP 503 / 429 / Timeout** | Isolated off critical path; retries with identical `Idempotency-Key` and jittered backoff | Zero duplicate allocations (`409` = success) |
| **Non-Retryable `4xx` / Bad JSON** | `ParkMeshAllocationSyncTarget` returns `IsRetryable = false`; event immediately enters `DeadLetter` | Head-of-line poison messages isolated |
| **Camera Burst Flood (`> 16` queued)** | `BoundedChannel(DropOldest)` evicts stale frames, immediately releases pooled buffers, records drop metric | Bounded RAM & freshest frames processed |
| **Accidental Second Edge Host** | `<db>.lock` (`FileShare.None`) rejects duplicate process with `IOException` | Zero SQLite split-brain (`REG05`) |
| **Concurrent Outbox Claimers** | `GetDueOutboxMessagesAsync` claims batch atomically under 30s lease in single WAL TX | Zero overlapping duplicate dispatches (`REG05`) |
| **Giant JSON Body / Integer Overflow** | Per-route middleware returns `413` above `512 KB`/`2 MB`/`16 MB`; preprocessor enforces `long` bounds & `4096×4096` cap | Immune to LOH DoS & `IndexOutOfRangeException` |
| **API Flood / Brute Force** | `TokenBucketRateLimiter` returns RFC 9457 `429` + `Retry-After` while exempting `/health/*` & `/metrics` | Liveness/readiness probes remain healthy |
| **Flash Failure Under Strict Audit Mode** | `Gate:RequireAuditBeforeOpen = true` throws before `IBarrierActuator.ActuateAsync` | Zero un-audited gate openings (`REG04`) |

---

## 15. REST API Endpoints Inventory & Live SSE Catalog

### Gate Processing & Simulation (`/api/gate`)

| Method | Route | Auth Filter | Body Cap | Purpose | Responses |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `POST` | `/api/gate/frames` | `X-Api-Key` | `16 MB` | Synchronous single-frame RGB24 / synthetic ANPR evaluation | `200`, `400`, `401`, `413`, `429` |
| `POST` | `/api/gate/frames/async` | `X-Api-Key` | `16 MB` | Enqueues frame into `FrameIngestionChannel` (`BoundedChannel`) | `202`, `400`, `401`, `413`, `503` |
| `POST` | `/api/gate/simulate/vehicle` | `X-Api-Key` | `512 KB` | Generates and executes an `N`-frame burst (optional blur/OCR confusion) | `200`, `400`, `401`, `413`, `429` |
| `POST` | `/api/gate/simulate/burst` | `X-Api-Key` | `512 KB` | Sequential mixed burst across `1..30` vehicles | `200`, `400`, `401`, `413`, `429` |
| `GET` | `/api/gate/state` | Optional Read | — | Provider, barrier snapshot, outbox counters, recent passages, rolling percentiles | `200`, `401`, `429` |
| `GET` | `/api/gate/passages?limit=50` | Optional Read | — | Lists persisted passages from SQLite WAL (`limit` clamped to `1..500`) | `200`, `401`, `429` |
| `GET` | `/api/gate/stream` | Optional Read | — | Real-time Server-Sent Events (`text/event-stream`, header auth only) | `200`, `401`, `429` |

### Access Policies (`/api/policies`) — SQLite WAL + Atomic L1 Swap

| Method | Route | Auth Filter | Body Cap | Purpose | Responses |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `GET` | `/api/policies` | Optional Read | — | Lists sorted policies from lock-free `FrozenPolicyCache` (`SnapshotVersion`) | `200`, `401`, `429` |
| `POST` | `/api/policies/bulk` | `X-Api-Key` | `2 MB` | Single-TX batch upsert (up to `5,000` rules) + atomic L1 swap | `200`, `400`, `401`, `413`, `429` |
| `PUT` | `/api/policies/{plate}` | `X-Api-Key` | `512 KB` | Validates & upserts policy (`RETURNING version`) + L1 snapshot swap | `200`, `400`, `401`, `413`, `429` |
| `DELETE` | `/api/policies/{plate}` | `X-Api-Key` | — | Normalized deletion across SQLite WAL & L1 cache | `204`, `401`, `404`, `429` |

### Offline Sync, Diagnostics & Observability (`/api/sync`, `/health`, `/metrics`)

| Method | Route | Auth Filter | Body Cap | Purpose | Responses |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `POST` | `/api/sync/network-mode` | `X-Api-Key` | `512 KB` | Toggles simulated outage (`{"offline": true\|false}`); reconnect drains outbox | `200`, `401`, `429` |
| `GET` | `/api/sync/outbox?limit=50` | Optional Read | — | Returns `pending`, `sent`, `deadLetter` counts and recent items | `200`, `401`, `429` |
| `POST` | `/api/sync/drain` | `X-Api-Key` | `512 KB` | Resets pending timestamps & wakes `OutboxSyncWorker` immediately | `202`, `401`, `429` |
| `POST` | `/api/sync/dead-letter/replay` | `X-Api-Key` | `512 KB` | Moves all `DeadLetter` events back to `Pending` and signals worker | `200`, `401`, `429` |
| `GET` | `/metrics` | Exempt | — | OpenTelemetry Prometheus exposition endpoint | `200` |
| `GET` | `/openapi/v1.json` | Standard | — | Native .NET 10 OpenAPI v3 document | `200` |
| `GET` | `/health/live` | Exempt | — | Process liveness probe | `200` |
| `GET` | `/health/ready` | Exempt | — | Readiness probe verifying ANPR warmup, SQLite `WAL`, and L1 cache | `200`, `503` |

### Concrete Edge cURL Execution Examples

```bash
# 1. Simulate a noisy Mercosul vehicle passage (1 blurry frame + positional OCR confusion)
curl -X POST "http://localhost:5250/api/gate/simulate/vehicle" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: edge-secret-key" \
  -d '{
    "gateId": "GATE-N1",
    "plate": "ABC1D23",
    "frameCount": 4,
    "injectBlurryFrames": 1,
    "injectOcrConfusion": true,
    "includeImageDataUrl": false
  }'

# 2. Enqueue an asynchronous frame onto BoundedChannel (returns 202 Accepted)
curl -X POST "http://localhost:5250/api/gate/frames/async" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: edge-secret-key" \
  -d '{"gateId":"GATE-N1","plateHint":"VIP9Z99","includeImageDataUrl":false}'

# 3. Bulk upsert up to 5,000 policies in one ACID SQLite transaction + atomic L1 swap
curl -X POST "http://localhost:5250/api/policies/bulk" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: edge-secret-key" \
  -d '{
    "items": [
      {"plate": "FLE1A23", "accessRule": "Authorized", "vehicleType": "EV", "ownerLabel": "EV Fleet #1"},
      {"plate": "VIP2B34", "accessRule": "Vip", "vehicleType": "SUV", "ownerLabel": "Director"}
    ]
  }'

# 4. Cut WAN connectivity to test offline SQLite WAL buffering, then restore and drain
curl -X POST "http://localhost:5250/api/sync/network-mode" \
  -H "Content-Type: application/json" -H "X-Api-Key: edge-secret-key" -d '{"offline":true}'
curl -X POST "http://localhost:5250/api/sync/network-mode" \
  -H "Content-Type: application/json" -H "X-Api-Key: edge-secret-key" -d '{"offline":false}'

# 5. Subscribe to header-authenticated live SSE stream
curl -N -H "X-Api-Key: edge-secret-key" "http://localhost:5250/api/gate/stream"
```

### Live SSE Event Catalog (`/api/gate/stream`)

Subscribers receive unidirectional server-to-client SSE events over dedicated `BoundedChannel(64, DropOldest)` queues with 15-second keepalive pings:

| SSE Event | Payload Fields | Console Purpose |
|---|---|---|
| `frame.processed` | `gateId, frameIndex, rawOcr, normalizedPlate, plateFormat, correctionCount, confidence, bbox, imageDataUrl, timingsMs` | Canvas video frame + detection bounding box + raw vs. corrected OCR strip |
| `consensus.updated` | `gateId, status, winningPlate, isFastTrack, candidates[{ plate, votes, weightedScore, averageConfidence }]` | Real-time sliding-window candidate bars |
| `gate.decision` | `passageId, gateId, plate, plateFormat, vehicleType, decision, reason, barrierState, barrierOpened, offlineMode, confidence, votesCount, totalLatencyMs, decidedAtUtc` | Barrier arm animation + real-time passage audit row |
| `sync.state` | `offlineSimulated, pendingCount, sentCount, deadLetterCount, targetMode` | Online/offline status indicator & outbox counters |
| `metrics.tick` | `p50Ms, p95Ms, p99Ms, stageAveragesMs, framesProcessed, totalAllowed, totalDenied, totalDebounced, totalCorrections` | Rolling latency KPIs & stacked sub-50ms stage bar |

```text
event: gate.decision
data: {"passageId":"019a2f3e-8b09-7120-8a01-7c9d4e5f1a2b","gateId":"GATE-N1","plate":"ABC1D23","plateFormat":"Mercosul","vehicleType":"EV","decision":"Allow","reason":"AuthorizedPolicy","barrierState":"Open","barrierOpened":true,"offlineMode":false,"confidence":0.9233,"votesCount":3,"totalLatencyMs":1.482,"decidedAtUtc":"2026-11-28T18:10:00Z"}
```

---

## 16. Error Handling & ProblemDetails (RFC 9457)

All validation failures, authentication rejections, payload limits, rate caps, and unhandled exceptions produce standardized `application/problem+json` responses enriched with `traceId` and zero internal SQL/stack leakage:

| Condition / Failure | HTTP Status | `type` URI | Description |
|---|:---:|---|---|
| Invalid plate / dimensions / JSON params | `400 Bad Request` | `https://gatesight.edge/errors/invalid-*` | Grammar, range, or base64 validation rejection |
| Missing or invalid `X-Api-Key` header | `401 Unauthorized` | `https://gatesight.edge/errors/unauthorized` | Constant-time credential verification failure |
| Policy plate not found on `DELETE` | `404 Not Found` | `https://gatesight.edge/errors/policy-not-found` | Neither SQLite WAL nor L1 snapshot holds the plate |
| Body exceeds per-route ceiling | `413 Payload Too Large` | `https://gatesight.edge/errors/payload-too-large` | Exceeds `512 KB` / `2 MB` / `16 MB` ingress cap |
| Global token bucket exhausted | `429 Too Many Requests` | `https://gatesight.edge/errors/rate-limit-exceeded` | Includes `Retry-After: 1` header |
| Channel closed / host not warmed up | `503 Service Unavailable` | `https://gatesight.edge/errors/channel-closed` | Graceful shutdown or startup warmup incomplete |

### Sample RFC 9457 Payloads

#### 1. Invalid Mercosul Plate (`400 Bad Request`)
```json
{
  "type": "https://gatesight.edge/errors/invalid-plate",
  "title": "Invalid Plate Format",
  "status": 400,
  "detail": "Plate 'INVALID' does not match Brazilian Mercosul (LLLNLNN) or Legacy (LLLNNNN) format.",
  "traceId": "0HN9A7B2C1D4E:00000012"
}
```

#### 2. Missing Credentials (`401 Unauthorized`)
```json
{
  "type": "https://gatesight.edge/errors/unauthorized",
  "title": "Unauthorized",
  "status": 401,
  "detail": "Missing or invalid X-Api-Key credentials.",
  "traceId": "0HN9A7B2C1D4E:00000015"
}
```

#### 3. Oversized Payload Guard (`413 Payload Too Large`)
```json
{
  "type": "https://gatesight.edge/errors/payload-too-large",
  "title": "Payload Too Large",
  "status": 413,
  "detail": "Request body exceeds the 524288 byte limit for '/api/policies/ABC1D23'.",
  "traceId": "0HN9A7B2C1D4E:00000018"
}
```

#### 4. Token-Bucket Rate Limit (`429 Too Many Requests`)
```json
{
  "type": "https://gatesight.edge/errors/rate-limit-exceeded",
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Edge API rate limit exceeded.",
  "traceId": "0HN9A7B2C1D4E:00000021"
}
```

---

## 17. Security, Zero-Trust Read Auth & Runtime Defense

```mermaid
sequenceDiagram
    autonumber
    actor Operator as Web Console / Edge Client
    participant Filter as ApiKey / ReadApiKey Filter
    participant Stream as SseEventStreamHub

    Operator->>Filter: GET /api/gate/stream (Header: X-Api-Key: secret)
    Note over Filter: CryptographicOperations.FixedTimeEquals (Header Only)
    Filter-->>Stream: 200 OK (text/event-stream via ReadableStream)

    Operator->>Filter: GET /api/gate/stream?api_key=secret (No Header)
    Note over Filter: Query-string credentials strictly ignored/banned
    Filter-->>Operator: 401 Unauthorized (RFC 9457)
```

### Defense-in-Depth Hardening Layers
1. **Why Query-String Secrets Are Banned Even on SSE (`ADR-010`):** Native browser `EventSource` cannot attach custom headers, which commonly tempts teams into accepting `?api_key=...` query parameters. URLs leak credentials into reverse-proxy access logs, browser histories, and telemetry. GateSight replaces `EventSource` with an `AbortController`-backed `fetch('/api/gate/stream', { headers: { 'X-Api-Key': ... } })` stream reader (`web/app.js`), allowing `ReadApiKeyEndpointFilter` to reject all URL tokens with `401`.
2. **Stored XSS Neutralization & Input Ceilings:** Every mutable string (`plate`, `ownerLabel`, `decision`, `accessRule`) rendered into the operator DOM passes through `escapeHtml()` before template interpolation, backed by server limits (`OwnerLabel <= 128`, `GateId <= 64` ASCII identifier characters).
3. **Integer Overflow & Payload Amplification Defense:** Both HTTP validation (`GateEndpoints`) and `RgbToTensorPreprocessor` use `long` pixel math (`(long)width * height * 3L`) with a `4096×4096` hard ceiling, stopping crafted dimensions like `50000×50000` (`Int32` overflow) cleanly at `400 Bad Request`. Meanwhile, Kestrel's `16 MB` cap and per-route middleware (`512 KB` / `2 MB` / `16 MB`) stop giant request streams with `413` before JSON deserialization runs.
4. **Probe-Safe Rate Limiting:** `TokenBucketRateLimiter` enforces `300 req/s` (`QueueLimit = 0`, returning `429` + `Retry-After`) across API traffic while explicitly exempting `/health/live`, `/health/ready`, and `/metrics` so container orchestrators never falsely restart a busy edge host.

---

## 18. Observability, OpenTelemetry, Prometheus & Grafana

```mermaid
sequenceDiagram
    autonumber
    participant Pipe as GateProcessingPipeline
    participant Otel as GateSightTelemetry (ActivitySource)
    participant Metrics as PipelineMetrics (Meter)
    participant Prom as Prometheus (/metrics)
    participant Collector as OTLP Collector (Optional)
    participant Graf as Grafana Dashboard

    Pipe->>Otel: StartActivity("gate.process_frame")
    Pipe->>Metrics: Record stage durations, decision, drops, OCR saves
    Otel-->>Collector: Optional OTLP trace span export (OTEL_EXPORTER_OTLP_ENDPOINT)
    Metrics-->>Prom: Exposes /metrics scrape endpoint
    Prom->>Graf: Scrapes gatesight_pipeline_* and gatesight_decisions_total
```

### Prometheus Exposition Series (`/metrics`)

| Metric | Type | Bounded Labels | Meaning |
|---|---|---|---|
| `gatesight_pipeline_stage_duration_ms` | Histogram | `stage` (`preprocess`, `detect`, `ocr`, `decision`, `sqlite_commit`) | Stage execution latency in ms |
| `gatesight_pipeline_total_duration_ms` | Histogram | `provider`, `decision` | End-to-end edge pipeline latency in ms |
| `gatesight_decisions_total` | Counter | `gate_id` *(capped at 64 + `"other"`)*, `outcome`, `offline_mode` | Decisions by outcome & connectivity |
| `gatesight_frames_dropped_total` | Counter | `reason` (`backpressure`, `invalid_plate`, `low_confidence`) | Dropped frame counters |
| `gatesight_ocr_corrections_total` | Counter | `format` (`mercosul`, `legacy`) | Reads saved by positional OCR correction |
| `gatesight_outbox_sync_attempts_total` | Counter | `target`, `result` | Sync outcomes (`success`, `retry`, `dead_letter`) |
| `gatesight_outbox_pending` | Gauge | — | Current pending outbox backlog |

### Pre-Provisioned Grafana Dashboard (`deploy/grafana-dashboard.json`)

| Panel | PromQL Expression | Visualization |
|---|---|---|
| **End-to-End Edge Latency (P50 / P95 / P99)** | `histogram_quantile(0.95, sum(rate(gatesight_pipeline_total_duration_ms_bucket[1m])) by (le))` | Timeseries (50 ms SLA reference) |
| **Per-Stage P95 Latency Breakdown** | `histogram_quantile(0.95, sum(rate(gatesight_pipeline_stage_duration_ms_bucket[1m])) by (le, stage))` | Stacked Stage Breakdown |
| **Decision Rate by Outcome** | `sum(rate(gatesight_decisions_total[1m])) by (outcome)` | Throughput (req/s) |
| **Pending SQLite WAL Outbox Events** | `gatesight_outbox_pending` | Backlog Stat Gauge |
| **Positional OCR Corrections Saved** | `sum(rate(gatesight_ocr_corrections_total[1m])) by (format)` | Accuracy Recovery Rate |
| **Dropped Frames by Reason** | `sum(rate(gatesight_frames_dropped_total[1m])) by (reason)` | Drop & Backpressure Monitor |

### Health Probe Responses

```json
// GET /health/ready -> 200 OK
{
  "status": "ready",
  "provider": "Synthetic",
  "warmedUp": true,
  "sqliteJournalMode": "wal",
  "policyCount": 6
}
```

---

## 19. Zero-Build Visual Edge Console (`web/`)

Served statically by `GateSight.Edge.Api` at `http://localhost:5250/` (`index.html`, `styles.css`, `gate-canvas.js`, `app.js`):
1. **Camera Viewport & Barrier Actuator:** Renders synthetic or submitted plate frames onto HTML5 Canvas 2D with color-coded ROI bounding boxes (`Open` green, `Denied` red, `Closed` amber), raw vs. corrected OCR strip, and smooth animated barrier arm physics.
2. **Multi-Frame Consensus & Edge Controls:** Live weighted voting bars plus one-click triggers for Authorized (`ABC1D23`), Blacklisted (`BAD0X99`), Blur + OCR Confusion, Anti-Passback (`2×`), 10-Vehicle Burst, Async Channel (`202`), Custom Plate simulation, and Network Outage Toggle.
3. **Sub-50ms Latency Budget:** Live P50/P95/P99 cards, stacked stage timing bar (`Preprocess`, `Detect`, `OCR`, `Decision`, `SQLite WAL`), and OCR recovery counter.
4. **Offline WAL & Audit Table:** Live `Pending / Sent / DLQ` outbox counters synchronized via `sync.state` SSE frames and passage history table.
5. **L1 Policy Manager & Session Auth:** Inline `PUT`/`DELETE /api/policies/{plate}` CRUD table (`Snapshot v#`) and header-only `X-Api-Key` session field (`sessionStorage`) shared across REST fetches and the `fetch` SSE stream.

---

## 20. Project Structure

```text
GateSight.sln
├── .github/
│   └── workflows/ci.yml                       # Release build + Unit/Integration tests + Cobertura XML coverage
├── deploy/
│   ├── prometheus.yml                         # Scrape target configuration (:5250/metrics)
│   ├── grafana-datasources.yml                # Automated Prometheus datasource provisioning
│   ├── grafana-dashboards.yml                 # Dashboard directory provider
│   └── grafana-dashboard.json                 # 6-panel GateSight Edge telemetry dashboard
├── docs/
│   ├── ADRS.md                                # Architectural Decision Records (ADR-001 to ADR-010)
│   ├── API-CONTRACTS-AND-INTEGRATION.md       # REST API, SSE catalog, ParkMesh contract & console spec
│   ├── ARCHITECTURE.md                        # System topology & module boundaries
│   ├── BENCHMARKS-PHASE1.md                   # Empirical BenchmarkDotNet report (16 benchmarks)
│   ├── DOMAIN-AND-PIPELINE.md                 # Plate grammar, consensus & latency budget
│   ├── ROADMAP-AND-TESTING.md                 # Execution phases & OpenTelemetry catalog
│   ├── STORAGE-AND-OFFLINE-SYNC.md            # SQLite WAL internals, outbox schema & failure modes
│   └── TESTING-STRATEGY-AND-MATRIX.md         # Full ISTQB pyramid, traits & coverage baseline
├── models/                                    # Local ONNX detector & OCR model directory
├── src/
│   ├── GateSight.Domain/                      # Plates, Consensus, AntiPassbackGuard, GateDecisionEngine, Events
│   ├── GateSight.Application/                 # Ports, GateProcessingPipeline, FrameIngestionChannel, OutboxSyncService, Metrics
│   ├── GateSight.Inference/                   # RgbToTensorPreprocessor, Span NMS, CtcGreedyDecoder, OnnxSessionPool, Synthetic
│   ├── GateSight.Storage/                     # FrozenPolicyCache (L1) & SqliteEdgeStore (WAL, .db.lock, lease claim)
│   └── GateSight.Edge.Api/                    # Minimal APIs, Rate/Body Guards, Hosted Workers, SSE Hub & ParkMesh Target
├── web/                                       # Zero-build Canvas 2D console (index.html, styles.css, app.js, gate-canvas.js)
├── tests/
│   ├── GateSight.UnitTests/                   # 140 unit, ONNX Runtime, Black-Box & White-Box tests
│   ├── GateSight.IntegrationTests/            # 40 integration, system, UAT, smoke, contract, chaos, NFR & regression tests
│   ├── GateSight.Benchmarks/                  # BenchmarkDotNet hot-path & pipeline stage suite
│   └── k6/                                    # k6 smoke, load, 40-VU spike & offline-chaos scripts
├── Dockerfile                                 # Multi-stage .NET 10 runtime image running as non-root `app` user
└── docker-compose.yml                         # Standalone edge + `observability` & `loadtest` Compose profiles
```

---

## 21. Automated Testing Strategy (ISTQB Matrix)

```text
Suite Execution Summary (dotnet test GateSight.sln -c Release):
  Total Automated Tests: 180 (140 Unit + 40 Integration/System/Acceptance/Chaos/NFR/Regression)
  Failed: 0
  Skipped: 0
  Status: 100% GREEN
```

### ISTQB Orthogonal Breakdown ([docs/TESTING-STRATEGY-AND-MATRIX.md](docs/TESTING-STRATEGY-AND-MATRIX.md))

| Dimension | Trait Filter | Coverage & Scope |
|---|---|---|
| **Test Levels** | `TestLevel=Unit\|Integration\|System\|Acceptance` | Component isolation (`MercosulPlateNormalizer`, `FrozenPolicyCache`, `Consensus`, `AntiPassback`), real `OnnxAnprEngine` + `SqliteEdgeStore` WAL integration, `WebApplicationFactory` E2E system flows, and 5 business acceptance scenarios (`UAT01`–`UAT05`) |
| **Test Types** | `TestType=Functional\|NonFunctional\|Smoke\|Contract\|Confirmation\|Regression\|Maintenance` | Full feature validation, Sub-50ms P95 SLA, concurrency load, 1,000-frame channel flood, XSS/SQLi/overflow/`413`/`429` hardening, 5 SSE contracts, `CONF01`–`CONF03`, `REG01`–`REG05`, `MAINT01`–`MAINT03`, and `CHAOS01` network flapping |
| **Design Techniques** | `TestTechnique=BlackBox\|WhiteBox` | Equivalence Partitioning, Boundary Value Analysis, 9-row Decision Tables, State Transitions, plus White-Box branch verification (`GC.GetAllocatedBytesForCurrentThread() == 0`, ONNX in-flight disposal, `.db.lock` split-brain & atomic outbox lease claims) |

### Code Coverage Baseline (`coverlet.collector`, XPlat Cobertura)

| Assembly | Line Coverage | Branch Coverage | Highlights |
|---|---:|---:|---|
| `GateSight.Storage` | **98.0%** | **91.2%** | WAL initialization, atomic passage+outbox, rollback (`REG02`), bulk sync, `.db.lock`, retention |
| `GateSight.Domain` | **94.0%** | **92.6%** | Positional OCR grammar, sliding consensus, clock skew, tie protection, anti-passback, striped locking |
| `GateSight.Application` | **92.2%** | **71.4%** | Pipeline orchestration, fail-open vs. audit-first, bounded channel drops, retry & DLQ sync |
| `GateSight.Inference` | **91.5%** | **72.8%** | Real `Microsoft.ML.OnnxRuntime` pooled sessions + warmup + NCHW/NMS/CTC/PNG + synthetic fallback |
| `GateSight.Edge.Api` | **80.9%** | **54.5%** | Minimal APIs, RFC 9457, `X-Api-Key`, `413`/`429` middleware, SSE hub, `ParkMesh` & graceful shutdown |

---

## 22. Containerized Environment (Docker & Compose)

```mermaid
graph TD
    subgraph Host ["Docker Host (Compose Bridge Network)"]
        Edge["gatesight (Edge API + Web UI :5250)"]
        Prom["prometheus (:9090, profile: observability)"]
        Graf["grafana (:3000, profile: observability)"]
        K6["grafana/k6 (profile: loadtest)"]
    end

    Edge --- VolData[("Bind Volume: ./data → /app/data")]
    Edge --- VolModels[("Bind Volume: ./models → /app/models")]
    Prom -->|"Scrapes /metrics"| Edge
    Graf -->|"PromQL Queries"| Prom
    K6 -->|"Load & Chaos Traffic"| Edge
```

The [Dockerfile](Dockerfile) executes a multi-stage `.NET 10` build (`Release`, `--no-restore`), strips the runtime down to `aspnet:10.0`, installs minimal `curl` for `HEALTHCHECK` (`GET /health/live`), sets permissions on `/app/data` and `/app/models`, and runs under non-root `USER app`. The GitHub Actions CI workflow (`.github/workflows/ci.yml`) also runs automated **Trivy** vulnerability scans (`CRITICAL,HIGH`).

---

## 23. Technology Stack

| Component | Package / Version | Role in Architecture |
|---|---|---|
| **Runtime & Framework** | `.NET 10.0` / `C# 14` | Single-node edge host, Minimal APIs, `Span<T>`, `FrozenDictionary`, `TimeProvider` |
| **ONNX Inference** | `Microsoft.ML.OnnxRuntime 1.22.0` | Pooled native C++ detector & CTC OCR graph execution |
| **Edge Storage** | `Microsoft.Data.Sqlite 10.0.15` / `SQLitePCLRaw 2.1.14` | Disk-backed WAL persistence, atomic outbox & parameterized queries |
| **Rate Defense** | `System.Threading.RateLimiting` | Global token-bucket throttling with `429` + `Retry-After` |
| **Telemetry** | `OpenTelemetry.Exporter.Prometheus.AspNetCore 1.21.0-beta.1` & `OTLP 1.21.0` | Prometheus `/metrics` + distributed tracing spans |
| **Observability UI** | Prometheus + Grafana | Pre-provisioned P50/P95/P99 & stage latency dashboards |
| **Testing & Coverage** | `xUnit 2.9.3`, `Mvc.Testing`, `TimeProvider.Testing`, `Coverlet` | 180 ISTQB-tagged automated tests & deterministic clock verification |
| **Benchmarks & Load** | `BenchmarkDotNet 0.14.0`, `Grafana k6` | Hot-path `0 B` verification & 40-VU rush-hour/offline chaos testing |

---

## 24. Getting Started

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.x`)
- Optional: [Docker & Docker Compose](https://www.docker.com/) and [Grafana k6](https://k6.io/)

### 1. Clone, Build & Run All 180 Tests

```bash
git clone https://github.com/DevYuriVieira/GateSight.git
cd GateSight

dotnet build GateSight.sln -c Release
dotnet test GateSight.sln -c Release --no-build
```

### 2. Run Edge Host & Open Visual Console

```bash
dotnet run --project src/GateSight.Edge.Api/GateSight.Edge.Api.csproj
```

Open `http://localhost:5250/` for the Canvas 2D Console, `/metrics` for Prometheus telemetry, `/openapi/v1.json` for OpenAPI schema, and `/health/ready` for probe status.

### 3. Run Benchmarks, k6 Suites & Container Profiles

```bash
# Microbenchmarks (BenchmarkDotNet Release + [MemoryDiagnoser])
dotnet run --project tests/GateSight.Benchmarks/GateSight.Benchmarks.csproj -c Release -- --filter * --job short

# Full Docker observability stack (Edge + Prometheus + Grafana)
docker compose --profile observability up --build

# k6 load / spike / offline chaos suites (against running :5250 host)
k6 run tests/k6/smoke.js
k6 run tests/k6/load.js
k6 run tests/k6/stress-and-spike.js
k6 run tests/k6/offline-chaos.js
```

---

## 25. Configuration & Environment Variables

| Key / Env Variable | Default | Purpose |
|---|---|---|
| `Storage__DatabasePath` | `data/gatesight-edge.db` | SQLite WAL file path (`<db>.lock` created alongside) |
| `Storage__EnforceSingleProcessLock` | `true` | Acquires exclusive OS `FileShare.None` lock on boot |
| `Storage__OutboxClaimLeaseSeconds` | `30` | Atomic outbox claim lease duration |
| `Storage__BusyTimeoutMs` | `3000` | SQLite lock retry wait window |
| `Storage__CacheSizeKb` | `16000` | SQLite page cache allocation (`16 MB`) |
| `Storage__SeedDemoPolicies` | `true` | Seeds 6 demonstration plates if database is empty |
| `Gate__Mode` | `StrictWhitelistOnly` | `StrictWhitelistOnly` or `OpenVisitorAllowed` |
| `Gate__AntiPassbackCooldownSeconds` | `15` | Per-`(GateId, Plate)` debounce window |
| `Gate__RequireAuditBeforeOpen` | `false` | `false` = fail-open priority; `true` = commit WAL before pulsing barrier |
| `Consensus__WindowDurationMs` | `450` | Temporal voting window (`MaxClockSkewMs=2000`, `MaxTrackedGates=64`) |
| `Inference__Provider` | `Auto` | `Auto`, `Onnx`, or `Synthetic` |
| `Inference__DetectorModelPath` | `models/plate-detector.onnx` | Local detector ONNX graph path |
| `Inference__OcrModelPath` | `models/plate-ocr.onnx` | Local CTC OCR ONNX graph path |
| `Sync__Target` | `LocalSink` | `LocalSink` (standalone) or `ParkMesh` |
| `Sync__ParkMesh__BaseUrl` | `http://localhost:5150` | Downstream ParkMesh endpoint |
| `Sync__ParkMesh__TenantId` | `shopping-norte` | Tenant header (`X-Tenant-Id`) sent to ParkMesh |
| `Security__ApiKey` | `""` | Constant-time `X-Api-Key` secret for mutating/actuation routes |
| `Security__ProtectReadEndpoints` | `false` | Extends header-only `X-Api-Key` protection to reads & SSE |
| `Security__RateLimitPermitLimit` | `300` | Global TokenBucket permits per `RateLimitWindowSeconds` |
| `Retention__SentOutboxRetentionDays` | `7` | Purges `Sent` outbox (`PassageRetentionDays=30`) + WAL `TRUNCATE` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(unset)* | Activates OpenTelemetry OTLP distributed trace exporting |

---

## 26. Architectural Decisions & Deliberate Scope

### Why This Architecture
- **Why Clean Architecture Without Heavy Frameworks?** Isolating `GateSight.Domain` with zero NuGet packages preserves deterministic unit testing (`TimeProvider`) and sub-microsecond hot paths while avoiding reflection overhead from `MediatR` or `AutoMapper`.
- **Why Disk-Backed SQLite WAL (`ADR-002`, `ADR-008`)?** Survives unexpected edge power cycles while keeping reads non-blocking and commits around `121 µs`.
- **Why `FrozenDictionary` + `Span<char>` (`ADR-003`)?** Achieves `4.65 ns` string / `11.46 ns` span policy lookups (`0 B` allocated) across 10,000 rules without lock contention.
- **Why Zero-Comment Self-Documenting Code Discipline?** Code remains concise and expressive through strong types, small helpers, and meaningful method/invariant names; comments appear only to clarify non-obvious concurrency or safety invariants.

### Deliberate Scope: Why NOT Redis / Kafka / PostgreSQL / EF Core / ImageSharp
- **Why NOT Microservices / PostgreSQL / RabbitMQ on the Gate Host?** Network serialization across local containers consumes precious latency budget and adds unnecessary RAM/disk operational overhead on embedded hardware (`ADR-001`).
- **Why NOT Redis?** In-process `FrozenPolicyCache` already executes read lookups in nanoseconds with zero socket round-trips.
- **Why NOT Apache Kafka?** Edge nodes need durable local outbox buffering and staged idempotent HTTP/REST forwarding — not a multi-broker distributed commit log.
- **Why NOT EF Core?** Direct parameterized `Microsoft.Data.Sqlite` commands eliminate change-tracker allocations and allow explicit `RETURNING` and WAL PRAGMA control.
- **Why NOT `SixLabors.ImageSharp`?** Replaced with a clean zero-dependency `ZLibStream` + CRC32 `Rgb24PngEncoder`, eliminating commercial licensing restrictions and downstream image CVEs.

---

## 27. End-to-End Reliability Model

```mermaid
sequenceDiagram
    autonumber
    actor Vehicle as Vehicle at Inductive Loop
    participant Api as GateEndpoints / FrameWorker
    participant Inf as ANPR Engine + Normalizer
    participant Dom as Consensus + Decision + L1 Cache
    participant Bar as IBarrierActuator
    participant Wal as SQLite WAL (Disk + .db.lock)
    participant Sync as OutboxSyncWorker
    participant PM as ParkMesh / LocalSink

    Note over Vehicle,Wal: Immediate Edge Consistency Boundary (below 50 ms SLA)
    Vehicle->>Api: Camera Burst (3-4 Frames, ArrayPool(byte))
    Api->>Inf: NCHW Preprocess (0 B) + Detect + OCR + Span Normalize
    Inf->>Dom: Observe Frame → Consensus Reached → L1 Lookup (0 B)
    Dom-->>Bar: ActuateAsync (Open Barrier if Fail-Open; or after DB Commit if Strict)
    Dom->>Wal: BEGIN TX → INSERT gate_passages + INSERT outbox_events → COMMIT
    Api-->>Vehicle: HTTP 200 OK / SSE gate.decision

    Note over Sync,PM: Eventual Downstream Consistency Boundary (Fault-Isolated)
    Sync->>Wal: Atomic 30s Lease Claim (status='Pending' AND next_attempt_utc ≤ now)
    Sync->>PM: POST /api/parking/allocations (Header: Idempotency-Key)
    PM-->>Sync: HTTP 201 Created / 409 Conflict
    Sync->>Wal: UPDATE outbox_events SET status = 'Sent'
```

---

## 28. Architecture Decision Records (ADRs)

| ADR | Decision | Key Architectural Focus |
|---|---|---|
| [ADR-001](docs/ADRS.md#adr-001-single-node-edge-process-instead-of-microservices) | Single-Node Edge Process | Zero network serialization inside the `< 50 ms` ingress path |
| [ADR-002](docs/ADRS.md#adr-002-disk-backed-sqlite-in-wal-mode-instead-of-memory) | Disk-Backed SQLite WAL | Crash & restart survival across extended WAN outages |
| [ADR-003](docs/ADRS.md#adr-003-lock-free-frozendictionary-with-atomic-snapshot-swap-for-l1-policies) | Lock-Free `FrozenDictionary` L1 Cache | Nanosecond `0 B` lookups (`Volatile.Read`) + atomic swaps |
| [ADR-004](docs/ADRS.md#adr-004-multi-frame-consensus-with-positional-mercosul-ocr-correction) | Multi-Frame Consensus + Mercosul Grammar | Defeats single-frame optical noise with immutable position 4 |
| [ADR-005](docs/ADRS.md#adr-005-embedded-onnx-runtime-with-deterministic-synthetic-fallback) | Embedded ONNX + Synthetic Fallback | Runs identically with local `.onnx` graphs or out-of-the-box synthetic frames |
| [ADR-006](docs/ADRS.md#adr-006-low-gc-hot-path-verified-empirically-with-benchmarkdotnet) | Low-GC Hot Path Verified via BenchmarkDotNet | `Span<T>`, `stackalloc`, `ArrayPool<T>` verified with `[MemoryDiagnoser]` |
| [ADR-007](docs/ADRS.md#adr-007-optional-decoupled-parkmesh-integration-via-outbox-adapter) | Decoupled `ParkMesh` Outbox Adapter | Zero repo coupling + idempotent allocation forwarding |
| [ADR-008](docs/ADRS.md#adr-008-dedicated-serialized-sqlite-wal-writer-and-bounded-dropoldest-frame-consumer) | Dedicated WAL Writer + `DropOldest` Channel | Removes per-write WAL setup overhead & bounds queue memory |
| [ADR-009](docs/ADRS.md#adr-009-configurable-fail-open-vs-strict-audit-first-actuation-and-zero-loh-frame-ingestion) | Fail-Open vs. Audit-First & Zero-LOH Pooling | Configurable safety ordering + base64 `ArrayPool<byte>` decoding + `PolicySyncGate` |
| [ADR-010](docs/ADRS.md#adr-010-header-only-fetch-sse-granular-requestrate-limits-and-single-process-db-lock--lease-claim) | Header-Only Fetch SSE, Limits & `.db.lock` | Zero URL secrets, `413`/`429` limits, OS `.db.lock`, and 30s atomic outbox lease |

---

## 29. Operational SRE Runbooks

| Runbook Scenario | Trigger / Detection | Immediate Mitigation Action |
|---|---|---|
| **Process Boot Blocked by `.db.lock`** | Startup throws `IOException` referencing `<db>.lock` | Verify via `ps` / `docker ps` that no active `GateSight.Edge.Api` container or PID holds the SQLite file; stop duplicate instance and restart |
| **Extended WAN Outage / Outbox Backlog** | `gatesight_outbox_pending` rising; SSE `sync.state` offline | No barrier outage (`SQLite WAL` persists locally); restore link, verify `/api/sync/outbox`, call `POST /api/sync/network-mode {"offline": false}` or `POST /api/sync/drain` |
| **Messages Accumulating in `DeadLetter`** | `deadLetterCount > 0` in `/api/sync/outbox` | Inspect `lastError` per item, fix downstream `ParkMesh` credentials/URL/schema, then call `POST /api/sync/dead-letter/replay` |
| **Corrupt or Missing ONNX Model** | `OnnxSessionPool` fails initialization at startup | Verify `models/plate-detector.onnx` & `models/plate-ocr.onnx` checksums or temporarily switch `Inference__Provider=Synthetic` to keep gates operational |

---

## 30. Service Level Objectives (SLOs) & Error Budgets

| Service Flow | Service Level Indicator (SLI) | SLO Target (30-Day Rolling) | Monthly Error Budget | Burn Alert Threshold |
|---|---|---|---|---|
| **Edge Gate Decisions** | HTTP `2xx`/`4xx` vs. `5xx` across `/api/gate/*` | `>= 99.95%` Availability | `0.05%` (~21.6 min) | `2%` burn in 1h; `5%` in 6h |
| **Sub-50ms Edge Latency** | P95 `stageTimingsMs.total` (synthetic / pooled ONNX path) | `<= 50 ms` (P95) | `5%` tail samples `> 50 ms` | P95 `> 45 ms` over 5 min |
| **Offline Audit Durability** | Confirmed openings persisted in `gate_passages` + `outbox_events` | `100%` (`0` silent drops) | `0` un-audited writes | Any `SQLITE_BUSY` or I/O exception |
| **Outbox Drain Recovery** | Time to drain backlog once link recovers | `<= 5 s` per 100 queued events | `5%` delayed `> 5 s` | `deadLetterCount > 0` or stagnant pending |

---

## 31. Empirical Benchmarks (`BenchmarkDotNet` & `k6` Load Suite)

### `BenchmarkDotNet v0.14.0` Baseline ([docs/BENCHMARKS-PHASE1.md](docs/BENCHMARKS-PHASE1.md))

Measured on `.NET 10.0.11 (X64 RyuJIT AVX2)`, Windows 11, `[MemoryDiagnoser]`, with **10,000 active policies** loaded inside `FrozenPolicyCache`:

| Benchmark | Mean | Error | StdDev | Gen0 | Allocated |
|---|---:|---:|---:|---:|---:|
| `Normalizer: Invalid short (target: 0 B)` | **3.147 ns** | 0.9744 ns | 0.0534 ns | — | **0 B** |
| `Normalizer: Invalid noise (target: 0 B)` | **8.293 ns** | 0.5758 ns | 0.0316 ns | — | **0 B** |
| `Normalizer Span TryNormalize (target: 0 B)` | **12.474 ns** | 2.7562 ns | 0.1511 ns | — | **0 B** |
| `Normalizer: Valid Legacy clean` | **15.880 ns** | 2.4853 ns | 0.1362 ns | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul clean` | **16.598 ns** | 1.7673 ns | 0.0969 ns | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul + OCR correction` | **23.483 ns** | 7.7227 ns | 0.4233 ns | 0.0063 | **40 B** |
| `L1 FrozenPolicyCache lookup (10k policies, string hit, 0 B)` | **4.648 ns** | 1.8856 ns | 0.1034 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span hit, 0 B)` | **11.458 ns** | 1.8901 ns | 0.1036 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span miss, 0 B)` | **12.173 ns** | 3.1984 ns | 0.1753 ns | — | **0 B** |
| `Hot Path: Span Normalize + L1 Policy Lookup (0 B)` | **22.051 ns** | 7.8637 ns | 0.4310 ns | — | **0 B** |
| `GateDecisionEngine: Evaluate authorized plate` | **123.751 ns** | 139.4643 ns | 7.6445 ns | 0.0203 | **128 B** |
| `Consensus: 3-frame weighted quorum cycle` | **320.200 ns** | 168.7302 ns | 9.2487 ns | 0.0610 | **384 B** |
| `Postprocess: Span NonMaxSuppression in-place (10 boxes, 0 B)` | **53.92 ns** | 9.860 ns | 0.540 ns | — | **0 B** |
| `OCR Postprocess: CtcGreedyDecoder (24x37 logits)` | **1.345 µs** | 0.178 µs | 0.010 µs | 0.0057 | **40 B** |
| `Preprocess: 320x180 RGB24 -> 320x320 NCHW (ArrayPool, 0 B)` | **137.221 µs** | 26.146 µs | 1.433 µs | — | **0 B** |
| `Storage: SQLite WAL atomic passage + outbox commit` | **120.943 µs** | 16.706 µs | 0.916 µs | 1.3428 | **9,179 B** |

### Budget Verification Summary
- **Invalid / noisy OCR reads:** `3.15–8.29 ns` with **`0 B` allocated**.
- **Span plate normalization + OCR recovery + L1 10k-policy lookup:** `22.05 ns` with **`0 B` allocated**.
- **RGB24-to-NCHW tensor preprocessing (`320×180 → 320×320`):** `0.137 ms` with **`0 B` heap allocated**.
- **In-place Span NMS (`10` boxes):** `53.92 ns` with **`0 B` allocated**.
- **Disk-backed SQLite WAL atomic `passage + outbox` commit:** `0.121 ms` (vs. `< 4 ms` stage budget).

### `k6` Load, Stress & Offline-Chaos Suite (`tests/k6/`)

| Script | Workload Profile | Enforced k6 Thresholds |
|---|---|---|
| [tests/k6/smoke.js](tests/k6/smoke.js) | `1 VU / 10s`: health/WAL probes + noisy vehicle simulation + `/metrics` | `http_req_failed == 0`, `http_req_duration p(95) < 150ms`, `gatesight_edge_total_latency_ms p(95) < 50ms` |
| [tests/k6/load.js](tests/k6/load.js) | `5 → 15 VUs / 60s`: 4 gates + mixed Mercosul plates + `/api/gate/state` polling | `http_req_failed < 1%`, `http_req_duration p(95) < 120ms`, `p(99) < 250ms`, `edge p(95) < 50ms` |
| [tests/k6/stress-and-spike.js](tests/k6/stress-and-spike.js) | `40-VU` rush-hour spike + `2` VUs running concurrent atomic L1 policy swaps | `http_req_failed < 1%`, zero `5xx`, `http_req_duration p(95) < 250ms`, `edge p(95) < 50ms` |
| [tests/k6/offline-chaos.js](tests/k6/offline-chaos.js) | `6 VUs / 20s` under forced WAN blackout (`offline: true`) → reconnect & assert full drain (`pending == 0`, `deadLetter == 0`) | `http_req_failed == 0`, `edge p(95) < 50ms` |

---

## 32. Roadmap

- [x] **Zero-Dependency Domain & Mercosul Normalizer:** Positional OCR correction over `ReadOnlySpan<char>` (`0 B` on invalid/span paths).
- [x] **Multi-Frame Sliding Consensus & Anti-Passback:** Fast-track, runner-up tie guard, clock-skew clamp, 64-stripe locking, and bounded memory caps.
- [x] **Lock-Free L1 `FrozenDictionary` + Bulk Policy Sync:** Zero-allocation Span lookups, `PolicySyncGate` linearizability, and single-TX upserts (`RETURNING version`).
- [x] **Zero-LOH Inference & Embedded ONNX Runtime:** Pooled RGB24 & NCHW buffers, atomic session reference counting, NaN-safe NMS/CTC, and deterministic synthetic fallback.
- [x] **SQLite WAL Outbox + `.db.lock` & Lease Claim:** Atomic `passage + outbox`, real persisted `sqliteCommitMs`, DLQ replay, offline zero-churn, and dual retention checkpoint.
- [x] **Edge Security & Observability:** Header-only `fetch` SSE, RFC 9457 `413`/`429`, optional `ProtectReadEndpoints`, Prometheus/Grafana, and 180 ISTQB tests.
- [ ] **Field Hardware Drivers:** Trained INT8 Mercosul/Legacy `.onnx` weights, live RTSP/V4L2 camera grabber, and physical Modbus TCP / GPIO barrier relay with inductive loop sensor feedback.

---

## 33. Author

**Author:** Yuri Vieira  
**GitHub:** [https://github.com/DevYuriVieira](https://github.com/DevYuriVieira)  
**Copyright:** © 2026 Yuri Vieira — All Rights Reserved (no permission to copy, modify, or redistribute without written consent).

---

<a name="-português"></a>
# 🇧🇷 Português

## Resumo Executivo de Engenharia

| Área de Engenharia | Implementação no GateSight |
|---|---|
| **Arquitetura** | Clean Architecture + Domain-Driven Design (DDD) empacotados em um host edge único e determinístico (`GateSight.Domain` sem dependências NuGet externas) |
| **Runtime & Plataforma** | .NET 10 (`net10.0`) / C# 14 / ASP.NET Core 10 Minimal APIs (`TreatWarningsAsErrors=true`) |
| **Disciplina de Memória (Low-GC)** | Ingestão zero-LOH via `ArrayPool<byte>.Shared` (`Convert.TryFromBase64Chars`), tensores NCHW via `ArrayPool<float>.Shared`, NMS *in-place* em `Span<Detection>` (`0 B`) e normalização via `ReadOnlySpan<char>` (`0 B` em `TryNormalize` e ruídos) |
| **Cache L1 de Políticas** | `FrozenDictionary<string, PlatePolicy>` imutável com leitura *lock-free* via `Volatile.Read` (`4.65 ns` string / `11.46 ns` Span em 10 mil placas) e troca atômica via `Interlocked.Exchange` serializada por `PolicySyncGate` |
| **Motor de Inferência ANPR** | Pipeline Detector + OCR CTC via `Microsoft.ML.OnnxRuntime` (`OnnxSessionPool` com *reference counting* atômico + *warmup* obrigatório) e fallback `DeterministicAnprEngine` + `Rgb24PngEncoder` nativo |
| **Normalização de Placas** | Gramática estrita brasileira **Mercosul (`LLLNLNN`)** e **Antiga (`LLLNNNN`)** sobre `ReadOnlySpan<char>`, discriminador imutável na posição 4 e até 2 correções OCR (`-0.03` de confiança cada) |
| **Consenso Multi-Frame** | Janela deslizante temporal (`450 ms`) por pista com votação ponderada, proteção contra empate, *fast-track* em 2 frames consecutivos (`>= 0.97`), clamp de *clock skew* (`2000 ms`) e teto de `64` cancelas |
| **Anti-Passback & Locks** | Cooldown de `15 s` por `(GateId, Plate)` (`AntiPassbackGuard` limitado a `4.096` entradas com expurgo a cada 64 gravações) + array fixo de 64 *lock stripes* em `GateDecisionEngine` (`O(1)` em memória) |
| **Persistência Edge** | SQLite em disco no modo `WAL` (`synchronous = NORMAL`, `busy_timeout = 3000`) com conexão *writer* dedicada (`SemaphoreSlim(1, 1)`) e `RETURNING version` atômico nas policies |
| **Segurança Single-Process** | Trava exclusiva de sistema operacional (`<db>.lock` via `FileShare.None`, `FileOptions.DeleteOnClose`) adquirida em `InitializeAsync` contra *split-brain* acidental |
| **Transactional Outbox** | `gate_passages` e `outbox_events` gravados na mesma transação ACID SQLite (`sqliteCommitMs` medido com precisão e persistido integralmente) |
| **Concorrência no Outbox & Modo Offline** | `GetDueOutboxMessagesAsync` executa *claim* transacional com *lease* de 30s (`next_attempt_utc`); quedas simuladas pausam polling e adiam eventos para `MaxDelay` (`30 s`) sem queimar `max_attempts` ou disco |
| **Integração Downstream** | Porta `ISyncTarget` desacoplada: `LocalSinkTarget` por padrão (autônomo) ou `ParkMeshAllocationSyncTarget` (`IHttpClientFactory`, `POST /api/parking/allocations` com `X-Tenant-Id` e `Idempotency-Key`, tratando `409 Conflict` como sucesso idempotente) |
| **Semântica de Entrega & Retries** | Entrega *bounded at-least-once* (`MaxAttempts = 10`, `Guid.CreateVersion7`), backoff exponencial (`1s → 30s`, *jitter* `±20%`), fila `DeadLetter` terminal e `/api/sync/dead-letter/replay` |
| **Política de Atuação na Cancela** | Modo físico **Fail-Open** configurável (`Gate:RequireAuditBeforeOpen=false`, padrão) vs. **Audit-First / Fail-Closed** (`true`, exige commit WAL durável antes do pulso no relé) |
| **Ciclo de Vida & Retenção WAL** | `EdgeRetentionWorker` expurga periodicamente eventos `Sent` (`> 7 dias`), passagens antigas (`> 30 dias`) e executa `PRAGMA wal_checkpoint(TRUNCATE)` |
| **Tratamento de Erros** | `ProblemDetails` RFC 9457 (`application/problem+json`) com `traceId` em respostas `400`, `401`, `404`, `413`, `429` e `503` (zero vazamento de SQL ou stack trace) |
| **Autenticação & Privacidade Zero-Trust** | Validação em tempo constante (`CryptographicOperations.FixedTimeEquals`) de `X-Api-Key` em rotas de mutação/atuação, `Security:ProtectReadEndpoints` opcional (LGPD) e proteção `escapeHtml()` contra Stored XSS |
| **Defesa de Runtime** | Teto Kestrel de `16 MB` + middleware granular por rota (`512 KB` JSON padrão, `2 MB` bulk policy, `16 MB` frames → HTTP `413`) + `TokenBucketRateLimiter` (`300 req/s` → HTTP `429` + `Retry-After`, isentando `/health/*` e `/metrics`) |
| **Streaming em Tempo Real** | Cliente SSE via `fetch` + `ReadableStream` autenticado por cabeçalho (`X-Api-Key` apenas no header HTTP, zero segredos em URL) consumindo `/api/gate/stream` com backpressure `DropOldest` |
| **Observabilidade & Tracing** | OpenTelemetry `Meter` (`GateSight.Metrics`, cardinalidade limitada a 64 cancelas) + `ActivitySource` (`GateSight.Pipeline`, exportação OTLP) + dashboard Grafana pré-provisionado + `/health/live` e `/health/ready` |
| **Console Visual Edge** | Console *zero-build* HTML5 Canvas 2D (`web/`) com bounding boxes ao vivo, braço animado da cancela, barra de orçamento sub-50ms, botão offline WAL e Gerenciador L1 de Políticas |
| **Testes Automatizados & Quality Gates** | **180 / 180 testes aprovados** (`140` unidade + `40` integração, sistema, aceitação, caos, NFR, contrato, regressão e manutenção) com traits ISTQB + cobertura Cobertura (`98.0%` Storage, `94.0%` Domain) |
| **Benchmarks & Suíte de Carga** | Baseline empírica `BenchmarkDotNet v0.14.0` (`22.05 ns | 0 B` Normalize+Lookup, `137.22 µs | 0 B` NCHW Preprocess, `120.94 µs` WAL commit) + 4 scripts `k6` (carga, pico 40 VUs e caos offline) |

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
- [7. Persistência Edge e SQLite WAL](#7-persistência-edge-e-sqlite-wal)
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
- [26. Decisões Arquiteturais Fundamentadas e Escopo Deliberado](#26-decisões-arquiteturais-fundamentadas-e-escopo-deliberado)
- [27. Modelo de Confiabilidade Ponta a Ponta](#27-modelo-de-confiabilidade-ponta-a-ponta)
- [28. Decisões Arquiteturais Formalizadas (ADRs)](#28-decisões-arquiteturais-formalizadas-adrs)
- [29. Cadernos Operacionais de Remediação (SRE Runbooks)](#29-cadernos-operacionais-de-remediação-sre-runbooks)
- [30. Objetivos de Nível de Serviço (SLOs) e Error Budgets](#30-objetivos-de-nível-de-serviço-slos-e-error-budgets)
- [31. Benchmarks Empíricos (`BenchmarkDotNet` & Suíte `k6`)](#31-benchmarks-empíricos-benchmarkdotnet--suíte-k6)
- [32. Roadmap de Evoluções Futuras](#32-roadmap-de-evoluções-futuras)
- [33. Autor](#33-autor)

</details>

---

## 1. Visão Geral (Overview)

O **GateSight** é um motor *offline-first* de reconhecimento automático de placas (ANPR/LPR) e controle autônomo de cancelas em borda, projetado para operar nas condições reais de estacionamentos comerciais, condomínios, portarias logísticas e pistas *free-flow*.

Engenharia de cancelas na borda difere radicalmente de APIs CRUD tradicionais em nuvem. Em um shopping ou centro logístico no horário de pico, um veículo aciona o laço indutivo a cada poucos segundos enquanto a câmera IP transmite 15–30 frames RGB24 por segundo. Links de internet industrial oscilam, faróis à noite refletem em placas Mercosul molhadas e computadores embarcados possuem orçamento enxuto de CPU, RAM e memória flash eMMC. Nessa realidade física, arquiteturas convencionais quebram em quatro modos críticos:

1. **Dependência de Rede no Caminho Crítico:** Fazer uma chamada HTTP ou gRPC síncrona a um servidor central antes de abrir a cancela trava pistas inteiras diante de quedas de fibra, falhas de DNS ou indisponibilidade HTTP `503`. O GateSight garante decisão autônoma abaixo de 50 ms diretamente na borda, sem nenhuma dependência de rede na trajetória de entrada.
2. **Falsos Negativos Ópticos em Frame Único:** Desfoque de movimento, chuva e ângulo oblíquo provocam erros de OCR em frames isolados (`ABC1D28` no lugar de `ABC1D23`, `4BC1D23` no lugar de `ABC1D23`). Decidir em cima de um único frame bloqueia mensalistas válidos ou degrada a acurácia. O GateSight combina normalização posicional Mercosul/Antiga com consenso temporal ponderado.
3. **Pausas de Garbage Collector sob Rajadas de Vídeo:** Alocar um novo `byte[]` de `320×180×3` (`172.800 B`), um tensor float NCHW de `320×320×3` (`1.228.800 B`) e strings intermediárias por frame empurra objetos direto para a *Large Object Heap (`>= 85.000 B`)*, gerando pausas Gen2 imprevisíveis. O GateSight elimina jitter de GC com `ArrayPool<T>` e execução zero-alocação sobre `Span<T>`.
4. **Perda Silenciosa de Auditoria em Quedas de Energia:** Filas voláteis em memória perdem registros de passagem e eventos de alocação sempre que o host reinicia durante um blecaute de internet. O GateSight unifica auditoria de passagem e eventos de integração na mesma transação SQLite `WAL` em disco, protegida por trava exclusiva de processo (`.db.lock`) e drenada de forma idempotente na reconexão.

---

## 2. Capacidades do Domínio (Core Capabilities)

### Motor Gramatical Mercosul e Antiga (`GateSight.Domain.Plates`)
- Valida placas brasileiras **Mercosul (`LLLNLNN`)** e **Antiga (`LLLNNNN`)** diretamente em `ReadOnlySpan<char>` (`TryNormalize` aloca `0 B`).
- Remove separadores (`-`, espaços, pontuação) e mantém a posição 4 imutável como pivô de formato, evitando que placas Mercosul (`ABC1O23`) se transformem em Antigas (`ABC1023`).
- Recupera até 2 confusões ópticas posicionais (`0↔O`, `8↔B`, `1↔I`, `5↔S`, `2↔Z`, `4↔A`, `6↔G`) com penalidade de `-0.03` na confiança por correção.

### Consenso Multi-Frame em Janela Deslizante (`GateSight.Domain.Consensus`)
- Agrega leituras válidas por `gateId` dentro de uma janela deslizante de `450 ms` (`MinVotesRequired = 3`, `MinWeightedScore = 2.40`).
- Aciona **fast-track em 2 frames consecutivos** quando leituras consecutivas atingem confiança `>= 0.97`.
- Protege contra empates exatos entre candidatos e faz clamp de *clock skew* futuro (`MaxClockSkewMs = 2000`) impedindo congelamento da pista por relógio desajustado.

### Cache L1 Lock-Free e Sincronização em Lote (`GateSight.Storage.Cache`)
- Mantém regras `Authorized`, `Vip` e `Blacklisted` (`VehicleType`, `OwnerLabel`, `ValidUntilUtc`) em um `FrozenDictionary<string, PlatePolicy>` imutável lido via `Volatile.Read` (`4.65 ns` string / `11.46 ns` Span em 10 mil políticas).
- Suporta atualização unitária (`PUT /api/policies/{plate}`) com `RETURNING version`, sincronização transacional em lote até 5.000 placas (`POST /api/policies/bulk`) e linearizabilidade L2→L1 via `PolicySyncGate`.

### Anti-Passback e Decisão com Lock Striping (`GateSight.Domain.Policies` & `Decisions`)
- Suporta modos `StrictWhitelistOnly` e `OpenVisitorAllowed` (mantendo veículos em *blacklist* bloqueados em ambos os modos).
- Evita acionamentos repetidos e flood de auditoria para `(GateId, Plate)` durante `15 s` (`AntiPassbackGuard` limitado a `4.096` entradas) sobre um array fixo de 64 *lock stripes* (`GateDecisionEngine`).

### SQLite WAL Offline-First e Integração `ParkMesh` (`GateSight.Storage` & `Application.Sync`)
- Grava `gate_passages` e `outbox_events` na mesma transação ACID SQLite `WAL` (`~121 µs`) persistindo a latência exata de commit (`sqliteCommitMs`).
- Drena eventos de integração em background via `OutboxSyncWorker` (com *lease claim* transacional de `30 s` e backoff exponencial) para `LocalSinkTarget` ou `ParkMeshAllocationSyncTarget`.

### Console Visual Zero-Build (`web/`)
- Dashboard escuro servido diretamente em `/` com HTML5 Canvas 2D, bounding boxes em tempo real, comparativo OCR bruto vs. corrigido, braço animado da cancela, barra de latência sub-50ms, alternador de rede offline WAL e Gerenciador L1 de Políticas.

---

## 3. Arquitetura do Sistema (System Architecture)

```mermaid
flowchart TD
    subgraph IngressLayer ["1. Camada de Borda e Defesa de Runtime"]
        Client["Câmera IP / Produtor HTTP / Console Web"]
        RateLimit["TokenBucketRateLimiter (300 req/s → HTTP 429)"]
        BodyGuard["Guarda Granular de Payload (512KB / 2MB / 16MB → HTTP 413)"]
        AuthFilter["Filtros ApiKey / ReadApiKey (FixedTimeEquals)"]
    end

    subgraph InferencePipeline ["2. Ingestão Limitada e Pipeline ANPR"]
        SyncRoute["POST /api/gate/frames & /simulate/*"]
        AsyncChannel["FrameIngestionChannel (Bounded DropOldest, cap=16)"]
        Worker["FrameConsumerWorker (Graceful Drain)"]
        Preproc["RgbToTensorPreprocessor (ArrayPool(byte) e ArrayPool(float))"]
        Engine{"OnnxAnprEngine (Pool) / DeterministicAnprEngine"}
        NmsCtc["NonMaxSuppression (Span) + CtcGreedyDecoder (Seguro contra NaN)"]
    end

    subgraph DomainCore ["3. Núcleo de Domínio Zero-Dependências"]
        Normalizer["MercosulPlateNormalizer (ReadOnlySpan, 0 B)"]
        Consensus["MultiFrameConsensusAggregator (Janela 450ms, Clamp Skew)"]
        PolicyL1["FrozenPolicyCache (Volatile.Read / Interlocked.Exchange)"]
        AntiPass["AntiPassbackGuard (Cooldown 15s, max=4096)"]
        Decision["GateDecisionEngine (64 Lock Stripes Fixos)"]
    end

    subgraph PersistenceAndActuation ["4. Atuação Física e SQLite WAL Durável"]
        Actuator["IBarrierActuator (Simulado / Hook de Relé Físico)"]
        Store[("SqliteEdgeStore (WAL + Writer Dedicado + .db.lock)")]
        Passages["gate_passages (Auditoria Completa de Latência)"]
        Outbox["outbox_events (Pending / Sent / DeadLetter)"]
    end

    subgraph AsyncTelemetry ["5. Relay Outbox Assíncrono e Observabilidade"]
        SyncWorker["OutboxSyncWorker (Claim Atômico por Lease 30s)"]
        Retry["SyncRetryPolicy (1s..30s + Jitter 20%)"]
        Target["ParkMeshAllocationSyncTarget (IHttpClientFactory) / LocalSink"]
        Retention["EdgeRetentionWorker (Expurgo + WAL TRUNCATE Checkpoint)"]
        Obs["Stream SSE (/api/gate/stream) + Prometheus (/metrics) + OTLP"]
    end

    Client --> RateLimit --> BodyGuard --> AuthFilter
    AuthFilter --> SyncRoute
    AuthFilter -->|"HTTP 202"| AsyncChannel --> Worker
    SyncRoute --> Preproc
    Worker --> Preproc
    Preproc --> Engine --> NmsCtc --> Normalizer --> Consensus --> Decision
    PolicyL1 -.->|"Consulta Span 0 B"| Decision
    AntiPass -.->|"Checa Cooldown"| Decision
    Decision -->|"Fail-Open ou Audit-First"| Actuator
    Decision -->|"Transação ACID Única"| Store
    Store --> Passages
    Store --> Outbox
    SyncWorker -->|"1. Obtém Lease"| Outbox
    SyncWorker -->|"2. Envia (Idempotency-Key)"| Target
    Target -.->|"5xx / Timeout"| Retry --> Outbox
    Retention -.->|"Limpeza Periódica"| Store
    Decision -.-> Obs
```

---

## 4. Arquitetura em Camadas (Clean Architecture)

O GateSight impõe dependências estritamente voltadas para o centro em cinco assemblies modulares, blindando o domínio contra SQLite, ONNX Runtime ou ASP.NET Core:

```text
      ┌────────────────────────────────────────────────────────────┐
      │                    GateSight.Edge.Api                      │
      │  Minimal APIs, Limites Taxa/Corpo, Workers, SSE, ParkMesh  │
      └───────┬──────────────────────────┬──────────────────┬──────┘
              │                          │                  │
              ▼                          ▼                  ▼
 ┌─────────────────────┐    ┌───────────────────────┐   ┌───────────────────────┐
 │ GateSight.Inference │    │   GateSight.Storage   │   │ GateSight.Application │
 │  ArrayPool, NMS,    │    │  FrozenPolicyCache L1 │   │  Pipeline, Channel,   │
 │  CTC, ONNX, PNG     │───▶│  SqliteEdgeStore WAL  │◄──│  OutboxSync, Métricas │
 └────────────┬────────┘    └────────────┬──────────┘   └──────────┬────────────┘
              │                          │                         │
              └──────────────────────────┼─────────────────────────┘
                                         ▼
                        ┌──────────────────────────────────┐
                        │         GateSight.Domain         │
                        │  Zero Pacotes NuGet Externos     │
                        │  Placas, Consenso, AntiPassback  │
                        └──────────────────────────────────┘
```

### Responsabilidade de Cada Camada

- **[GateSight.Domain](src/GateSight.Domain):** Contém [`MercosulPlateNormalizer`](src/GateSight.Domain/Plates/MercosulPlateNormalizer.cs), [`MultiFrameConsensusAggregator`](src/GateSight.Domain/Consensus/MultiFrameConsensusAggregator.cs), [`AntiPassbackGuard`](src/GateSight.Domain/Policies/AntiPassbackGuard.cs), [`GateDecisionEngine`](src/GateSight.Domain/Decisions/GateDecisionEngine.cs) e contratos de eventos. Zero dependências NuGet e determinismo puro com `TimeProvider`.
- **[GateSight.Application](src/GateSight.Application):** Define as portas (`IAnprEngine`, `IPolicyCache`, `IEdgeStorage`, `IBarrierActuator`, `ISyncTarget`) e orquestra [`GateProcessingPipeline`](src/GateSight.Application/Pipeline/GateProcessingPipeline.cs), [`FrameIngestionChannel`](src/GateSight.Application/Pipeline/FrameIngestionChannel.cs), [`PipelineMetrics`](src/GateSight.Application/Pipeline/PipelineMetrics.cs) e [`OutboxSyncService`](src/GateSight.Application/Sync/OutboxSyncService.cs).
- **[GateSight.Inference](src/GateSight.Inference):** Contém [`RgbToTensorPreprocessor`](src/GateSight.Inference/Preprocessing/RgbToTensorPreprocessor.cs), [`NonMaxSuppression`](src/GateSight.Inference/Postprocessing/NonMaxSuppression.cs), [`CtcGreedyDecoder`](src/GateSight.Inference/Postprocessing/CtcGreedyDecoder.cs), [`OnnxSessionPool`](src/GateSight.Inference/Onnx/OnnxSessionPool.cs), [`OnnxAnprEngine`](src/GateSight.Inference/Onnx/OnnxAnprEngine.cs), [`SyntheticPlateFrameGenerator`](src/GateSight.Inference/Synthetic/SyntheticPlateFrameGenerator.cs) e [`Rgb24PngEncoder`](src/GateSight.Inference/Synthetic/Rgb24PngEncoder.cs).
- **[GateSight.Storage](src/GateSight.Storage):** Implementa o cache L1 [`FrozenPolicyCache`](src/GateSight.Storage/Cache/FrozenPolicyCache.cs) e o armazenamento L2 [`SqliteEdgeStore`](src/GateSight.Storage/Sqlite/SqliteEdgeStore.cs) com [`SchemaInitializer`](src/GateSight.Storage/Sqlite/SchemaInitializer.cs) e [`SqliteConnectionFactory`](src/GateSight.Storage/Sqlite/SqliteConnectionFactory.cs).
- **[GateSight.Edge.Api](src/GateSight.Edge.Api):** Host executável conectando Minimal APIs, `ApiKeyEndpointFilter`, `ReadApiKeyEndpointFilter`, proteções Kestrel de payload/taxa, workers (`FrameConsumerWorker`, `OutboxSyncWorker`, `EdgeRetentionWorker`, `EdgeBootstrapHostedService`), `SseEventStreamHub`, `ParkMeshAllocationSyncTarget` e `web/`.

---

## 5. Modelo de Domínio (Domain Model)

```mermaid
classDiagram
    class LicensePlate {
        <<Value Object>>
        +string Value
        +PlateFormat Format
        +TryParse(raw) bool
    }

    class PlateNormalizationResult {
        <<Value Object>>
        +bool IsValid
        +string NormalizedPlate
        +PlateFormat Format
        +int CorrectionCount
        +double AdjustedConfidence
    }

    class FrameObservation {
        <<Value Object>>
        +string GateId
        +string Plate
        +PlateFormat Format
        +double AdjustedConfidence
        +BoundingBox BoundingBox
        +DateTimeOffset TimestampUtc
        +bool IsValid
    }

    class ConsensusResult {
        <<Value Object>>
        +ConsensusStatus Status
        +string GateId
        +string WinningPlate
        +int VotesCount
        +double WeightedScore
        +double ConsolidatedConfidence
        +bool IsFastTrack
    }

    class PlatePolicy {
        <<Entity>>
        +string Plate
        +AccessRule AccessRule
        +VehicleType VehicleType
        +string OwnerLabel
        +Nullable~DateTimeOffset~ ValidUntilUtc
        +int Version
        +IsExpiredAt(utcNow) bool
    }

    class GateDecision {
        <<Aggregate Outcome>>
        +Guid PassageId
        +string GateId
        +string Plate
        +DecisionOutcome Outcome
        +DecisionReason Reason
        +BarrierState BarrierState
        +bool ShouldOpenBarrier
        +bool ShouldPersistAudit
        +bool ShouldEnqueueOutbox
        +DateTimeOffset DecidedAtUtc
    }

    class VehicleAdmittedEvent {
        <<Domain Event>>
        +Guid EventId
        +Guid PassageId
        +string GateId
        +string Plate
        +string VehicleType
        +DateTimeOffset CapturedAtUtc
    }

    class VehicleDeniedEvent {
        <<Domain Event>>
        +Guid EventId
        +Guid PassageId
        +string GateId
        +string Plate
        +string Reason
        +DateTimeOffset CapturedAtUtc
    }

    FrameObservation --> PlateNormalizationResult : normalizada do OCR
    ConsensusResult "1" o-- "0..*" FrameObservation : consolida janela
    GateDecision --> ConsensusResult : avalia vencedor
    GateDecision --> PlatePolicy : consulta regra L1
    GateDecision --> VehicleAdmittedEvent : emite em Allow
    GateDecision --> VehicleDeniedEvent : emite em Deny
```

### Máquina de Estados da Decisão

```mermaid
stateDiagram-v2
    [*] --> Pending: Placa Válida e Confiança ≥ 0.65
    [*] --> DroppedInvalid: Formato Inválido ou acima de 2 Correções
    [*] --> DroppedLowConfidence: Confiança abaixo de 0.65 ou NaN
    Pending --> Pending: Remove Leituras com Mais de 450ms
    Pending --> Reached: 2 Leituras Consecutivas ≥ 0.97 (Fast-Track)
    Pending --> Reached: Votos ≥ 3 e Score Ponderado ≥ 2.40 (Sem Empate)
    Reached --> DebounceIgnored: Cooldown Ativo no AntiPassbackGuard
    Reached --> DenyBlacklisted: Regra == Blacklisted
    Reached --> Allow: Rule == Authorized / Vip ou OpenVisitorAllowed
    Reached --> DenyUnknown: StrictWhitelistOnly e Ausente / Expirada
    DebounceIgnored --> [*]: Ignorado (Sem Pulso / Sem Gravação WAL)
    Allow --> [*]: Abre Cancela + Auditoria WAL + Outbox Pending
    DenyBlacklisted --> [*]: Mantém Fechada + Auditoria WAL + Outbox Pending
    DenyUnknown --> [*]: Mantém Fechada + Auditoria WAL + Outbox Pending
```

---

## 6. Regras de Negócio e Consistência (Business Rules & Consistency)

O GateSight emprega proteção em duas camadas complementares:

```text
Frame da Câmera Recebido (RGB24 / Base64)
       │
       ▼
[ Hot Path em Memória (Domínio) ] ── Gramática Span 0 B, consenso 450ms, clamp de clock skew,
       │                             proteção de empate, L1 FrozenDictionary, Anti-Passback 15s
       ▼
[ Motor ACID SQLite WAL ]         ── Trava exclusiva .db.lock, transação única passages+outbox,
                                     índice UNIQUE idempotency_key, RETURNING version atômico
```

### Regras Posicionais de Desambiguação OCR

| Posição do Caractere | Domínio Válido | Correções Automáticas de Ambiguidade | Penalidade |
| :---: | :---: | :--- | :---: |
| `0`, `1`, `2` | `A–Z` | `0→O`, `1→I`, `2→Z`, `4→A`, `5→S`, `6→G`, `8→B` | `-0.03` por caractere |
| `3` | `0–9` | `O/Q/D→0`, `I/L→1`, `Z→2`, `A→4`, `S→5`, `G→6`, `T→7`, `B→8` | `-0.03` por caractere |
| `4` *(Pivô de Formato)* | `A–Z` *(Mercosul)* ou `0–9` *(Antiga)* | **Nunca corrigida** (discriminador imutável) | `0` |
| `5`, `6` | `0–9` | `O/Q/D→0`, `I/L→1`, `Z→2`, `A→4`, `S→5`, `G→6`, `T→7`, `B→8` | `-0.03` por caractere |

### Racionais de Engenharia

#### 1. Por que a Imutabilidade da Posição 4 é Inegociável
No Brasil, placas do padrão Antigo (`ABC1023`) e Mercosul (`ABC1O23`) compartilham as mesmas posições ao redor do índice `4`. Converter o índice `4` entre letra e dígito causaria colisões entre veículos distintos devidamente emplacados. Manter a posição `4` imutável garante separação absoluta entre frotas Mercosul e Antigas (verificado em `REG01`).

#### 2. Por que o Clamp de Clock Skew Evita Travamento da Pista
O consenso em janela deslizante utiliza `LatestTimestamp` para descartar leituras expiradas (`< referenceNow - 450ms`). Sem proteção, um único frame com timestamp adiantado no futuro (`+10 minutos` por ajuste NTP da câmera) faria `cutoff` saltar para o futuro, ignorando todos os frames normais subsequentes até o relógio alcançar aquele valor. O clamp em `wallNow + MaxClockSkewMs (2000 ms)` imuniza a cancela contra relógios desalinhados.

#### 3. Fail-Open Físico vs. Modo Estrito Audit-First (`Gate:RequireAuditBeforeOpen`)
- **`false` *(Padrão — Prioridade de Fluxo Comercial)*:** Aciona `IBarrierActuator` imediatamente após a decisão `Allow` e em seguida grava a auditoria + outbox no SQLite WAL (~`0.12 ms`), evitando prender motoristas caso a mídia flash degrade.
- **`true` *(Alta Segurança / Recintos Alfandegados)*:** Persiste `gate_passages + outbox_events` antes de pulsar o relé físico, abortando a abertura se o disco falhar (`REG04`).

---

## 7. Persistência Edge e SQLite WAL

O GateSight configura SQLite em disco no modo `WAL` uma única vez no boot via [`SqliteConnectionFactory`](src/GateSight.Storage/Sqlite/SqliteConnectionFactory.cs) e [`SchemaInitializer`](src/GateSight.Storage/Sqlite/SchemaInitializer.cs):

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -16000;
```

### Schema Relacional em Disco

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

### Fundamentos das Escolhas de Persistência

#### 1. Conexão Writer Dedicada e Serializada (`ADR-008`)
Abrir conexões novas e reexecutar `PRAGMA journal_mode = WAL` a cada passagem gera contenção de cabeçalho WAL sob carga. O `SqliteEdgeStore` mantém uma conexão `_writerConnection` persistente serializada por `SemaphoreSlim(1, 1)` enquanto leitores simultâneos abrem conexões WAL leves sem bloquear gravações.

#### 2. Índice Parcial no Outbox (`ix_outbox_events_pending`)
Mesmo após meses de operação com centenas de milhares de registros `Sent`, o índice parcial `WHERE status = 'Pending'` indexa apenas eventos ainda pendentes (`O(log P)`), garantindo polling em frações de milissegundo.

#### 3. Persistência Real de `SqliteCommitMs` & Retenção em Flash eMMC
`RecordPassageAndOutboxAsync` mede a duração exata da transação WAL com `Stopwatch.GetTimestamp()` e grava `total_latency_ms` integral (`REG03`). Periodicamente, `EdgeRetentionWorker` remove registros `Sent` antigos (`> 7 dias`), passagens antigas (`> 30 dias`) e executa `PRAGMA wal_checkpoint(TRUNCATE)` para conter o crescimento do arquivo `.db-wal` em armazenamentos embarcados (`MAINT03`).

---

## 8. Controle de Concorrência e Engenharia Low-GC

### 1. Consultas L1 Lock-Free & Linearizabilidade L2↔L1
O `FrozenPolicyCache` armazena políticas em `FrozenDictionary<string, PlatePolicy>` com `StringComparer.Ordinal`:
- **Caminho de Leitura (`0 B` alocados):** Lê `_snapshot` via `Volatile.Read` e consulta `snapshot.GetAlternateLookup<ReadOnlySpan<char>>()` diretamente da pilha sem alocar `string`.
- **Caminho de Escrita (`PolicySyncGate`):** `POST /api/policies/bulk`, `PUT /api/policies/{plate}` e `DELETE /api/policies/{plate}` adquirem `PolicySyncGate`, persistem no SQLite com `RETURNING version`, ignoram regressões de versão e realizam swap atômico via `Interlocked.Exchange` (`REG04`).

### 2. Lock Striping Fixo (64 Stripes) & Tetos em Memória
- `GateDecisionEngine` serializa decisões por cancela em um array estático `Lock[64]` indexado por hash do `GateId` (`0 B` alocados).
- `MultiFrameConsensusAggregator` limita `MaxGateIdLength = 64` e `MaxTrackedGates = 64` com evicção da cancela menos ativa.
- `AntiPassbackGuard` limita o mapa a `MaxTrackedEntries = 4.096` com auto-expurgo a cada 64 gravações.

### 3. Ingestão Zero-LOH (`ArrayPool<byte>` + `ArrayPool<float>`)
Um frame `320×180` RGB24 consome `172.800 bytes` (acima do limiar de `85.000 B` da LOH do .NET). Tanto [`GateEndpoints`](src/GateSight.Edge.Api/Endpoints/GateEndpoints.cs) (decodificando base64 diretamente com `Convert.TryFromBase64Chars`) quanto [`SyntheticPlateFrameGenerator`](src/GateSight.Inference/Synthetic/SyntheticPlateFrameGenerator.cs) alugam buffers de `ArrayPool<byte>.Shared` (`IsPooledBuffer = true`) e devolvem deterministicamente em `finally`, na evicção `DropOldest` ou no shutdown do `FrameConsumerWorker`.

### 4. Trava Exclusiva Single-Process (`.db.lock`) & Ref-Counting ONNX
```csharp
_instanceLockStream = new FileStream(
    $"{_connectionFactory.DatabaseFullPath}.lock",
    FileMode.OpenOrCreate,
    FileAccess.ReadWrite,
    FileShare.None,
    bufferSize: 1,
    FileOptions.DeleteOnClose);
```
- Impede que dois processos/containers montem o mesmo banco SQLite simultaneamente (`REG05`).
- `OnnxSessionPool` controla sessões emprestadas via *reference counting* atômico (`TryRetain` / `ReleaseRef`), impedindo destruição de sessões nativas C++ durante inferência em voo.

---

## 9. ONNX Runtime Embarcado e Fallback Sintético

```mermaid
flowchart LR
    Frame["Frame RGB24 (W x H)"] --> DetPre["RgbToTensorPreprocessor (320x320 NCHW, ArrayPool(float))"]
    DetPre --> DetRun["Pool de Sessões ONNX Detector (IntraOp Threads + Warmup)"]
    DetRun --> Nms["NonMaxSuppression.FilterInPlace (Span(Detection), Seguro NaN)"]
    Nms -->|"Melhor ROI da Placa"| OcrPre["Recorte ROI NCHW (128x64, ArrayPool(float))"]
    OcrPre --> OcrRun["Pool de Sessões ONNX OCR"]
    OcrRun --> Ctc["CtcGreedyDecoder (stackalloc, bounds long, Seguro NaN)"]
    Ctc --> Result["AnprInferenceResult (OCR Bruto + Confiança Combinada + Tempos)"]
```

- **Pesos ONNX Plugáveis (`models/`):** Em `Inference:Provider = "Auto"` (padrão), quando `models/plate-detector.onnx` e `models/plate-ocr.onnx` estão presentes, o motor ativa inferência real em `Microsoft.ML.OnnxRuntime`.
- **Warmup Obrigatório (`EdgeBootstrapHostedService`):** Invoca `IAnprEngine.WarmupAsync` (`WarmupIterations = 3`) na inicialização antes de liberar `/health/ready` (`200 OK`) (há também `OnnxWarmupHostedService` disponível em `GateSight.Inference` para hospedagem isolada).
- **Fallback Sintético Determinístico (`DeterministicAnprEngine`):** Renderiza placas Mercosul reais em RGB24 (com box blur, ruído determinístico e confusão OCR) e percorre exatamente o mesmo pipeline NCHW, NMS, consenso e SQLite WAL — permitindo rodar testes e simulador imediatamente após clonar o repositório.

---

## 10. Transactional Outbox e Claim Atômico por Lease

```text
❌ ABORDAGEM FALHA (RISCO DE DUAL-WRITE):
1. SqliteTransaction.Commit()  ──> GatePassage salva localmente
2. HttpClient.PostAsync()      ──> Queda de rede ou crash do host!
Resultado: Veículo entrou pela cancela, mas sistema remoto nunca alocou vaga.

✅ TRANSACTIONAL OUTBOX ATÔMICO:
1. Mesma transação SQLite WAL insere 'gate_passages' + 'outbox_events' (ou reverte ambos).
2. OutboxSyncWorker obtém lote vencido com lease atômico de 30s em 'next_attempt_utc'.
3. ParkMeshAllocationSyncTarget envia via HTTP com 'Idempotency-Key'.
4. Registro atualizado para 'Sent' (ou reagendado com backoff / DeadLetter).
```

### Claim Atômico com Lease (`GetDueOutboxMessagesAsync`)

```sql
BEGIN TRANSACTION;
SELECT event_id, idempotency_key, event_type, payload_json,
       status, attempt_count, max_attempts, next_attempt_utc,
       last_error, created_at_utc, sent_at_utc
FROM outbox_events
WHERE status = 'Pending' AND next_attempt_utc <= $now
ORDER BY next_attempt_utc ASC, created_at_utc ASC
LIMIT $batchSize;

UPDATE outbox_events
SET next_attempt_utc = $leaseUntil
WHERE event_id = $eventId;
COMMIT;
```

- Garante zero claims duplicados entre chamadores concorrentes (`REG05`).
- Em modo offline simulado (`NetworkFaultToggle`), o `OutboxSyncWorker` suspende consultas ao SQLite e o `OutboxSyncService` adia eventos para `MaxDelay` (`30 s`) sem incrementar `attempt_count`, mantendo **zero *write churn* no disco**.

---

## 11. Eventos de Integração e Adaptador ParkMesh

Quando `Sync:Target = "ParkMesh"`, eventos `VehicleAdmitted` são despachados assincronamente para `POST {BaseUrl}/api/parking/allocations`:

```mermaid
sequenceDiagram
    autonumber
    participant Sync as OutboxSyncService
    participant DB as SQLite WAL (outbox_events)
    participant PMTarget as ParkMeshAllocationSyncTarget
    participant ParkMesh as API ParkMesh

    Sync->>DB: Claim Lote Pendente (Lease 30s)
    Sync->>PMTarget: SendAsync(VehicleAdmittedEvent)
    PMTarget->>ParkMesh: POST /api/parking/allocations (Idempotency-Key + X-Tenant-Id)
    alt HTTP 201 Created ou 409 Conflict
        ParkMesh-->>PMTarget: Alocação Confirmada / Já Registrada
        PMTarget-->>Sync: IsSuccess = true
        Sync->>DB: Marca status = 'Sent'
    else HTTP 408 / 429 / 5xx / Timeout
        ParkMesh-->>PMTarget: Falha Transitória
        PMTarget-->>Sync: IsSuccess = false, IsRetryable = true
        Sync->>DB: Incrementa attempt_count + Backoff Exponencial
    else JSON Inválido ou 4xx Não-Retentável
        PMTarget-->>Sync: IsSuccess = false, IsRetryable = false
        Sync->>DB: Move para 'DeadLetter'
    end
```

### Exemplos de Payloads Outbox Persistidos

#### 1. `VehicleAdmittedEvent` (Persistido em `Allow`)
```json
{
  "eventId": "019a2f3e-8b10-7c4d-9e11-2a3b4c5d6e7f",
  "passageId": "019a2f3e-8b09-7120-8a01-7c9d4e5f1a2b",
  "gateId": "GATE-N1",
  "plate": "ABC1D23",
  "plateFormat": "Mercosul",
  "vehicleType": "EV",
  "confidence": 0.94,
  "decision": "Allow",
  "capturedAtUtc": "2026-11-28T18:10:00Z"
}
```

#### 2. Corpo Traduzido para o `ParkMesh` (`POST /api/parking/allocations`)
```json
{
  "gateId": "GATE-N1",
  "vehicleSessionId": "GS-ABC1D23-019a2f3e",
  "vehicleType": "EV",
  "leaseSeconds": 90
}
```

---

## 12. Semântica de Entrega e Idempotência

O GateSight opera sob entrega **Bounded At-Least-Once**:

```text
[ Evento obtido com lease de 30s ]
               │
               ▼
[ HTTP 201 Created recebido do ParkMesh ]
               │
       QUEDA DE ENERGIA ANTES DO MarkOutboxSentAsync!
               │
               ▼
[ Lease expira em 30s → Worker reenvia mesma Idempotency-Key ]
               │
               ▼
[ ParkMesh responde HTTP 409 Conflict → GateSight marca 'Sent' com segurança ]
```

- Cada evento usa `Guid.CreateVersion7` e índice `UNIQUE` em `idempotency_key` (`{GateId}:{PassageId:D}`), garantindo zero alocações duplicadas mesmo após quedas abruptas no meio do envio.

---

## 13. Política de Retry e Dead Letter Queue (DLQ)

```mermaid
flowchart TD
    Claim["Claim Evento Pendente (Lease 30s)"] --> Offline{"Rede Simulada Offline?"}
    Offline -- Sim --> Defer["Adia next_attempt_utc = now + 30s (mantém attempt_count)"]
    Offline -- Não --> Send["Executa ISyncTarget.SendAsync"]
    Send --> Result{"Sucesso ou 409 Conflict?"}
    Result -- Sim --> Sent["UPDATE status = 'Sent', sent_at_utc = now"]
    Result -- Não --> Retryable{"IsRetryable e próxima tentativa abaixo de max_attempts?"}
    Retryable -- Sim --> Backoff["ComputeDelay (1s..30s ± 20% jitter) & Reagenda Pending"]
    Retryable -- Não --> Dlq["Marca status = 'DeadLetter' (Preserva last_error)"]
    Dlq -.-> Replay["POST /api/sync/dead-letter/replay → Volta para Pending"]
```

### Tabela de Backoff Exponencial (`SyncRetryPolicy`)

| Tentativa # | Atraso Base Exponencial | Faixa com Jitter (`±20%`) | Transição no Outbox |
| :---: | :---: | :---: | :--- |
| `1` | `1 s` | `0.8 s – 1.2 s` | `Pending` (`attempt_count = 1`) |
| `2` | `2 s` | `1.6 s – 2.4 s` | `Pending` (`attempt_count = 2`) |
| `3` | `4 s` | `3.2 s – 4.8 s` | `Pending` (`attempt_count = 3`) |
| `4` | `8 s` | `6.4 s – 9.6 s` | `Pending` (`attempt_count = 4`) |
| `5` | `16 s` | `12.8 s – 19.2 s` | `Pending` (`attempt_count = 5`) |
| `6 – 9` | `30 s` *(teto `MaxDelay`)* | `24.0 s – 36.0 s` | `Pending` (`attempt_count = 6..9`) |
| `10` | Limite Terminal | — | Move para **`DeadLetter`** (`last_error` preservado) |

---

## 14. Matriz de Cenários de Falha (Failure Scenarios)

| Cenário de Falha | Comportamento Esperado | Garantia Arquitetural |
|---|---|---|
| **Queda Total de WAN** | Cache L1 decide `< 50 ms`; SQLite WAL grava passagens + `Pending`; `OutboxSyncWorker` suspende polling | Zero bloqueio na cancela & zero *churn* offline |
| **Queda de Energia durante Blecaute** | Commits WAL permanecem em disco; `<db>.lock` fecha no SO; boot retoma o dreno | Zero perda de passagens (`EdgePipelineAndOfflineSyncTests`) |
| **Relógio de Câmera Adiantado** | `MultiFrameConsensusAggregator` limita timestamps além de `now + 2000 ms` | Pista nunca congela esperando o relógio futuro |
| **Downstream HTTP 503 / 429 / Timeout** | Isolado da trajetória crítica; retenta com mesma `Idempotency-Key` e backoff | Zero alocações duplicadas (`409` = sucesso) |
| **Erro `4xx` Não-Retentável / JSON Inválido** | `ParkMeshAllocationSyncTarget` retorna `IsRetryable = false`; segue direto para `DeadLetter` | Mensagens venenosas isoladas sem travar a fila |
| **Rajada Acima da Capacidade (`> 16`)** | `BoundedChannel(DropOldest)` descarta antigos, devolve buffers ao pool e incrementa métrica | RAM constante & frames recentes priorizados |
| **Segundo Processo no Mesmo SQLite** | `<db>.lock` (`FileShare.None`) rejeita segunda instância com `IOException` | Zero *split-brain* no banco local (`REG05`) |
| **Múltiplos Claimers no Outbox** | `GetDueOutboxMessagesAsync` reserva lote com lease de 30s na mesma transação | Zero despachos sobrepostos (`REG05`) |
| **Payload Gigante / Integer Overflow** | Middleware corta acima de `512 KB`/`2 MB`/`16 MB` (`413`); validação `long` + teto `4096×4096` (`400`) | Imune a DoS na LOH e `IndexOutOfRangeException` |
| **Flood de Requisições / Força Bruta** | `TokenBucketRateLimiter` responde RFC 9457 `429` + `Retry-After` isentando `/health/*` e `/metrics` | Sondas de orquestração seguem saudáveis |
| **Falha de Disco em Modo Estrito** | `Gate:RequireAuditBeforeOpen = true` lança erro antes de `IBarrierActuator.ActuateAsync` | Zero aberturas sem auditoria (`REG04`) |

---

## 15. Inventário de Endpoints REST e Catálogo SSE

### Processamento de Cancela e Simulação (`/api/gate`)

| Método | Rota | Autenticação | Limite | Finalidade | Respostas |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `POST` | `/api/gate/frames` | `X-Api-Key` | `16 MB` | Avaliação síncrona de frame único RGB24 / sintético | `200`, `400`, `401`, `413`, `429` |
| `POST` | `/api/gate/frames/async` | `X-Api-Key` | `16 MB` | Enfileira frame no `FrameIngestionChannel` (`BoundedChannel`) | `202`, `400`, `401`, `413`, `503` |
| `POST` | `/api/gate/simulate/vehicle` | `X-Api-Key` | `512 KB` | Gera e processa rajada de `N` frames (com blur/confusão opcionais) | `200`, `400`, `401`, `413`, `429` |
| `POST` | `/api/gate/simulate/burst` | `X-Api-Key` | `512 KB` | Rajada sequencial mista de `1..30` veículos | `200`, `400`, `401`, `413`, `429` |
| `GET` | `/api/gate/state` | Leitura Opcional | — | Provedor, estado da cancela, contadores outbox, passagens e percentis | `200`, `401`, `429` |
| `GET` | `/api/gate/passages?limit=50` | Leitura Opcional | — | Lista passagens persistidas no SQLite WAL (`limit` entre `1..500`) | `200`, `401`, `429` |
| `GET` | `/api/gate/stream` | Leitura Opcional | — | Stream SSE em tempo real (`text/event-stream`, apenas via header) | `200`, `401`, `429` |

### Políticas de Acesso (`/api/policies`) — SQLite WAL + Troca Atômica L1

| Método | Rota | Autenticação | Limite | Finalidade | Respostas |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `GET` | `/api/policies` | Leitura Opcional | — | Lista regras ordenadas da cache *lock-free* `FrozenPolicyCache` | `200`, `401`, `429` |
| `POST` | `/api/policies/bulk` | `X-Api-Key` | `2 MB` | Upsert em lote em 1 transação (até `5.000` placas) + troca L1 | `200`, `400`, `401`, `413`, `429` |
| `PUT` | `/api/policies/{plate}` | `X-Api-Key` | `512 KB` | Valida e grava política (`RETURNING version`) + swap atômico L1 | `200`, `400`, `401`, `413`, `429` |
| `DELETE` | `/api/policies/{plate}` | `X-Api-Key` | — | Remoção normalizada no SQLite WAL e cache L1 | `204`, `401`, `404`, `429` |

### Sync Offline, Saúde e Observabilidade (`/api/sync`, `/health`, `/metrics`)

| Método | Rota | Autenticação | Limite | Finalidade | Respostas |
| :---: | :--- | :---: | :---: | :--- | :---: |
| `POST` | `/api/sync/network-mode` | `X-Api-Key` | `512 KB` | Alterna queda simulada (`{"offline": true\|false}`) e drena na volta | `200`, `401`, `429` |
| `GET` | `/api/sync/outbox?limit=50` | Leitura Opcional | — | Retorna contagens `pending`, `sent`, `deadLetter` e itens recentes | `200`, `401`, `429` |
| `POST` | `/api/sync/drain` | `X-Api-Key` | `512 KB` | Reseta timestamps pendentes e acorda `OutboxSyncWorker` | `202`, `401`, `429` |
| `POST` | `/api/sync/dead-letter/replay` | `X-Api-Key` | `512 KB` | Move mensagens `DeadLetter` para `Pending` e dispara retry | `200`, `401`, `429` |
| `GET` | `/metrics` | Isento | — | Endpoint Prometheus OpenTelemetry | `200` |
| `GET` | `/openapi/v1.json` | Padrão | — | Documento nativo OpenAPI v3 (.NET 10) | `200` |
| `GET` | `/health/live` | Isento | — | Sonda de liveness do processo | `200` |
| `GET` | `/health/ready` | Isento | — | Sonda de readiness validando warmup ANPR, SQLite `WAL` e L1 | `200`, `503` |

### Exemplos Concretos com `curl`

```bash
# 1. Simular passagem Mercosul com ruído (1 frame borrado + confusão posicional OCR)
curl -X POST "http://localhost:5250/api/gate/simulate/vehicle" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: edge-secret-key" \
  -d '{
    "gateId": "GATE-N1",
    "plate": "ABC1D23",
    "frameCount": 4,
    "injectBlurryFrames": 1,
    "injectOcrConfusion": true,
    "includeImageDataUrl": false
  }'

# 2. Enfileirar frame assíncrono no BoundedChannel (retorna 202 Accepted)
curl -X POST "http://localhost:5250/api/gate/frames/async" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: edge-secret-key" \
  -d '{"gateId":"GATE-N1","plateHint":"VIP9Z99","includeImageDataUrl":false}'

# 3. Carga em lote transacional (até 5.000 políticas em 1 TX + troca atômica L1)
curl -X POST "http://localhost:5250/api/policies/bulk" \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: edge-secret-key" \
  -d '{
    "items": [
      {"plate": "FLE1A23", "accessRule": "Authorized", "vehicleType": "EV", "ownerLabel": "Frota #1"},
      {"plate": "VIP2B34", "accessRule": "Vip", "vehicleType": "SUV", "ownerLabel": "Diretoria"}
    ]
  }'

# 4. Simular corte de WAN para buffering em SQLite WAL e reconectar com dreno automático
curl -X POST "http://localhost:5250/api/sync/network-mode" \
  -H "Content-Type: application/json" -H "X-Api-Key: edge-secret-key" -d '{"offline":true}'
curl -X POST "http://localhost:5250/api/sync/network-mode" \
  -H "Content-Type: application/json" -H "X-Api-Key: edge-secret-key" -d '{"offline":false}'

# 5. Assinar stream SSE em tempo real autenticado exclusivamente via header
curl -N -H "X-Api-Key: edge-secret-key" "http://localhost:5250/api/gate/stream"
```

### Catálogo de Eventos SSE (`/api/gate/stream`)

Os clientes assinam fluxos unidirecionais com filas dedicadas `BoundedChannel(64, DropOldest)` e keepalive a cada 15 segundos:

| Evento SSE | Campos do Payload | Uso no Console |
|---|---|---|
| `frame.processed` | `gateId, frameIndex, rawOcr, normalizedPlate, plateFormat, correctionCount, confidence, bbox, imageDataUrl, timingsMs` | Canvas de vídeo + bounding box + comparativo OCR bruto vs. corrigido |
| `consensus.updated` | `gateId, status, winningPlate, isFastTrack, candidates[{ plate, votes, weightedScore, averageConfidence }]` | Barras ao vivo da janela deslizante |
| `gate.decision` | `passageId, gateId, plate, plateFormat, vehicleType, decision, reason, barrierState, barrierOpened, offlineMode, confidence, votesCount, totalLatencyMs, decidedAtUtc` | Animação da cancela + linha na tabela de passagens |
| `sync.state` | `offlineSimulated, pendingCount, sentCount, deadLetterCount, targetMode` | Indicador online/offline e contadores do outbox |
| `metrics.tick` | `p50Ms, p95Ms, p99Ms, stageAveragesMs, framesProcessed, totalAllowed, totalDenied, totalDebounced, totalCorrections` | Cards de KPI e barra segmentada sub-50ms |

```text
event: gate.decision
data: {"passageId":"019a2f3e-8b09-7120-8a01-7c9d4e5f1a2b","gateId":"GATE-N1","plate":"ABC1D23","plateFormat":"Mercosul","vehicleType":"EV","decision":"Allow","reason":"AuthorizedPolicy","barrierState":"Open","barrierOpened":true,"offlineMode":false,"confidence":0.9233,"votesCount":3,"totalLatencyMs":1.482,"decidedAtUtc":"2026-11-28T18:10:00Z"}
```

---

## 16. Tratamento de Erros e ProblemDetails (RFC 9457)

Todas as falhas de validação, rejeições de autenticação, limites de payload/taxa e exceções não tratadas retornam `application/problem+json` padronizado com `traceId` e zero exposição de SQL ou stack trace:

| Condição / Falha | Status HTTP | URI `type` | Descrição |
|---|:---:|---|---|
| Placa / dimensões / JSON inválidos | `400 Bad Request` | `https://gatesight.edge/errors/invalid-*` | Falha de gramática, intervalo ou base64 |
| Cabeçalho `X-Api-Key` ausente/inválido | `401 Unauthorized` | `https://gatesight.edge/errors/unauthorized` | Falha na comparação em tempo constante |
| Placa não encontrada no `DELETE` | `404 Not Found` | `https://gatesight.edge/errors/policy-not-found` | Ausente tanto no SQLite WAL quanto no snapshot L1 |
| Corpo excede o limite da rota | `413 Payload Too Large` | `https://gatesight.edge/errors/payload-too-large` | Acima do teto de `512 KB` / `2 MB` / `16 MB` |
| Token bucket global esgotado | `429 Too Many Requests` | `https://gatesight.edge/errors/rate-limit-exceeded` | Inclui cabeçalho `Retry-After: 1` |
| Canal fechado / warmup incompleto | `503 Service Unavailable` | `https://gatesight.edge/errors/channel-closed` | Shutdown gracioso ou warmup pendente |

### Exemplos de Payloads RFC 9457

#### 1. Placa Mercosul Inválida (`400 Bad Request`)
```json
{
  "type": "https://gatesight.edge/errors/invalid-plate",
  "title": "Invalid Plate Format",
  "status": 400,
  "detail": "Plate 'INVALID' does not match Brazilian Mercosul (LLLNLNN) or Legacy (LLLNNNN) format.",
  "traceId": "0HN9A7B2C1D4E:00000012"
}
```

#### 2. Credenciais Ausentes (`401 Unauthorized`)
```json
{
  "type": "https://gatesight.edge/errors/unauthorized",
  "title": "Unauthorized",
  "status": 401,
  "detail": "Missing or invalid X-Api-Key credentials.",
  "traceId": "0HN9A7B2C1D4E:00000015"
}
```

#### 3. Payload Acima do Limite (`413 Payload Too Large`)
```json
{
  "type": "https://gatesight.edge/errors/payload-too-large",
  "title": "Payload Too Large",
  "status": 413,
  "detail": "Request body exceeds the 524288 byte limit for '/api/policies/ABC1D23'.",
  "traceId": "0HN9A7B2C1D4E:00000018"
}
```

#### 4. Limite de Taxa Excedido (`429 Too Many Requests`)
```json
{
  "type": "https://gatesight.edge/errors/rate-limit-exceeded",
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Edge API rate limit exceeded.",
  "traceId": "0HN9A7B2C1D4E:00000021"
}
```

---

## 17. Segurança, Zero-Trust em Leituras e Defesa de Runtime

```mermaid
sequenceDiagram
    autonumber
    actor Operator as Console Web / Cliente Edge
    participant Filter as Filtros ApiKey / ReadApiKey
    participant Stream as SseEventStreamHub

    Operator->>Filter: GET /api/gate/stream (Header: X-Api-Key: secret)
    Note over Filter: CryptographicOperations.FixedTimeEquals (Somente Header)
    Filter-->>Stream: 200 OK (text/event-stream via ReadableStream)

    Operator->>Filter: GET /api/gate/stream?api_key=secret (Sem Header)
    Note over Filter: Tokens em query string são estritamente banidos
    Filter-->>Operator: 401 Unauthorized (RFC 9457)
```

### Camadas de Defesa em Profundidade
1. **Por que Credenciais em URL São Banidas até no SSE (`ADR-010`):** A API nativa `EventSource` dos navegadores não permite enviar cabeçalhos customizados, o que frequentemente leva projetos a aceitarem `?api_key=` na URL — vazando segredos em logs de proxy reverso, histórico do navegador e telemetria. O GateSight substituiu `EventSource` por um leitor `fetch` + `ReadableStream` com `AbortController` (`web/app.js`), permitindo que `ReadApiKeyEndpointFilter` rejeite qualquer token via URL com `401`.
2. **Neutralização de Stored XSS & Tetos de Entrada:** Todo campo dinâmico (`plate`, `ownerLabel`, `decision`, `accessRule`) passa por `escapeHtml()` antes da inserção no DOM, apoiado por validação no backend (`OwnerLabel <= 128`, `GateId <= 64` caracteres ASCII permitidos).
3. **Defesa contra *Integer Overflow* e Amplificação de Payload:** Tanto os endpoints (`GateEndpoints`) quanto `RgbToTensorPreprocessor` usam aritmética `long` (`(long)width * height * 3L`) com teto de `4096×4096`, barrando dimensões maliciosas como `50000×50000` em `400 Bad Request`. Simultaneamente, o teto de `16 MB` do Kestrel e o middleware por rota (`512 KB` / `2 MB` / `16 MB`) cortam corpos gigantes com `413` antes do parse JSON.
4. **Rate Limiting com Isenção de Sondas:** `TokenBucketRateLimiter` aplica `300 req/s` (`QueueLimit = 0`, retornando `429` + `Retry-After`) isentando `/health/live`, `/health/ready` e `/metrics` para que orquestradores nunca reiniciem o nó sob pico de tráfego.

---

## 18. Observabilidade, OpenTelemetry, Prometheus e Grafana

```mermaid
sequenceDiagram
    autonumber
    participant Pipe as GateProcessingPipeline
    participant Otel as GateSightTelemetry (ActivitySource)
    participant Metrics as PipelineMetrics (Meter)
    participant Prom as Prometheus (/metrics)
    participant Collector as Coletor OTLP (Opcional)
    participant Graf as Dashboard Grafana

    Pipe->>Otel: StartActivity("gate.process_frame")
    Pipe->>Metrics: Registra latência por estágio, decisão, drops e correções OCR
    Otel-->>Collector: Exportação OTLP opcional (OTEL_EXPORTER_OTLP_ENDPOINT)
    Metrics-->>Prom: Expõe endpoint /metrics para coleta
    Prom->>Graf: Coleta séries gatesight_pipeline_* e gatesight_decisions_total
```

### Séries Prometheus Expostas (`/metrics`)

| Métrica | Tipo | Labels Limitadas | Significado |
|---|---|---|---|
| `gatesight_pipeline_stage_duration_ms` | Histogram | `stage` (`preprocess`, `detect`, `ocr`, `decision`, `sqlite_commit`) | Latência de cada estágio em ms |
| `gatesight_pipeline_total_duration_ms` | Histogram | `provider`, `decision` | Latência ponta a ponta na borda em ms |
| `gatesight_decisions_total` | Counter | `gate_id` *(teto 64 + `"other"`)*, `outcome`, `offline_mode` | Decisões por resultado e conectividade |
| `gatesight_frames_dropped_total` | Counter | `reason` (`backpressure`, `invalid_plate`, `low_confidence`) | Contadores de descarte |
| `gatesight_ocr_corrections_total` | Counter | `format` (`mercosul`, `legacy`) | Leituras recuperadas via gramática posicional |
| `gatesight_outbox_sync_attempts_total` | Counter | `target`, `result` | Desfechos de envio (`success`, `retry`, `dead_letter`) |
| `gatesight_outbox_pending` | Gauge | — | Backlog pendente atual no outbox |

### Dashboard Grafana Pré-Provisionado (`deploy/grafana-dashboard.json`)

| Painel | Expressão PromQL | Visualização |
|---|---|---|
| **End-to-End Edge Latency (P50 / P95 / P99)** | `histogram_quantile(0.95, sum(rate(gatesight_pipeline_total_duration_ms_bucket[1m])) by (le))` | Série Temporal (Meta SLA 50 ms) |
| **Per-Stage P95 Latency Breakdown** | `histogram_quantile(0.95, sum(rate(gatesight_pipeline_stage_duration_ms_bucket[1m])) by (le, stage))` | Quebra por Estágio |
| **Decision Rate by Outcome** | `sum(rate(gatesight_decisions_total[1m])) by (outcome)` | Vazão (req/s) |
| **Pending SQLite WAL Outbox Events** | `gatesight_outbox_pending` | Indicador de Backlog |
| **Positional OCR Corrections Saved** | `sum(rate(gatesight_ocr_corrections_total[1m])) by (format)` | Taxa de Recuperação OCR |
| **Dropped Frames by Reason** | `sum(rate(gatesight_frames_dropped_total[1m])) by (reason)` | Monitor de Backpressure e Quedas |

### Resposta das Sondas de Saúde

```json
// GET /health/ready -> 200 OK
{
  "status": "ready",
  "provider": "Synthetic",
  "warmedUp": true,
  "sqliteJournalMode": "wal",
  "policyCount": 6
}
```

---

## 19. Console Visual Zero-Build (`web/`)

Servido estaticamente pelo `GateSight.Edge.Api` em `http://localhost:5250/` (`index.html`, `styles.css`, `gate-canvas.js`, `app.js`):
1. **Viewport da Câmera & Cancela:** Desenha frames no Canvas 2D com bounding boxes coloridos (`Open` verde, `Denied` vermelho, `Closed` âmbar), comparativo OCR bruto vs. normalizado e animação suave do braço da cancela.
2. **Consenso Multi-Frame & Controles:** Barras de votação ponderada ao vivo + botões para Autorizado (`ABC1D23`), Blacklist (`BAD0X99`), Blur + Confusão OCR, Anti-Passback (`2×`), Rajada de 10 Veículos, Canal Assíncrono (`202`), Placa Customizada e Corte de Rede WAL.
3. **Orçamento de Latência Sub-50ms:** Cartões P50/P95/P99 em tempo real, barra segmentada por estágio (`Preprocess`, `Detect`, `OCR`, `Decision`, `SQLite WAL`) e contador de correções OCR.
4. **Tabela Offline WAL & Auditoria:** Contadores `Pending / Sent / DLQ` atualizados por SSE e histórico de passagens.
5. **Gerenciador L1 de Políticas & Sessão:** CRUD inline `PUT`/`DELETE /api/policies/{plate}` (`Snapshot v#`) e campo de sessão `X-Api-Key` (`sessionStorage`) usado tanto em REST quanto no cliente SSE via `fetch`.

---

## 20. Estrutura do Repositório (Project Structure)

```text
GateSight.sln
├── .github/
│   └── workflows/ci.yml                       # Build Release + Testes Unitários/Integração + Cobertura Cobertura
├── deploy/
│   ├── prometheus.yml                         # Alvo de scrape Prometheus (:5250/metrics)
│   ├── grafana-datasources.yml                # Provisionamento automático do datasource Prometheus
│   ├── grafana-dashboards.yml                 # Provedor de diretório de dashboards
│   └── grafana-dashboard.json                 # Dashboard Grafana de 6 painéis para telemetria GateSight
├── docs/
│   ├── ADRS.md                                # Architectural Decision Records (ADR-001 a ADR-010)
│   ├── API-CONTRACTS-AND-INTEGRATION.md       # Contratos REST, catálogo SSE, adaptador ParkMesh e console
│   ├── ARCHITECTURE.md                        # Topologia do sistema e limites modulares
│   ├── BENCHMARKS-PHASE1.md                   # Relatório empírico BenchmarkDotNet (16 benchmarks)
│   ├── DOMAIN-AND-PIPELINE.md                 # Gramática Mercosul, consenso e orçamento de latência
│   ├── ROADMAP-AND-TESTING.md                 # Fases de execução e catálogo OpenTelemetry
│   ├── STORAGE-AND-OFFLINE-SYNC.md            # Internos SQLite WAL, schema outbox e matriz de falhas
│   └── TESTING-STRATEGY-AND-MATRIX.md         # Pirâmide ISTQB completa, traits e baseline de cobertura
├── models/                                    # Diretório plug-and-play para pesos ONNX locais
├── src/
│   ├── GateSight.Domain/                      # Placas, Consenso, AntiPassbackGuard, GateDecisionEngine, Eventos
│   ├── GateSight.Application/                 # Portas, GateProcessingPipeline, FrameIngestionChannel, OutboxSyncService, Métricas
│   ├── GateSight.Inference/                   # RgbToTensorPreprocessor, Span NMS, CtcGreedyDecoder, OnnxSessionPool, Sintético
│   ├── GateSight.Storage/                     # FrozenPolicyCache (L1) & SqliteEdgeStore (WAL, .db.lock, lease claim)
│   └── GateSight.Edge.Api/                    # Minimal APIs, limites taxa/corpo, workers, hub SSE e adaptador ParkMesh
├── web/                                       # Console Canvas 2D zero-build (index.html, styles.css, app.js, gate-canvas.js)
├── tests/
│   ├── GateSight.UnitTests/                   # 140 testes unitários, ONNX Runtime, Caixa-Preta e Caixa-Branca
│   ├── GateSight.IntegrationTests/            # 40 testes de integração, sistema, UAT, smoke, contrato, caos, NFR e regressão
│   ├── GateSight.Benchmarks/                  # Suíte BenchmarkDotNet de latência e alocações
│   └── k6/                                    # Scripts k6: smoke, load, pico 40 VUs e caos offline
├── Dockerfile                                 # Imagem multi-stage .NET 10 rodando como usuário não-root `app`
└── docker-compose.yml                         # Edge standalone + perfis `observability` e `loadtest`
```

---

## 21. Estratégia de Testes Automatizados (Matriz ISTQB)

```text
Resumo da Execução da Suíte (dotnet test GateSight.sln -c Release):
  Total de Testes Automatizados: 180 (140 Unidade + 40 Integração/Sistema/Aceitação/Caos/NFR/Regressão)
  Falhas: 0
  Ignorados: 0
  Status: 100% VERDE
```

### Divisão Ortogonal ISTQB ([docs/TESTING-STRATEGY-AND-MATRIX.md](docs/TESTING-STRATEGY-AND-MATRIX.md))

| Dimensão | Filtro de Trait | Escopo Verificado |
|---|---|---|
| **Níveis de Teste** | `TestLevel=Unit\|Integration\|System\|Acceptance` | Isolamento de componentes (`MercosulPlateNormalizer`, `FrozenPolicyCache`, `Consensus`, `AntiPassback`), integração real com `OnnxAnprEngine` + `SqliteEdgeStore` WAL, fluxos E2E em `WebApplicationFactory` e 5 cenários de aceite (`UAT01`–`UAT05`) |
| **Tipos de Teste** | `TestType=Functional\|NonFunctional\|Smoke\|Contract\|Confirmation\|Regression\|Maintenance` | Regras funcionais, SLA P95 `< 50 ms`, concorrência sob carga, flood de 1.000 frames no canal, defesa XSS/SQLi/overflow/`413`/`429`, 5 contratos SSE, `CONF01`–`CONF03`, `REG01`–`REG05`, `MAINT01`–`MAINT03` e caos `CHAOS01` |
| **Técnicas de Projeto** | `TestTechnique=BlackBox\|WhiteBox` | Particionamento de Equivalência, Análise de Valor Limite, Tabela de Decisão (9 cenários), Transição de Estados e Caixa-Branca (`GC.GetAllocatedBytesForCurrentThread() == 0`, *dispose* ONNX em voo, trava `.db.lock` e *lease claim* concorrente) |

### Baseline de Cobertura de Código (`coverlet.collector`, XPlat Cobertura)

| Assembly | Cobertura de Linhas | Cobertura de Branches | Destaques |
|---|---:|---:|---|
| `GateSight.Storage` | **98.0%** | **91.2%** | Inicialização WAL, transação atômica, rollback (`REG02`), bulk sync, `.db.lock`, retenção |
| `GateSight.Domain` | **94.0%** | **92.6%** | Gramática OCR posicional, consenso deslizante, clock skew, proteção a empate, anti-passback |
| `GateSight.Application` | **92.2%** | **71.4%** | Orquestração de pipeline, modo fail-open vs. estrito, drops do canal, retries e DLQ |
| `GateSight.Inference` | **91.5%** | **72.8%** | `Microsoft.ML.OnnxRuntime` real em pool + warmup + NCHW/NMS/CTC/PNG + sintético |
| `GateSight.Edge.Api` | **80.9%** | **54.5%** | Minimal APIs, RFC 9457, `X-Api-Key`, middlewares `413`/`429`, SSE, `ParkMesh` e shutdown gracioso |

---

## 22. Ambiente Containerizado (Docker & Compose)

```mermaid
graph TD
    subgraph Host ["Docker Host (Rede Bridge Compose)"]
        Edge["gatesight (API Edge + Web UI :5250)"]
        Prom["prometheus (:9090, perfil: observability)"]
        Graf["grafana (:3000, perfil: observability)"]
        K6["grafana/k6 (perfil: loadtest)"]
    end

    Edge --- VolData[("Volume Bind: ./data → /app/data")]
    Edge --- VolModels[("Volume Bind: ./models → /app/models")]
    Prom -->|"Coleta /metrics"| Edge
    Graf -->|"Consultas PromQL"| Prom
    K6 -->|"Carga & Caos"| Edge
```

O [Dockerfile](Dockerfile) realiza build multi-stage em `.NET 10` (`Release`, `--no-restore`), empacota sobre `aspnet:10.0`, instala apenas `curl` para o `HEALTHCHECK` (`GET /health/live`), ajusta permissões em `/app/data` e `/app/models` e executa como usuário não-root `USER app`. O pipeline CI (`.github/workflows/ci.yml`) também executa varredura automatizada de vulnerabilidades com **Trivy** (`CRITICAL,HIGH`).

---

## 23. Pilha Tecnológica (Technology Stack)

| Componente | Pacote / Versão | Papel na Arquitetura |
|---|---|---|
| **Runtime & Framework** | `.NET 10.0` / `C# 14` | Host edge de nó único, Minimal APIs, `Span<T>`, `FrozenDictionary`, `TimeProvider` |
| **Inferência ONNX** | `Microsoft.ML.OnnxRuntime 1.22.0` | Execução nativa em pool de detector e OCR CTC |
| **Persistência Edge** | `Microsoft.Data.Sqlite 10.0.15` / `SQLitePCLRaw 2.1.14` | SQLite WAL em disco, outbox atômico e comandos parametrizados |
| **Defesa de Taxa** | `System.Threading.RateLimiting` | Token bucket global com HTTP `429` + `Retry-After` |
| **Telemetria** | `OpenTelemetry.Exporter.Prometheus.AspNetCore 1.21.0-beta.1` & `OTLP 1.21.0` | Métricas Prometheus `/metrics` e traces distribuídos |
| **Observabilidade** | Prometheus + Grafana | Dashboards pré-provisionados de P50/P95/P99 e estágios |
| **Testes & Cobertura** | `xUnit 2.9.3`, `Mvc.Testing`, `TimeProvider.Testing`, `Coverlet` | 180 testes ISTQB e verificação determinística no tempo |
| **Benchmarks & Carga** | `BenchmarkDotNet 0.14.0`, `Grafana k6` | Validação `0 B` no hot path + stress 40 VUs e caos offline |

---

## 24. Instruções de Execução (Getting Started)

### Pré-requisitos
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.x`)
- Opcionais: [Docker & Docker Compose](https://www.docker.com/) e [Grafana k6](https://k6.io/)

### 1. Clonar, Compilar e Executar os 180 Testes

```bash
git clone https://github.com/DevYuriVieira/GateSight.git
cd GateSight

dotnet build GateSight.sln -c Release
dotnet test GateSight.sln -c Release --no-build
```

### 2. Iniciar o Host Edge e Abrir o Console Visual

```bash
dotnet run --project src/GateSight.Edge.Api/GateSight.Edge.Api.csproj
```

Acesse `http://localhost:5250/` para o console Canvas 2D, `/metrics` para Prometheus, `/openapi/v1.json` para OpenAPI e `/health/ready` para readiness.

### 3. Executar Benchmarks, Suítes k6 e Perfis Docker

```bash
# Microbenchmarks (BenchmarkDotNet Release + [MemoryDiagnoser])
dotnet run --project tests/GateSight.Benchmarks/GateSight.Benchmarks.csproj -c Release -- --filter * --job short

# Stack completa de observabilidade (Edge + Prometheus + Grafana)
docker compose --profile observability up --build

# Suítes k6 (com a API em execução na porta 5250)
k6 run tests/k6/smoke.js
k6 run tests/k6/load.js
k6 run tests/k6/stress-and-spike.js
k6 run tests/k6/offline-chaos.js
```

---

## 25. Configurações e Variáveis de Ambiente

| Chave / Variável | Padrão | Finalidade |
|---|---|---|
| `Storage__DatabasePath` | `data/gatesight-edge.db` | Caminho do SQLite WAL em disco (`<db>.lock` ao lado) |
| `Storage__EnforceSingleProcessLock` | `true` | Trava exclusiva de SO `FileShare.None` no startup |
| `Storage__OutboxClaimLeaseSeconds` | `30` | Duração do lease transacional de claim no outbox |
| `Storage__BusyTimeoutMs` | `3000` | Tempo de espera SQLite antes de timeout |
| `Storage__CacheSizeKb` | `16000` | Alocação de cache de páginas SQLite (`16 MB`) |
| `Storage__SeedDemoPolicies` | `true` | Popula 6 políticas demonstrativas se o banco iniciar vazio |
| `Gate__Mode` | `StrictWhitelistOnly` | `StrictWhitelistOnly` ou `OpenVisitorAllowed` |
| `Gate__AntiPassbackCooldownSeconds` | `15` | Janela de debounce por `(GateId, Plate)` |
| `Gate__RequireAuditBeforeOpen` | `false` | `false` = prioridade *fail-open*; `true` = exige commit WAL antes de abrir |
| `Consensus__WindowDurationMs` | `450` | Janela temporal de votação (`MaxClockSkewMs=2000`, `MaxTrackedGates=64`) |
| `Inference__Provider` | `Auto` | `Auto`, `Onnx` ou `Synthetic` |
| `Inference__DetectorModelPath` | `models/plate-detector.onnx` | Caminho local do modelo detector ONNX |
| `Inference__OcrModelPath` | `models/plate-ocr.onnx` | Caminho local do modelo CTC OCR ONNX |
| `Sync__Target` | `LocalSink` | `LocalSink` (autônomo) ou `ParkMesh` |
| `Sync__ParkMesh__BaseUrl` | `http://localhost:5150` | Endpoint downstream do ParkMesh |
| `Sync__ParkMesh__TenantId` | `shopping-norte` | Cabeçalho `X-Tenant-Id` enviado ao ParkMesh |
| `Security__ApiKey` | `""` | Segredo `X-Api-Key` em tempo constante nas rotas de mutação |
| `Security__ProtectReadEndpoints` | `false` | Estende `X-Api-Key` via cabeçalho para leituras e SSE |
| `Security__RateLimitPermitLimit` | `300` | Limite global do TokenBucket por `RateLimitWindowSeconds` |
| `Retention__SentOutboxRetentionDays` | `7` | Limpa `Sent` outbox (`PassageRetentionDays=30`) + WAL `TRUNCATE` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(vazio)* | Ativa exportação OTLP de spans OpenTelemetry |

---

## 26. Decisões Arquiteturais Fundamentadas e Escopo Deliberado

### Por Que Esta Arquitetura
- **Clean Architecture sem Frameworks Pesados:** Isolar `GateSight.Domain` com zero pacotes NuGet preserva testes determinísticos (`TimeProvider`) e hot paths abaixo de microssegundos sem overhead de reflexão (`MediatR`/`AutoMapper`).
- **SQLite WAL em Disco (`ADR-002`, `ADR-008`):** Resiste a reinicializações bruscas mantendo leituras concorrentes livres e commits na casa de `121 µs`.
- **`FrozenDictionary` + `Span<char>` (`ADR-003`):** Entrega consultas de `4.65 ns` (`string`) e `11.46 ns` (`Span`) com `0 B` alocados sobre 10.000 regras.
- **Disciplina de Código Autoexplicativo:** Código enxuto com tipos fortes e helpers coesos; comentários aparecem apenas quando explicam invariantes sutis de concorrência ou segurança.

### Escopo Deliberado: Por Que NÃO Redis / Kafka / PostgreSQL / EF Core / ImageSharp
- **Por que NÃO Microsserviços / PostgreSQL / RabbitMQ na Cancela?** Serialização entre processos locais consome o orçamento sub-50ms e aumenta pontos de falha em hardware embarcado (`ADR-001`).
- **Por que NÃO Redis?** `FrozenPolicyCache` já atende leituras L1 em nanossegundos na RAM do processo, sem chamadas de socket.
- **Por que NÃO Apache Kafka?** Nós de borda demandam fila local persistida e despacho HTTP idempotente em lote, não um cluster distribuído de commit log.
- **Por que NÃO EF Core?** Comandos `Microsoft.Data.Sqlite` diretos evitam alocações do *change tracker* e habilitam controle explícito de `RETURNING` e PRAGMAs WAL.
- **Por que NÃO `SixLabors.ImageSharp`?** Substituído pelo encoder próprio `Rgb24PngEncoder` (`ZLibStream` + CRC32), eliminando restrições comerciais de licença e CVEs de terceiros.

---

## 27. Modelo de Confiabilidade Ponta a Ponta

```mermaid
sequenceDiagram
    autonumber
    actor Veiculo as Veículo no Laço Indutivo
    participant Api as GateEndpoints / FrameWorker
    participant Inf as Motor ANPR + Normalizer
    participant Dom as Consenso + Decisão + Cache L1
    participant Bar as IBarrierActuator
    participant Wal as SQLite WAL (Disco + .db.lock)
    participant Sync as OutboxSyncWorker
    participant PM as ParkMesh / LocalSink

    Note over Veiculo,Wal: Fronteira de Consistência Imediata (SLA abaixo de 50 ms)
    Veiculo->>Api: Rajada da Câmera (3-4 Frames, ArrayPool(byte))
    Api->>Inf: Preprocess NCHW (0 B) + Detecção + OCR + Normalização Span
    Inf->>Dom: Observe Frame → Consenso → Consulta L1 (0 B)
    Dom-->>Bar: ActuateAsync (Abre em Fail-Open; ou após Commit no modo Estrito)
    Dom->>Wal: BEGIN TX → INSERT gate_passages + INSERT outbox_events → COMMIT
    Api-->>Veiculo: HTTP 200 OK / SSE gate.decision

    Note over Sync,PM: Fronteira de Consistência Eventual Downstream (Isolada de Falhas)
    Sync->>Wal: Claim Atômico com Lease 30s (status='Pending' AND next_attempt_utc ≤ now)
    Sync->>PM: POST /api/parking/allocations (Header: Idempotency-Key)
    PM-->>Sync: HTTP 201 Created / 409 Conflict
    Sync->>Wal: UPDATE outbox_events SET status = 'Sent'
```

---

## 28. Decisões Arquiteturais Formalizadas (ADRs)

| ADR | Decisão | Foco Arquitetural |
|---|---|---|
| [ADR-001](docs/ADRS.md#adr-001-single-node-edge-process-instead-of-microservices) | Processo Edge de Nó Único | Zero saltos internos de rede dentro do orçamento `< 50 ms` |
| [ADR-002](docs/ADRS.md#adr-002-disk-backed-sqlite-in-wal-mode-instead-of-memory) | SQLite WAL em Disco | Sobrevivência a energia e restarts durante quedas de WAN |
| [ADR-003](docs/ADRS.md#adr-003-lock-free-frozendictionary-with-atomic-snapshot-swap-for-l1-policies) | Cache L1 `FrozenDictionary` Lock-Free | Leituras `0 B` em nanossegundos (`Volatile.Read`) + swap atômico |
| [ADR-004](docs/ADRS.md#adr-004-multi-frame-consensus-with-positional-mercosul-ocr-correction) | Consenso Multi-Frame + Gramática Mercosul | Neutraliza ruído óptico em frame único preservando posição 4 |
| [ADR-005](docs/ADRS.md#adr-005-embedded-onnx-runtime-with-deterministic-synthetic-fallback) | ONNX Embarcado + Fallback Sintético | Execução idêntica com grafos `.onnx` locais ou frames sintéticos |
| [ADR-006](docs/ADRS.md#adr-006-low-gc-hot-path-verified-empirically-with-benchmarkdotnet) | Hot Path Low-GC Validado via BenchmarkDotNet | `Span<T>`, `stackalloc`, `ArrayPool<T>` comprovados com `[MemoryDiagnoser]` |
| [ADR-007](docs/ADRS.md#adr-007-optional-decoupled-parkmesh-integration-via-outbox-adapter) | Adaptador Outbox Desacoplado (`ParkMesh`) | Zero acoplamento entre repositórios + encaminhamento idempotente |
| [ADR-008](docs/ADRS.md#adr-008-dedicated-serialized-sqlite-wal-writer-and-bounded-dropoldest-frame-consumer) | Writer WAL Dedicado + Canal `DropOldest` | Remove overhead de PRAGMA por escrita e limita RAM de rajada |
| [ADR-009](docs/ADRS.md#adr-009-configurable-fail-open-vs-strict-audit-first-actuation-and-zero-loh-frame-ingestion) | Fail-Open vs. Audit-First & Zero-LOH | Ordenação configurável + decode base64 em `ArrayPool<byte>` + `PolicySyncGate` |
| [ADR-010](docs/ADRS.md#adr-010-header-only-fetch-sse-granular-requestrate-limits-and-single-process-db-lock--lease-claim) | SSE via Header, Limites & `.db.lock` | Zero credenciais em URL, `413`/`429`, trava de SO e lease atômico de 30s |

---

## 29. Cadernos Operacionais de Remediação (SRE Runbooks)

| Cenário de Runbook | Gatilho / Detecção | Ação Imediata de Mitigação |
|---|---|---|
| **Boot Bloqueado por `.db.lock`** | Startup lança `IOException` citando `<db>.lock` | Verificar via `ps` / `docker ps` se outro container ou PID `GateSight.Edge.Api` ainda segura o arquivo SQLite; encerrar instância duplicada e reiniciar |
| **Queda Prolongada de WAN / Backlog** | `gatesight_outbox_pending` crescendo; SSE `sync.state` offline | Cancela segue operando normalmente (`SQLite WAL`); restaurar link, checar `/api/sync/outbox` e chamar `POST /api/sync/network-mode {"offline": false}` ou `/api/sync/drain` |
| **Eventos Acumulando em `DeadLetter`** | `deadLetterCount > 0` em `/api/sync/outbox` | Inspecionar `lastError`, corrigir credenciais/URL/schema do `ParkMesh` e chamar `POST /api/sync/dead-letter/replay` |
| **Modelo ONNX Corrompido ou Ausente** | Falha em `OnnxSessionPool` na inicialização | Validar checksum de `models/plate-detector.onnx` e `plate-ocr.onnx` ou alternar temporariamente para `Inference__Provider=Synthetic` |

---

## 30. Objetivos de Nível de Serviço (SLOs) e Error Budgets

| Fluxo de Serviço | Indicador (SLI) | Meta de SLO (30 Dias) | Error Budget Mensal | Limiar de Alerta |
|---|---|---|---|---|
| **Decisões na Cancela** | HTTP `2xx`/`4xx` vs. `5xx` em `/api/gate/*` | `>= 99.95%` Disponibilidade | `0.05%` (~21,6 min) | `2%` consumido em 1h; `5%` em 6h |
| **Latência Sub-50ms** | P95 `stageTimingsMs.total` (sintético / ONNX em pool) | `<= 50 ms` (P95) | `5%` amostras `> 50 ms` | P95 `> 45 ms` por 5 min |
| **Durabilidade Offline** | Aberturas confirmadas salvas em `gate_passages` + `outbox` | `100%` (`0` perdas) | `0` gravações perdidas | Qualquer `SQLITE_BUSY` ou exceção I/O |
| **Recuperação do Outbox** | Tempo de dreno após restauração de rede | `<= 5 s` a cada 100 eventos | `5%` atrasados `> 5 s` | `deadLetterCount > 0` ou fila estagnada |

---

## 31. Benchmarks Empíricos (`BenchmarkDotNet` & Suíte `k6`)

### Baseline `BenchmarkDotNet v0.14.0` ([docs/BENCHMARKS-PHASE1.md](docs/BENCHMARKS-PHASE1.md))

Medições executadas em `.NET 10.0.11 (X64 RyuJIT AVX2)`, Windows 11, `[MemoryDiagnoser]`, com **10.000 políticas ativas** carregadas na `FrozenPolicyCache`:

| Benchmark | Média | Erro | Desvio Padrão | Gen0 | Alocado |
|---|---:|---:|---:|---:|---:|
| `Normalizer: Invalid short (target: 0 B)` | **3.147 ns** | 0.9744 ns | 0.0534 ns | — | **0 B** |
| `Normalizer: Invalid noise (target: 0 B)` | **8.293 ns** | 0.5758 ns | 0.0316 ns | — | **0 B** |
| `Normalizer Span TryNormalize (target: 0 B)` | **12.474 ns** | 2.7562 ns | 0.1511 ns | — | **0 B** |
| `Normalizer: Valid Legacy clean` | **15.880 ns** | 2.4853 ns | 0.1362 ns | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul clean` | **16.598 ns** | 1.7673 ns | 0.0969 ns | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul + OCR correction` | **23.483 ns** | 7.7227 ns | 0.4233 ns | 0.0063 | **40 B** |
| `L1 FrozenPolicyCache lookup (10k policies, string hit, 0 B)` | **4.648 ns** | 1.8856 ns | 0.1034 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span hit, 0 B)` | **11.458 ns** | 1.8901 ns | 0.1036 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span miss, 0 B)` | **12.173 ns** | 3.1984 ns | 0.1753 ns | — | **0 B** |
| `Hot Path: Span Normalize + L1 Policy Lookup (0 B)` | **22.051 ns** | 7.8637 ns | 0.4310 ns | — | **0 B** |
| `GateDecisionEngine: Evaluate authorized plate` | **123.751 ns** | 139.4643 ns | 7.6445 ns | 0.0203 | **128 B** |
| `Consensus: 3-frame weighted quorum cycle` | **320.200 ns** | 168.7302 ns | 9.2487 ns | 0.0610 | **384 B** |
| `Postprocess: Span NonMaxSuppression in-place (10 boxes, 0 B)` | **53.92 ns** | 9.860 ns | 0.540 ns | — | **0 B** |
| `OCR Postprocess: CtcGreedyDecoder (24x37 logits)` | **1.345 µs** | 0.178 µs | 0.010 µs | 0.0057 | **40 B** |
| `Preprocess: 320x180 RGB24 -> 320x320 NCHW (ArrayPool, 0 B)` | **137.221 µs** | 26.146 µs | 1.433 µs | — | **0 B** |
| `Storage: SQLite WAL atomic passage + outbox commit` | **120.943 µs** | 16.706 µs | 0.916 µs | 1.3428 | **9,179 B** |

### Verificação do Orçamento de Latência e Memória
- **Leituras inválidas / ruidosas:** `3.15–8.29 ns` com **`0 B` alocados**.
- **Normalização Span + correção OCR + lookup L1 (10 mil políticas):** `22.05 ns` com **`0 B` alocados**.
- **Pré-processamento RGB24 → NCHW (`320×180 → 320×320`):** `0.137 ms` com **`0 B` na heap**.
- **NMS *in-place* em `Span` (`10` detecções):** `53.92 ns` com **`0 B` alocados**.
- **Commit atômico SQLite WAL (`passage + outbox`):** `0.121 ms` (contra orçamento de `< 4 ms`).

### Suíte de Carga, Stress e Caos Offline `k6` (`tests/k6/`)

| Script | Perfil de Carga | Thresholds Exigidos pelo `k6` |
|---|---|---|
| [tests/k6/smoke.js](tests/k6/smoke.js) | `1 VU / 10s`: probes health/WAL + simulação ruidosa + `/metrics` | `http_req_failed == 0`, `http_req_duration p(95) < 150ms`, `gatesight_edge_total_latency_ms p(95) < 50ms` |
| [tests/k6/load.js](tests/k6/load.js) | `5 → 15 VUs / 60s`: 4 cancelas + placas Mercosul variadas + `/api/gate/state` | `http_req_failed < 1%`, `http_req_duration p(95) < 120ms`, `p(99) < 250ms`, `edge p(95) < 50ms` |
| [tests/k6/stress-and-spike.js](tests/k6/stress-and-spike.js) | Pico de `40 VUs` + `2` VUs executando swaps atômicos concorrentes na L1 | `http_req_failed < 1%`, zero `5xx`, `http_req_duration p(95) < 250ms`, `edge p(95) < 50ms` |
| [tests/k6/offline-chaos.js](tests/k6/offline-chaos.js) | `6 VUs / 20s` com rede cortada (`offline: true`) → reconecta e valida `pending == 0` e `deadLetter == 0` | `http_req_failed == 0`, `edge p(95) < 50ms` |

---

## 32. Roadmap de Evoluções Futuras

- [x] **Domínio Zero-Dependências e Normalizador Mercosul:** Correção posicional sobre `ReadOnlySpan<char>` (`0 B` em leituras inválidas/span).
- [x] **Consenso Multi-Frame e Anti-Passback:** Fast-track, proteção contra empate, clamp de *clock skew*, 64 lock stripes e tetos em memória.
- [x] **Cache L1 `FrozenDictionary` + Bulk Policy Sync:** Leituras `0 B`, linearizabilidade via `PolicySyncGate` e upserts com `RETURNING version`.
- [x] **Inferência Zero-LOH e ONNX Runtime Embarcado:** Buffers RGB24 e NCHW em `ArrayPool`, *reference counting* atômico, NMS/CTC seguros contra `NaN` e motor sintético.
- [x] **Outbox SQLite WAL + `.db.lock` & Lease Claim:** `passage + outbox` atômicos, `sqliteCommitMs` real persistido, replay de DLQ, zero-churn offline e retenção dupla.
- [x] **Segurança & Observabilidade de Borda:** SSE via `fetch` autenticado por header, limites `413`/`429` RFC 9457, `ProtectReadEndpoints`, Prometheus/Grafana e 180 testes ISTQB.
- [ ] **Drivers Físicos de Borda em Campo:** Pesos `.onnx` Mercosul/Antiga treinados em INT8, captura de vídeo RTSP/V4L2 em tempo real e acionamento físico Modbus TCP / GPIO com retorno de laço indutivo.

---

## 33. Autor

**Autor:** Yuri Vieira  
**GitHub:** [https://github.com/DevYuriVieira](https://github.com/DevYuriVieira)  
**Copyright:** © 2026 Yuri Vieira — Todos os Direitos Reservados (proibida cópia, modificação ou redistribuição sem autorização por escrito).
