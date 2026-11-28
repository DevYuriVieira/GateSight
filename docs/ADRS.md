# GateSight — Architectural Decision Records (ADRs)

Record of core engineering decisions in GateSight, including context, rejected alternatives, and operational trade-offs.

---

## ADR-001: Single-Node Edge Process Instead of Microservices

- **Status:** Accepted
- **Context:** An autonomous barrier controller operates under a sub-50ms P95 latency budget on local edge hardware exposed to intermittent WAN connectivity.
- **Decision:** Package GateSight as a single executable `.NET 10` process (`GateSight.Edge.Api`) with strict internal module boundaries (`Domain`, `Application`, `Inference`, `Storage`).
- **Rejected Alternatives:**
  - *Python vision microservice (FastAPI) + C# decision service over HTTP/gRPC:* Adds local network frame serialization overhead, doubles deployment surface, and erodes the sub-50ms budget.
  - *Local message broker (RabbitMQ/Kafka) at the barrier:* Excessive memory footprint and operational overhead for an embedded edge node.
- **Consequences:**
  - (+) Deterministic local latency, single-command deployment (`dotnet run` or single container), and zero external runtime dependencies.
  - (-) Horizontal scaling occurs per physical lane (one instance per gate/camera group) rather than a centralized GPU inference cluster, matching real edge barrier deployments.

---

## ADR-002: Disk-Backed SQLite in `WAL` Mode Instead of `:memory:`

- **Status:** Accepted
- **Context:** The gate must continue admitting authorized vehicles and recording audit passages during WAN outages without losing data on power cycles or process restarts.
- **Decision:** Persist policies, passages, and the sync outbox in a disk-backed SQLite database configured with `PRAGMA journal_mode = WAL`, `synchronous = NORMAL`, and `busy_timeout = 3000`.
- **Rejected Alternatives:**
  - *SQLite `:memory:` or volatile RAM queues:* Any power loss or host restart drops unsynchronized events permanently.
  - *Local PostgreSQL instance per barrier:* Unjustified operational and memory overhead for single-node edge deployments.
- **Consequences:**
  - (+) Survives restarts during extended offline windows while allowing concurrent reads (API/SSE/outbox polling) alongside writes.
  - (-) Requires short write transactions and serialized writer discipline to keep commits within a few milliseconds.

---

## ADR-003: Lock-Free `FrozenDictionary` with Atomic Snapshot Swap for L1 Policies

- **Status:** Accepted
- **Context:** Authorization policy lookups execute on every vehicle passage and must not block on locks or perform disk I/O in the critical path.
- **Decision:** Hold the active `PlatePolicy` dataset in an immutable `FrozenDictionary<string, PlatePolicy>` read via `Volatile.Read` (supporting zero-allocation `ReadOnlySpan<char>` lookups via `GetAlternateLookup`) and replaced atomically via `Interlocked.Exchange` after SQLite writes.
- **Rejected Alternatives:**
  - *Querying SQLite per frame:* Introduces avoidable disk I/O on the hot path.
  - *Mutable `ConcurrentDictionary`:* Slower lookup throughput than `FrozenDictionary` for heavily read-dominated workloads (~99.9% reads vs. ~0.1% writes).
- **Consequences:**
  - (+) Nanosecond-scale, lock-free, zero-allocation reads (`4.65 ns` string hit / `11.46 ns` span hit across 10,000 policies).
  - (-) Policy mutations rebuild the frozen dictionary off the hot path before swapping the reference.

---

## ADR-004: Multi-Frame Consensus with Positional Mercosul OCR Correction

- **Status:** Accepted
- **Context:** Single-frame OCR fails under motion blur, headlight glare, or oblique angles that confuse visually similar glyphs (`O↔0`, `B↔8`, `I↔1`, `S↔5`, `Z↔2`, `A↔4`, `G↔6`).
- **Decision:** Combine strict positional normalization for Brazilian `Mercosul (LLLNLNN)` and `Legacy (LLLNNNN)` formats over `ReadOnlySpan<char>` (preserving position 4 unaltered) with a sliding-window confidence-weighted aggregator (`450 ms`), strict tie protection, and a two-frame consecutive fast-track (`>= 0.97`).
- **Consequences:**
  - (+) Eliminates single-frame false negatives without compromising accuracy on ambiguous ties.
  - (-) Adds ~120–180 ms of temporal observation across consecutive camera frames while each individual frame stays well below 50 ms.

---

## ADR-005: Embedded ONNX Runtime with Deterministic Synthetic Fallback

- **Status:** Accepted
- **Context:** Computer-vision repositories that require large binary model weights or GPUs frequently break in CI pipelines and developer workstations.
- **Decision:** Support embedded `Microsoft.ML.OnnxRuntime` inference (pooled `InferenceSession` instances, mandatory startup warm-up, pluggable `.onnx` files in `models/`) while shipping a deterministic synthetic plate renderer and ANPR engine that runs automatically when local `.onnx` files are absent.
- **Consequences:**
  - (+) Anyone can clone the repository and execute `dotnet test` and `dotnet run` immediately without external model downloads.
  - (+) The preprocessing (`ArrayPool<float>`), NMS (`Span<Detection>`), CTC decoding, consensus, decision, and SQLite WAL pipeline remain identical across both modes, and real ONNX Runtime execution is verified in CI via dynamically built minimal ONNX graphs.

---

## ADR-006: Low-GC Hot Path Verified Empirically with BenchmarkDotNet

