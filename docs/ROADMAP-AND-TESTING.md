# GateSight — Implementation Roadmap, Packages & Observability

Three-phase incremental delivery plan and OpenTelemetry metrics catalog. All three phases are completed and verified.

---

## 1. NuGet Dependency Matrix

| Project | Packages | Justification |
| :--- | :--- | :--- |
| `GateSight.Domain` | *(none)* | Pure zero-dependency domain model. |
| `GateSight.Application` | `Microsoft.Extensions.Logging.Abstractions`, `Microsoft.Extensions.Options` | Lightweight logging and options abstractions. |
| `GateSight.Inference` | `Microsoft.ML.OnnxRuntime`, `Microsoft.Extensions.Hosting.Abstractions` | Embedded ONNX inference and warm-up hosted service (PNG encoding uses built-in .NET `ZLibStream` with zero third-party image dependencies). |
| `GateSight.Storage` | `Microsoft.Data.Sqlite`, `SQLitePCLRaw.lib.e_sqlite3` | Native SQLite WAL driver without ORM overhead. |
| `GateSight.Edge.Api` | `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.Prometheus.AspNetCore`, `Microsoft.AspNetCore.OpenApi` | Prometheus scraping, OpenAPI 3.x, and Minimal APIs. |
| `GateSight.UnitTests` | `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `Microsoft.Extensions.TimeProvider.Testing`, `coverlet.collector` | Deterministic unit, ONNX Runtime, Black-Box, and White-Box tests with Cobertura coverage. |
| `GateSight.IntegrationTests` | `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.Extensions.TimeProvider.Testing`, `coverlet.collector` | Integration, System, Acceptance (UAT), Smoke, Contract, Chaos, Non-Functional, and Regression suites. |
| `GateSight.Benchmarks` | `BenchmarkDotNet` | Microbenchmark latency and managed allocation profiling (`[MemoryDiagnoser]`). |

---

## 2. Delivery Checklist

### Phase 1 — Foundation, Low-GC Domain, Consensus & Benchmarks
- [x] Initialize Git, `.gitignore`, `Directory.Build.props` (`net10.0`, C# 14, `Nullable=enable`, `TreatWarningsAsErrors=true`), and `GateSight.sln`.
- [x] Scaffold all 8 projects respecting strict layer dependency boundaries.
- [x] Implement `MercosulPlateNormalizer` (`ReadOnlySpan<char>` + `stackalloc`, Mercosul + Legacy + positional OCR table + confidence penalty).
- [x] Implement `MultiFrameConsensusAggregator` (sliding window with `TimeProvider`, confidence-weighted voting, tie protection, fast-track).
- [x] Implement `AntiPassbackGuard` (per `(GateId, Plate)` cooldown with `TimeProvider` and expiration purge).
- [x] Implement `FrozenPolicyCache` (`FrozenDictionary` + `Volatile.Read` / `Interlocked.Exchange`) and `GateDecisionEngine`.
- [x] Write comprehensive unit tests and `GateSight.Benchmarks` baseline ([BENCHMARKS-PHASE1.md](BENCHMARKS-PHASE1.md)).

### Phase 2 — Embedded ONNX Runtime & SQLite WAL Offline-First
- [x] Implement `RgbToTensorPreprocessor` (`ArrayPool<float>`, `Span<byte>`, precomputed `stackalloc` X-offsets, guaranteed return in `Dispose`/`finally`).
- [x] Implement in-place `NonMaxSuppression` (`Span<Detection>`) and `CtcGreedyDecoder`.
- [x] Implement `OnnxSessionPool`, `OnnxAnprEngine`, `OnnxWarmupHostedService`, `SyntheticPlateFrameGenerator`, `Rgb24PngEncoder`, and `DeterministicAnprEngine`.
- [x] Implement `SqliteEdgeStore` (`PRAGMA journal_mode=WAL`, dedicated serialized writer connection, automatic schema creation, atomic single-transaction `passage + outbox`).
- [x] Implement `GateProcessingPipeline`, `FrameIngestionChannel` (`BoundedChannel(DropOldest)`), `FrameConsumerWorker`, and per-stage `Stopwatch.GetTimestamp()` timings.
- [x] Implement `OutboxSyncService`, `OutboxSyncWorker`, `NetworkFaultToggle`, and `SyncRetryPolicy` (exponential backoff + jitter, `DeadLetter`, immediate reconnect drain).
- [x] Verify end-to-end WAL persistence, offline outages, process restart recovery, and HTTP 503 idempotent retries in integration tests.

### Phase 3 — Edge API, Visual Simulator (`web/`), Observability, ISTQB Matrix & Operations
- [x] Implement Minimal APIs (`/api/gate/*`, `/api/policies/*`, `/api/sync/*`, `/health/live`, `/health/ready`, `/openapi/v1.json`) with RFC 9457 `ProblemDetails` and optional `X-Api-Key`.
- [x] Implement `SseEventStreamHub` (`/api/gate/stream`) with real-time events and per-client `DropOldest` backpressure.
- [x] Implement `LocalSinkTarget` and `ParkMeshAllocationSyncTarget` with full HTTP failure/retry test coverage.
- [x] Instrument `GateSight.Metrics` via `System.Diagnostics.Metrics` + OpenTelemetry Prometheus `/metrics`.
- [x] Build zero-build visual console in `web/` (HTML5 Canvas 2D + SSE).
- [x] Implement complete ISTQB test matrix (169 automated tests + Cobertura coverage), `tests/k6/` load/spike/chaos scripts, GitHub Actions CI, and Docker packaging ([TESTING-STRATEGY-AND-MATRIX.md](TESTING-STRATEGY-AND-MATRIX.md)).

---

## 3. OpenTelemetry Metrics Catalog (`GateSight.Metrics`)

| Metric | Type | Labels | Description |
| :--- | :---: | :--- | :--- |
| `gatesight.pipeline.stage_duration_ms` | Histogram | `stage` (`preprocess`, `detect`, `ocr`, `decision`, `sqlite_commit`) | Isolated P50/P95/P99 latency per pipeline stage. |
| `gatesight.pipeline.total_duration_ms` | Histogram | `provider` (`onnx`, `synthetic`), `decision` | End-to-end edge latency (P95 target `< 50 ms`). |
| `gatesight.decisions.total` | Counter | `gate_id`, `outcome`, `offline_mode` | Decision counts by outcome and connectivity mode. |
| `gatesight.frames.dropped_total` | Counter | `reason` (`backpressure`, `low_confidence`, `invalid_plate`) | Frames discarded due to backpressure or quality filters. |
| `gatesight.ocr.corrections_total` | Counter | `format` (`mercosul`, `legacy`) | Readings recovered by positional OCR correction. |
| `gatesight.outbox.pending` | ObservableGauge | — | Pending outbox events currently queued in SQLite WAL. |
| `gatesight.outbox.sync_attempts_total` | Counter | `target`, `result` (`success`, `retry`, `dead_letter`) | Asynchronous outbox delivery outcomes. |
