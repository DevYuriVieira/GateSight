# GateSight — System Architecture

## 1. Core Principle: Single-Node Edge, Offline-First

Unlike a central parking router that maintains global bay state across distributed brokers, **GateSight executes physically at the barrier (Edge Node)**.

This topology enforces three non-negotiable invariants:
1. **Zero network dependency on the critical path:** Barrier admission decisions never perform synchronous HTTP/RPC calls to external services.
2. **Deterministic sub-50ms hot path:** Preprocessing, inference, plate normalization, multi-frame consensus, L1 policy lookup, and local persistence execute in-process with strict allocation discipline.
3. **Power-loss resilient local durability:** Passages and downstream sync events are committed atomically to disk via **SQLite `WAL`**, never kept exclusively in volatile memory.

---

## 2. Component Architecture

```mermaid
flowchart TD
    subgraph Input ["Frame Ingestion"]
        HttpSync["POST /api/gate/frames & /simulate/*"]
        HttpAsync["POST /api/gate/frames/async (202 Accepted)"]
        SynthGen["SyntheticPlateFrameGenerator (Test / Demo / CI)"]
    end

    subgraph EdgeHost ["GateSight.Edge.Api (.NET 10 Single Process)"]
        Channel["FrameIngestionChannel (BoundedChannel DropOldest)"]
        Consumer["FrameConsumerWorker (BackgroundService)"]

        subgraph HotPath ["Sub-50ms Low-GC Hot Path"]
            Pre["RgbToTensorPreprocessor (ArrayPool / Span)"]
            Inf["OnnxAnprEngine / DeterministicAnprEngine"]
            Norm["MercosulPlateNormalizer (ReadOnlySpan)"]
            Cons["MultiFrameConsensusAggregator (450ms Window)"]
            Dec["GateDecisionEngine (L1 FrozenDictionary + Anti-Passback)"]
        end

        subgraph SideEffects ["Decoupled Side Effects"]
            Barrier["IBarrierActuator (Simulated / Hardware)"]
            Sse["SseEventStreamHub (/api/gate/stream)"]
            Sqlite["SqliteEdgeStore (WAL: gate_passages + outbox_events + plate_policies)"]
            Metrics["PipelineMetrics (OpenTelemetry /metrics)"]
        end

        SyncWorker["OutboxSyncWorker (Exponential Backoff + Jitter)"]
    end

    subgraph Downstream ["Downstream Targets (Decoupled)"]
        LocalSink["LocalSinkTarget (Standalone Default)"]
        ParkMesh["ParkMeshAllocationSyncTarget (POST /api/parking/allocations)"]
    end

    HttpAsync --> Channel --> Consumer --> Pre
    HttpSync --> Pre
    SynthGen --> Pre

    Pre --> Inf --> Norm --> Cons --> Dec

    Dec --> Barrier
    Dec --> Sse
    Dec --> Sqlite
    Dec --> Metrics

    Sqlite --> SyncWorker
    SyncWorker --> LocalSink
    SyncWorker -. "Optional Adapter" .-> ParkMesh
```

---

## 3. Solution Structure (`GateSight.sln`)

