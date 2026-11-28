# GateSight — Testing Strategy & ISTQB Traceability Matrix

GateSight structures its automated test suite along three orthogonal ISTQB xUnit traits (`TestLevel`, `TestType`, and `TestTechnique`) plus a dedicated **k6** performance, stress, and offline-chaos suite in `tests/k6/`.

---

## 1. Execution Summary (Verified Baseline)

- **Total automated .NET tests:** **177 / 177 passing** (`0` skipped, `0` failed)
  - `GateSight.UnitTests`: **139** tests
  - `GateSight.IntegrationTests`: **38** tests
- **Code coverage (`coverlet.collector`, XPlat Cobertura):**
  - `GateSight.Storage`: **98.0% line / 91.2% branch**
  - `GateSight.Domain`: **94.0% line / 92.6% branch**
  - `GateSight.Application`: **92.2% line / 71.4% branch**
  - `GateSight.Inference`: **91.5% line / 72.8% branch** *(includes live `Microsoft.ML.OnnxRuntime` inference with dynamically generated ONNX models)*
  - `GateSight.Edge.Api`: **80.9% line / 54.5% branch**

---

## 2. ISTQB Test Levels (`TestLevel`)

| Level | Filter Command | Count | Suites & Scope |
| :--- | :--- | ---: | :--- |
| **Component / Unit** | `dotnet test --filter "TestLevel=Unit"` | 134 | `MercosulPlateNormalizerTests`, `MultiFrameConsensusAggregatorTests`, `AntiPassbackGuardTests`, `FrozenPolicyCacheTests`, `GateDecisionEngineTests`, `InferenceComponentsTests`, `SyncRetryPolicyAndChannelTests`, `BlackBoxDesignTechniqueTests`, `WhiteBoxBranchAndPathTests`, `ApplicationAndDomainEdgeTests`, `EdgeApiServices` |
| **Integration** | `dotnet test --filter "TestLevel=Integration"` | 23 | `OnnxRuntimeInferenceTests` (real `OnnxSessionPool` + `OnnxAnprEngine` + `OnnxWarmupHostedService`), `EdgePipelineAndOfflineSyncTests` (SQLite WAL + restart + HTTP 503), `EdgeApiAndParkMeshTests` (including `POST /api/policies/bulk`), `ConfirmationRegressionMaintenanceTests`, `SmokeContractAndApiEdgeTests`, `FrameConsumerWorker` graceful shutdown |
| **System** | `dotnet test --filter "TestLevel=System"` | 11 | `SystemEndToEndTests`, `NonFunctionalQualityTests`, `ChaosResilienceTests`, `SMOKE01` |
| **Acceptance (UAT)** | `dotnet test --filter "TestLevel=Acceptance"` | 5 | `AcceptanceScenarioTests` (`UAT01`–`UAT05`) |

---

## 3. ISTQB Test Types (`TestType`)

| Type | Filter Command | Count | What Is Verified |
| :--- | :--- | ---: | :--- |
| **Functional** | `dotnet test --filter "TestType=Functional"` | 156 | Mercosul/Legacy normalization, OCR positional correction, multi-frame consensus, anti-passback, L1 policies (single & bulk), real ONNX Runtime & synthetic inference, WAL outbox persistence, Minimal APIs, SSE, `PipelineMetrics`, `GateSightTelemetry`, and `ParkMesh` error/retry handling. |
| **Non-Functional** | `dotnet test --filter "TestType=NonFunctional"` | 6 | **Performance SLA** (P95 `< 50 ms`), **Concurrency & Load** (zero 5xx / zero `SQLITE_BUSY`), **Memory / Backpressure** (1,000-frame channel flood), **Security** (RFC 9457 `401` + SQL injection hardening), **Observability** (OpenAPI + Prometheus), and **Chaos Resilience** (`CHAOS01`: network flapping under 4-lane concurrent traffic + L1 policy swaps with zero loss). |
| **Smoke** | `dotnet test --filter "TestType=Smoke"` | 1 | `SMOKE01`: liveness, readiness (`WAL`), core endpoints, Prometheus, OpenAPI, and zero-build `web/` static assets. |
| **Contract** | `dotnet test --filter "TestType=Contract"` | 2 | `CONTRACT01` (exact JSON schema of all 5 live SSE events), `CONTRACT02` (RFC 9457 `ProblemDetails` + `traceId` across all validation error branches). |
| **Confirmation** | `dotnet test --filter "TestType=Confirmation"` | 3 | `CONF01` (empty `FrozenPolicyCache` `ReadOnlySpan<char>` lookup), `CONF02` (deferred `IConfiguration` host override binding), `CONF03` (simulated outage never exhausts `max_attempts`). |
| **Regression** | `dotnet test --filter "TestType=Regression"` | 2 | `REG01` (position-4 Mercosul vs Legacy immutability), `REG02` (SQLite atomic transaction rollback on `idempotency_key` collision). |
| **Maintenance** | `dotnet test --filter "TestType=Maintenance"` | 3 | `MAINT01` (idempotent repeated schema initialization), `MAINT02` (dead-letter replay recovery via `/api/sync/dead-letter/replay`), `MAINT03` (WAL retention purging old `Sent` rows + `PRAGMA wal_checkpoint(TRUNCATE)`). |

---

## 4. Test Design Techniques (`TestTechnique`)

| Technique | Filter Command | Count | Applied Methods |
| :--- | :--- | ---: | :--- |
| **Black-Box** | `dotnet test --filter "TestTechnique=BlackBox"` | 134 | **Equivalence Partitioning**, **Boundary Value Analysis**, **Decision Table** (9-row matrix), **State Transition**, plus System/UAT/Smoke/Contract/Non-Functional/Chaos HTTP suites. |
| **White-Box** | `dotnet test --filter "TestTechnique=WhiteBox"` | 39 | Real ONNX Runtime session pooling/warmup/NMS/CTC branches, `PipelineMetrics` ring-buffer wrap-around, `GateSightTelemetry` spans, `OutboxSyncService` exception/dead-letter branches, `SseEventStreamHub` backpressure, `ParkMesh` timeout/429/408/invalid-JSON branches, `AntiPassbackGuard` 64-write auto-purge, `FrameConsumerWorker` graceful shutdown, WAL retention checkpoint, and SQLite transaction rollback paths. |

---

## 5. k6 Load, Stress, Spike & Offline-Chaos Suite (`tests/k6/`)

| Script | Scenario | Enforced Thresholds |
| :--- | :--- | :--- |
| [smoke.js](../tests/k6/smoke.js) | 1 VU / 10s health + blurry/OCR vehicle simulation + `/metrics` | `http_req_failed == 0`, `edge P95 < 50ms` |
| [load.js](../tests/k6/load.js) | Ramping 5 → 15 VUs across 4 gates with mixed Mercosul plates | `http_req_failed < 1%`, `edge P95 < 50ms` |
| [stress-and-spike.js](../tests/k6/stress-and-spike.js) | 40-VU rush-hour spike + concurrent atomic L1 policy swaps | `http_req_failed < 1%`, zero 5xx, `edge P95 < 50ms` |
| [offline-chaos.js](../tests/k6/offline-chaos.js) | Cuts network (`SQLite WAL`), sustains traffic, reconnects & verifies `pending == 0` | `http_req_failed == 0`, `edge P95 < 50ms` |

---

## 6. Collecting Code Coverage Locally

```bash
dotnet test GateSight.sln --collect:"XPlat Code Coverage" --results-directory TestResults
```
