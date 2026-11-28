# GateSight

[![CI](https://github.com/DevYuriVieira/GateSight/actions/workflows/ci.yml/badge.svg)](https://github.com/DevYuriVieira/GateSight/actions/workflows/ci.yml)

Offline-first edge ANPR/LPR gate control engine built with **.NET 10 (C# 14)** for deterministic **sub-50ms** barrier decisions and a **low-GC** hot path.

---

## Problem Statement

Conventional parking barriers, logistics gates, and free-flow access lanes typically break down across four operational failure modes:

1. **Network dependency on the critical path:** Synchronous HTTP/RPC calls to a central server stall vehicle entry whenever connectivity degrades or upstream latency spikes.
2. **Single-frame OCR false negatives:** Motion blur, glare, or oblique angles misread a single frame (e.g., `ABC1D28` instead of `ABC1D23`) and wrongly block authorized vehicles.
3. **Garbage collection tail latency at 15–30 FPS:** Repeatedly allocating image buffers, float tensors, and intermediate strings per frame promotes objects to Gen2/LOH and introduces unpredictable P99 pauses.
4. **Audit loss across power or network outages:** In-memory queues lose passage records and downstream sync events if the edge host restarts while disconnected.

---

## Architecture Overview

GateSight runs as a **single-node edge process** with no external brokers or databases required at the barrier:

```mermaid
flowchart LR
    Cam["Camera / Synthetic Burst"] --> Ch["BoundedChannel (DropOldest)"]
    Ch --> Pre["RgbToTensorPreprocessor (ArrayPool / Span)"]
    Pre --> Inf["ONNX Runtime / Deterministic Engine"]
    Inf --> Norm["MercosulPlateNormalizer (ReadOnlySpan)"]
    Norm --> Cons["MultiFrameConsensusAggregator"]
    Cons --> Dec["GateDecisionEngine (L1 FrozenDictionary + Anti-Passback)"]
    Dec --> Bar["IBarrierActuator"]
    Dec --> Wal["SQLite WAL (gate_passages + outbox_events)"]
    Wal --> Sync["OutboxSyncWorker (Backoff + Idempotency)"]
    Sync -. "Optional when online" .-> Downstream["ParkMesh API / Local Sink"]
```

### Core Engineering Decisions

- **Low-GC Hot Path (`Span<T>`, `stackalloc`, `ArrayPool<T>`):** Frame-to-NCHW tensor conversion uses pooled `float[]` buffers returned in `finally`; Non-Maximum Suppression runs in-place on `Span<Detection>` with `0 B` heap allocation; `MercosulPlateNormalizer` validates and corrects Brazilian **Mercosul (`LLLNLNN`)** and **Legacy (`LLLNNNN`)** plates over `ReadOnlySpan<char>` with `0 B` allocated on invalid/noisy reads.
- **Multi-Frame Consensus & Anti-Passback:** Sliding temporal window (`450 ms`) with confidence-weighted voting, tie protection, high-confidence consecutive fast-track (`>= 0.97`), and per-`(GateId, Plate)` cooldown (`15 s`) to prevent duplicate barrier actuations.
- **Lock-Free L1 Policy Cache:** Active authorization rules (`Authorized`, `Vip`, `Blacklisted`) are held in a `FrozenDictionary<string, PlatePolicy>` read via `Volatile.Read` (including zero-allocation `ReadOnlySpan<char>` lookups) and swapped atomically via `Interlocked.Exchange`.
- **Embedded ONNX Runtime + Deterministic Synthetic Mode:** Supports pooled, pre-warmed `InferenceSession` pipelines (detector + CTC OCR) for local `.onnx` models, plus a zero-dependency synthetic plate renderer and deterministic ANPR engine that exercise the exact same preprocessing, NMS, consensus, decision, and persistence pipeline out of the box.
- **Durable Offline-First Persistence (`SQLite WAL`):** Commits `gate_passages` and `outbox_events` inside a single SQLite `WAL` transaction (`synchronous=NORMAL`, `busy_timeout=3000`). `OutboxSyncWorker` drains events asynchronously with deterministic `Idempotency-Key`, exponential backoff with jitter, dead-letter handling, and immediate drain on reconnect, while `EdgeRetentionWorker` periodically purges aged `Sent` events and runs `PRAGMA wal_checkpoint(TRUNCATE)`.
- **Observability & Bulk Policy Operations:** Exposes `System.Diagnostics.Metrics` + Prometheus `/metrics`, `ActivitySource` distributed tracing (optional OTLP export via `OTEL_EXPORTER_OTLP_ENDPOINT`), pre-provisioned Grafana dashboards, and transactional `POST /api/policies/bulk` updates.
- **Optional `ParkMesh` Integration:** Operates fully standalone by default and can forward `VehicleAdmitted` outbox events to `POST /api/parking/allocations` on `ParkMesh` via configuration.

---

## Solution Layout

```text
GateSight.sln
├── src/
│   ├── GateSight.Domain/        # Zero-dependency domain core (plates, consensus, anti-passback, decisions)
│   ├── GateSight.Application/   # Ports, BoundedChannel ingestion, processing pipeline, outbox sync
│   ├── GateSight.Inference/     # ArrayPool preprocessor, Span NMS, CTC decoder, ONNX & synthetic engines
│   ├── GateSight.Storage/       # Lock-free FrozenPolicyCache & SQLite WAL transactional store
│   └── GateSight.Edge.Api/      # Edge host, Minimal APIs (RFC 9457), SSE hub, OpenTelemetry & ParkMesh adapter
├── web/                         # Zero-build visual simulator (HTML5 Canvas + SSE telemetry)
├── models/                      # Plug-and-play local ONNX models directory
└── tests/
    ├── GateSight.UnitTests/         # 140 tests: unit/component, real ONNX Runtime, Black-Box (EP/BVA/DT/State), White-Box
    ├── GateSight.IntegrationTests/  # 40 tests: integration, system, acceptance (UAT), smoke, contract, chaos, NFR, regression
    ├── GateSight.Benchmarks/        # BenchmarkDotNet latency and allocation suite
    └── k6/                          # k6 smoke, load, 40-VU spike, and offline-WAL chaos scripts
```

---

## Verified Hot-Path & Stage Benchmarks

Measured with **BenchmarkDotNet v0.14.0** (`[MemoryDiagnoser]`) on **.NET 10.0.11 (X64 RyuJIT AVX2)** with **10,000 policies** loaded in `FrozenPolicyCache`. Full report in [docs/BENCHMARKS-PHASE1.md](docs/BENCHMARKS-PHASE1.md).

| Benchmark | Mean | Allocated |
| :--- | ---: | ---: |
| `Normalizer: Invalid noise` | 8.29 ns | 0 B |
| `Normalizer: Invalid short` | 3.15 ns | 0 B |
| `Normalizer: Valid Mercosul + OCR correction` | 23.48 ns | 40 B |
| `Normalizer: Span TryNormalize` | 12.47 ns | 0 B |
| `L1 FrozenPolicyCache lookup (10k policies, string hit)` | 4.65 ns | 0 B |
| `L1 FrozenPolicyCache lookup (10k policies, Span hit)` | 11.46 ns | 0 B |
| `Hot Path: Span Normalize + L1 Policy Lookup (10k policies)` | 22.05 ns | 0 B |
| `GateDecisionEngine: Evaluate authorized plate` | 123.75 ns | 128 B |
| `Consensus: 3-frame weighted quorum cycle` | 320.20 ns | 384 B |
| `Preprocess: 320x180 RGB24 -> 320x320 NCHW (ArrayPool)` | 137.22 µs | 0 B |
| `Postprocess: Span NonMaxSuppression in-place (10 boxes)` | 53.92 ns | 0 B |
| `OCR Postprocess: CtcGreedyDecoder (24x37 logits)` | 1.35 µs | 40 B |
| `Storage: SQLite WAL atomic passage + outbox commit` | 120.94 µs | 9,179 B |

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.x`)

### Build & Test

```bash
dotnet build GateSight.sln
dotnet test GateSight.sln
```

Run targeted ISTQB test slices via xUnit traits (see [docs/TESTING-STRATEGY-AND-MATRIX.md](docs/TESTING-STRATEGY-AND-MATRIX.md)):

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

### Run k6 Load, Stress & Offline-Chaos Tests

With `GateSight.Edge.Api` running on `http://localhost:5250` (see [tests/k6/README.md](tests/k6/README.md)):

```bash
k6 run tests/k6/smoke.js
k6 run tests/k6/load.js
k6 run tests/k6/stress-and-spike.js
k6 run tests/k6/offline-chaos.js
```

### Run Edge API & Visual Console

```bash
dotnet run --project src/GateSight.Edge.Api/GateSight.Edge.Api.csproj
```

Once running on `http://localhost:5250`:

- **Visual Simulator Console:** `http://localhost:5250/`
- **Live SSE Stream:** `GET /api/gate/stream`
- **Prometheus Metrics:** `GET /metrics`
- **OpenAPI Document:** `GET /openapi/v1.json`
- **Readiness Probe:** `GET /health/ready`

### Run with Docker Compose

```bash
docker compose up --build
```

Optional profiles:

```bash
docker compose --profile observability up --build   # Edge API (:5250) + Prometheus (:9090) + Grafana (:3000)
docker compose --profile loadtest up --build        # Edge API + k6 load suite
```

### Run Benchmarks

```bash
dotnet run --project tests/GateSight.Benchmarks/GateSight.Benchmarks.csproj -c Release -- --filter * --job short
```

---

## Roadmap Status

| Phase | Scope | Status |
| :--- | :--- | :---: |
| **Phase 1** | Solution foundation, `MercosulPlateNormalizer`, `MultiFrameConsensusAggregator`, `AntiPassbackGuard`, `FrozenPolicyCache`, `GateDecisionEngine`, unit tests, and BenchmarkDotNet baseline | Completed |
| **Phase 2** | `RgbToTensorPreprocessor` (`ArrayPool`), `NonMaxSuppression` (`Span`), `CtcGreedyDecoder`, `OnnxAnprEngine`, synthetic generator/engine, `SqliteEdgeStore` (WAL), `GateProcessingPipeline`, `OutboxSyncWorker`, and offline/restart/503 integration tests | Completed |
| **Phase 3** | Minimal APIs (RFC 9457), optional `X-Api-Key` filter, SSE event hub (`/api/gate/stream`), zero-build visual simulator (`web/`), `ParkMeshAllocationSyncTarget`, and OpenTelemetry/Prometheus (`/metrics`) | Completed |

---

## Documentation

| Document | Scope |
| :--- | :--- |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Edge topology, component boundaries, concurrency model, and non-goals. |
| [docs/DOMAIN-AND-PIPELINE.md](docs/DOMAIN-AND-PIPELINE.md) | Mercosul/Legacy rules, positional OCR correction table, consensus algorithm, anti-passback, and sub-50ms stage budget. |
| [docs/STORAGE-AND-OFFLINE-SYNC.md](docs/STORAGE-AND-OFFLINE-SYNC.md) | SQLite WAL pragmas and schema, atomic L1 cache swap, outbox retry policy, and failure matrix. |
| [docs/API-CONTRACTS-AND-INTEGRATION.md](docs/API-CONTRACTS-AND-INTEGRATION.md) | REST contracts, SSE event catalog, `ParkMesh` adapter mapping, and visual console spec. |
| [docs/ADRS.md](docs/ADRS.md) | Architectural Decision Records (`ADR-001` to `ADR-010`). |
| [docs/ROADMAP-AND-TESTING.md](docs/ROADMAP-AND-TESTING.md) | 3-phase execution plan, test strategy, and OpenTelemetry metrics catalog. |
| [docs/TESTING-STRATEGY-AND-MATRIX.md](docs/TESTING-STRATEGY-AND-MATRIX.md) | Full ISTQB test pyramid, trait filters, traceability matrix, and code coverage baseline. |
| [docs/BENCHMARKS-PHASE1.md](docs/BENCHMARKS-PHASE1.md) | Measured BenchmarkDotNet latency and allocation report. |
