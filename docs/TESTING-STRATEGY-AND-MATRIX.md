# GateSight — Testing Strategy & ISTQB Traceability Matrix

GateSight structures its automated test suite along three orthogonal ISTQB xUnit traits (`TestLevel`, `TestType`, and `TestTechnique`) so every test level, quality attribute, and design technique is independently executable in CI and local development.

---

## 1. Execution Summary (Verified Baseline)

- **Total automated tests:** **155 / 155 passing** (`0` skipped, `0` failed)
  - `GateSight.UnitTests`: **128** tests
  - `GateSight.IntegrationTests`: **27** tests
- **Code coverage (`coverlet.collector`, XPlat Cobertura):**
  - `GateSight.Storage`: **98.0% line / 92.3% branch**
  - `GateSight.Domain`: **92.6% line / 92.2% branch**
  - `GateSight.Application`: **92.2% line / 71.4% branch**
  - `GateSight.Edge.Api`: **74.0% line / 48.7% branch**
  - `GateSight.Inference`: **60.9% line / 52.9% branch** *(excludes live external `.onnx` weight invocation)*

---

## 2. ISTQB Test Levels (`TestLevel`)

| Level | Filter Command | Count | Suites & Scope |
| :--- | :--- | ---: | :--- |
| **Component / Unit** | `dotnet test --filter "TestLevel=Unit"` | 128 | `MercosulPlateNormalizerTests`, `MultiFrameConsensusAggregatorTests`, `AntiPassbackGuardTests`, `FrozenPolicyCacheTests`, `GateDecisionEngineTests`, `InferenceComponentsTests`, `SyncRetryPolicyAndChannelTests`, `BlackBoxDesignTechniqueTests`, `WhiteBoxBranchAndPathTests` |
| **Integration** | `dotnet test --filter "TestLevel=Integration"` | 14 | `EdgePipelineAndOfflineSyncTests` (pipeline + SQLite WAL + crash restart + HTTP 503 backoff), `EdgeApiAndParkMeshTests` (HTTP + SSE + API key + `ParkMeshAllocationSyncTarget`), `ConfirmationRegressionMaintenanceTests` |
| **System** | `dotnet test --filter "TestLevel=System"` | 8 | `SystemEndToEndTests` (raw RGB24 ingest, mixed traffic bursts, background `OutboxSyncWorker` drain, live `ParkMesh` wiring) & `NonFunctionalQualityTests` |
| **Acceptance (UAT)** | `dotnet test --filter "TestLevel=Acceptance"` | 5 | `AcceptanceScenarioTests` (`UAT01`–`UAT05` mapping directly to offline autonomy, blur/OCR resilience, blacklist override, anti-passback loop hold, and visitor lane mode) |

---

## 3. ISTQB Test Types (`TestType`)

| Type | Filter Command | Count | What Is Verified |
| :--- | :--- | ---: | :--- |
| **Functional** | `dotnet test --filter "TestType=Functional"` | 143 | Mercosul/Legacy normalization, OCR positional correction, multi-frame consensus, anti-passback, L1 policies, ONNX/synthetic pre/postprocessing, WAL outbox persistence, Minimal APIs, SSE, and `ParkMesh` payload mapping. |
| **Non-Functional** | `dotnet test --filter "TestType=NonFunctional"` | 5 | **Performance SLA** (end-to-end P95 `< 50 ms`), **Concurrency & Load** (parallel mixed reads/writes with zero 5xx / zero `SQLITE_BUSY`), **Memory / Backpressure** (bounded channel under 1,000-frame flood), **Security** (RFC 9457 `401` across all protected routes + SQL injection hardening), and **Observability** (OpenAPI + Prometheus exposition). |
| **Confirmation** | `dotnet test --filter "TestType=Confirmation"` | 3 | `CONF01` (empty `FrozenPolicyCache` `ReadOnlySpan<char>` lookup), `CONF02` (deferred `IConfiguration` host override binding), `CONF03` (simulated network outage never exhausts `max_attempts`). |
| **Regression** | `dotnet test --filter "TestType=Regression"` | 2 | `REG01` (position-4 Mercosul vs Legacy immutability), `REG02` (SQLite atomic transaction rollback on outbox `idempotency_key` collision). |
| **Maintenance** | `dotnet test --filter "TestType=Maintenance"` | 2 | `MAINT01` (idempotent repeated schema initialization preserving existing data), `MAINT02` (dead-letter replay recovery via `/api/sync/dead-letter/replay`). |

---

## 4. Test Design Techniques (`TestTechnique`)

| Technique | Filter Command | Count | Applied Methods |
| :--- | :--- | ---: | :--- |
| **Black-Box** | `dotnet test --filter "TestTechnique=BlackBox"` | 128 | **Equivalence Partitioning** (Mercosul/Legacy/invalid classes), **Boundary Value Analysis** (correction limit 2/3, confidence 0.6499/0.65 & 0.9699/0.97, window 450/451 ms, cooldown 14.999/15.000 s, NMS threshold), **Decision Table** (9-row `GateDecisionEngine` rule matrix), **State Transition** (Deny → Allow → Debounce → Revoke), plus System/UAT/Non-Functional HTTP black-box suites. |
| **White-Box** | `dotnet test --filter "TestTechnique=WhiteBox"` | 27 | Internal branch/path and guard coverage across `MercosulPlateNormalizer`, `MultiFrameConsensusAggregator`, `AntiPassbackGuard` (64-write auto-purge path), `FrozenPolicyCache`, `RgbToTensorPreprocessor`, `NonMaxSuppression`, `CtcGreedyDecoder` (`> 256` heap fallback & custom blank index), `SyncRetryPolicy`, `FrameIngestionChannel` pooled buffer release, and SQLite WAL transaction rollback paths. |

---

## 5. Collecting Code Coverage Locally

```bash
dotnet test GateSight.sln --collect:"XPlat Code Coverage" --results-directory TestResults
```