- **Status:** Accepted
- **Context:** Latency and allocation claims without empirical measurements lack engineering credibility.
- **Decision:** Use `Span<T>`, `stackalloc`, `ArrayPool<T>`, in-place NMS, and `Stopwatch.GetTimestamp()` on the hot path, backed by `GateSight.Benchmarks` (`BenchmarkDotNet` with `[MemoryDiagnoser]`) and allocation assertions (`GC.GetAllocatedBytesForCurrentThread()`) in unit tests.
- **Consequences:**
  - (+) Verifiable latency and memory baselines (`0 B` allocated on invalid plates, span normalization, L1 lookups, NMS, and blank CTC sequences).
  - (-) Hot-path code requires strict buffer lifecycle discipline (guaranteed pool return in `finally`/`Dispose`, avoiding LINQ/closures inside frame loops).

---

## ADR-007: Optional Decoupled `ParkMesh` Integration via Outbox Adapter

- **Status:** Accepted
- **Context:** GateSight (edge ANPR barrier) and ParkMesh (core parking routing engine) complement each other operationally but must remain independently deployable repositories.
- **Decision:** Abstract downstream delivery behind `ISyncTarget` in `OutboxSyncService`, providing `LocalSinkTarget` (standalone default) and `ParkMeshAllocationSyncTarget` (enabled via configuration to forward `VehicleAdmitted` events to `POST /api/parking/allocations` with deterministic `Idempotency-Key` and `vehicleSessionId`).
- **Consequences:**
  - (+) Zero build-time or deployment coupling between repositories.
  - (+) End-to-end idempotent retries prevent duplicate bay allocations across transient network failures.

---

## ADR-008: Dedicated Serialized SQLite WAL Writer and Bounded `DropOldest` Frame Consumer

- **Status:** Accepted
- **Context:** Opening a pooled connection and re-executing `PRAGMA journal_mode = WAL` on every passage commit added unnecessary lock/header overhead under load; simultaneously, high-FPS camera bursts require bounded memory without processing stale frames.
- **Decision:** Maintain a single persistent writer connection inside `SqliteEdgeStore` guarded by `SemaphoreSlim(1, 1)` (executing `PRAGMA journal_mode = WAL` once during schema initialization while concurrent readers open lightweight WAL read connections), and pair it with `FrameConsumerWorker` reading from `BoundedChannel<FrameEnvelope>(Capacity = 16, FullMode = DropOldest)`.
- **Consequences:**
  - (+) Eliminates per-write WAL header re-verification overhead and keeps end-to-end P95 well below the 50 ms budget under concurrent load.
  - (+) Bounds in-flight frame memory under camera floods, automatically releasing pooled RGB buffers and incrementing `gatesight.frames.dropped_total{reason="backpressure"}`.

---

## ADR-009: Configurable Fail-Open vs. Strict Audit-First Actuation and Zero-LOH Frame Ingestion

- **Status:** Accepted
- **Context:** Edge access lanes operate across two distinct risk profiles: commercial parking/residential gates prioritize uninterrupted traffic flow if flash storage degrades (*fail-open* physical priority), whereas high-security/bonded facilities forbid barrier actuation unless the audit record is durably persisted (*fail-closed* audit priority). Additionally, decoding `320×180` RGB24 frames (`172,800 B > 85,000 B` LOH threshold) via `Convert.FromBase64String` would allocate on the .NET Large Object Heap under sustained HTTP ingestion.
- **Decision:**
  1. Make actuation ordering explicit via `Gate:RequireAuditBeforeOpen` (`false` by default for fail-open physical priority; `true` to require durable SQLite WAL `gate_passages + outbox_events` commit before pulsing `IBarrierActuator`).
  2. Decode incoming base64 frames directly into `ArrayPool<byte>.Shared` buffers via `Convert.TryFromBase64Chars` (`FrameEnvelope.IsPooledBuffer = true`), deterministically returning buffers on synchronous completion, async `DropOldest` eviction, or `FrameConsumerWorker` completion.
  3. Serialize L2 SQLite policy writes with L1 `FrozenPolicyCache` swaps through `PolicySyncGate` while keeping hot-path L1 reads 100% lock-free, and provide `Security:ProtectReadEndpoints` for Zero-Trust/LGPD deployments.
- **Consequences:**
  - (+) Eliminates LOH allocations on raw frame ingestion and synthetic bursts, guarantees strict L2↔L1 policy linearizability, and supports both commercial fail-open and high-security audit-first deployments via configuration.

---

## ADR-010: Header-Only Fetch SSE, Granular Request/Rate Limits, and Single-Process DB Lock + Lease Claim

- **Status:** Accepted
- **Context:** Browser `EventSource` cannot send custom authentication headers (previously forcing `?api_key=` in query strings), unrestricted HTTP bodies risk Kestrel/JSON parser amplification prior to domain checks, and SQLite WAL requires single-process ownership plus non-overlapping outbox batch claims.
- **Decision:**
  1. Replace browser `EventSource` with a `fetch` + `ReadableStream` SSE client (`web/app.js`) that passes `X-Api-Key` exclusively via HTTP headers, and remove all query-string secret parsing from `ReadApiKeyEndpointFilter`.
  2. Enforce granular per-route `MaxRequestBodySize` caps (`512 KB` default JSON, `2 MB` bulk policy sync, `16 MB` raw frame ingestion -> RFC 9457 `413 Payload Too Large`) and a `TokenBucketRateLimiter` (`429 Too Many Requests` + `Retry-After`) while exempting `/health/*` and `/metrics`.
  3. Acquire an exclusive OS file lock (`<db>.lock` with `FileShare.None`) during `SqliteEdgeStore.InitializeAsync` to prevent accidental multi-process split-brain, and claim due `outbox_events` atomically via `next_attempt_utc` lease updates inside a WAL transaction.
- **Consequences:**
  - (+) Zero credentials in URLs/logs, deterministic ingress protection at the edge host without mandatory external proxy dependencies, OS-enforced single-node SQLite safety, and lease-protected outbox polling.