```text
GateSight/
├── Directory.Build.props                    # net10.0, C# 14, Nullable=enable, TreatWarningsAsErrors=true
├── GateSight.sln
├── Dockerfile                               # Multi-stage .NET 10 container with /app/data and /app/models
├── docker-compose.yml                       # Edge node + optional Prometheus and k6 profiles
├── .github/workflows/ci.yml                 # Automated build, ISTQB test slices, and coverage upload
├── src/
│   ├── GateSight.Domain/                    # Pure domain core (zero NuGet dependencies)
│   │   ├── Plates/                          # LicensePlate, PlateFormat, MercosulPlateNormalizer
│   │   ├── Consensus/                       # BoundingBox, FrameObservation, ConsensusResult, MultiFrameConsensusAggregator
│   │   ├── Policies/                        # PlatePolicy, AccessRule, VehicleType, GateMode, IPolicyLookup, AntiPassbackGuard
│   │   ├── Decisions/                       # GateDecision, DecisionOutcome, DecisionReason, BarrierState, GateDecisionEngine
│   │   └── Events/                          # StageTimings, OutboxMessage, VehicleAdmittedEvent, VehicleDeniedEvent
│   │
│   ├── GateSight.Application/               # Ports, pipelines, metrics, and sync orchestration
│   │   ├── Abstractions/                    # IAnprEngine, IPolicyCache, IEdgeStorage, IBarrierActuator, ISyncTarget
│   │   ├── Pipeline/                        # FrameIngestionChannel, GateProcessingPipeline, PipelineMetrics
│   │   └── Sync/                            # NetworkFaultToggle, SyncRetryPolicy, OutboxSyncService
│   │
│   ├── GateSight.Inference/                 # Embedded ONNX Runtime, Low-GC buffers, and synthetic engine
│   │   ├── Preprocessing/                   # RgbToTensorPreprocessor (ArrayPool<float>, stackalloc X-offsets)
│   │   ├── Onnx/                            # OnnxInferenceOptions, OnnxSessionPool, OnnxAnprEngine, OnnxWarmupHostedService
│   │   ├── Postprocessing/                  # NonMaxSuppression (in-place Span<Detection>), CtcGreedyDecoder
│   │   └── Synthetic/                       # SyntheticPlateFrameGenerator, Rgb24PngEncoder, DeterministicAnprEngine
│   │
│   ├── GateSight.Storage/                   # Offline-first disk persistence and L1 cache
│   │   ├── Sqlite/                          # SqliteStorageOptions, SqliteConnectionFactory, SchemaInitializer, SqliteEdgeStore
│   │   └── Cache/                           # FrozenPolicyCache (Volatile.Read / Interlocked.Exchange)
│   │
│   └── GateSight.Edge.Api/                  # Executable .NET 10 host
│       ├── Endpoints/                       # GateEndpoints, PolicyEndpoints, SyncEndpoints, HealthEndpoints, ApiKeyEndpointFilter
│       ├── Services/                        # EdgeBootstrapHostedService, GateOrchestratorService, SimulatedBarrierActuator
│       ├── Streaming/                       # SseEventStreamHub (/api/gate/stream)
│       ├── Workers/                         # FrameConsumerWorker, OutboxSyncWorker
│       ├── Integrations/                    # LocalSinkTarget, ParkMeshAllocationSyncTarget
│       └── Program.cs                       # Deferred IConfiguration DI, OpenTelemetry, OpenAPI, Static Files
│
├── tests/
│   ├── GateSight.UnitTests/                 # Unit, real ONNX Runtime, Black-Box, and White-Box suites
│   ├── GateSight.IntegrationTests/          # Integration, System, Acceptance (UAT), Smoke, Contract, Chaos, NFR, Regression
│   ├── GateSight.Benchmarks/                # BenchmarkDotNet latency and allocation suite
│   └── k6/                                  # Smoke, load, 40-VU spike, and offline-WAL chaos scripts
│
├── web/                                     # Zero-build HTML5 Canvas + SSE visual console
├── models/                                  # Plug-and-play local ONNX models directory
├── deploy/                                  # Prometheus scrape configuration
└── docs/                                    # Architecture, domain, storage, API, ADRs, benchmarks, and test matrix
```

### Strict Dependency Boundaries

```mermaid
flowchart BT
    Domain["GateSight.Domain"]
    App["GateSight.Application"]
    Inf["GateSight.Inference"]
    Stor["GateSight.Storage"]
    Api["GateSight.Edge.Api"]

    App --> Domain
    Inf --> App
    Inf --> Domain
    Stor --> App
    Stor --> Domain
    Api --> App
    Api --> Inf
    Api --> Stor
```

- `GateSight.Domain` references zero external NuGet packages.
- `GateSight.Application` owns all port interfaces and orchestration without referencing SQLite or ONNX Runtime.
- `GateSight.Inference` and `GateSight.Storage` never reference each other; composition happens solely in `GateSight.Edge.Api`.

---

## 4. Concurrency & Backpressure Model

| Component | Mechanism | Rationale |
| :--- | :--- | :--- |
| **Async Frame Ingestion** | `BoundedChannel<FrameEnvelope>` (`Capacity = 16`, `DropOldest`) + `FrameConsumerWorker` | Under camera bursts, processing stale frames is worse than dropping them; pooled buffers are released on drop and counted via `gatesight.frames.dropped_total`. |
| **ONNX Inference** | Fixed `OnnxSessionPool` (`SemaphoreSlim` + `ConcurrentQueue<InferenceSession>`) | Avoids per-request session allocation and keeps ONNX arena memory stable after startup warm-up. |
| **Tensor Buffers** | `ArrayPool<float>.Shared` via `RentedTensorBuffer : IDisposable` | Eliminates LOH (>85 KB) allocations and keeps Gen2 GC pressure near zero. |
| **L1 Policy Cache** | `FrozenDictionary<string, PlatePolicy>` + `Volatile.Read` / `Interlocked.Exchange` | Lock-free nanosecond lookups on the hot path; writes build an immutable replacement off the hot path. |
| **Consensus & Anti-Passback** | State partitioned by `GateId` with `System.Threading.Lock` | Minimal contention across lanes while guaranteeing thread safety under concurrent API traffic. |
| **SQLite WAL** | Dedicated serialized writer connection (`SemaphoreSlim(1, 1)`) + concurrent WAL readers | Eliminates per-commit WAL pragma overhead and prevents `SQLITE_BUSY` under concurrent reads/writes. |

---

## 5. Explicit Non-Goals (Anti-Overengineering Guardrails)

- **No microservices:** Everything runs in `GateSight.Edge.Api`.
- **No Redis, RabbitMQ, or PostgreSQL at the edge:** Uses local `FrozenDictionary` + disk-backed `SQLite WAL`.
- **No heavyweight IdP/OAuth stack:** Optional fixed-time `X-Api-Key` header filter protects admin/sync routes when configured.
- **No frontend build toolchain:** `web/` is pure ES modules + HTML5 Canvas served directly by Kestrel.
- **No multi-gigabyte model weights committed to Git:** Ships deterministic synthetic inference out of the box and accepts plug-and-play `.onnx` weights in `models/`.
