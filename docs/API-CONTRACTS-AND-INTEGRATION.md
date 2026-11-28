# GateSight — API Contracts, SSE Stream, ParkMesh Adapter & Visual Console

## 1. Minimal APIs (REST + RFC 9457 `ProblemDetails`)

All error responses return `application/problem+json` (RFC 9457) including a `traceId` extension field. All state-mutating and actuation endpoints (`POST /api/gate/*`, `POST/PUT/DELETE /api/policies/*`, `POST /api/sync/*`) enforce `X-Api-Key` when `Security:ApiKey` is configured. Setting `Security:ProtectReadEndpoints = true` extends header-only `X-Api-Key` enforcement to read/PII endpoints (`GET /api/gate/*`, `GET /api/policies`, `GET /api/sync/outbox`, including `/api/gate/stream` via the browser `fetch` SSE client—no credentials in URLs). Granular body limits (`512 KB` default JSON, `2 MB` bulk policies, `16 MB` frame ingestion -> `413`) and global token-bucket rate limiting (`429` + `Retry-After`, bypassing `/health/*` and `/metrics`) protect host availability. Frame dimensions are capped at `4096×4096`, `gateId` at `64` ASCII identifier characters, and `ownerLabel` at `128` characters.

### 1.1. Gate Frame Processing & Simulation

| Method | Route | Description | Responses |
| :---: | :--- | :--- | :---: |
| `POST` | `/api/gate/frames` | Processes a single frame (`rgb24Base64` or `plateHint`) synchronously through the ANPR pipeline. | `200` / `400` / `401` |
| `POST` | `/api/gate/frames/async` | Enqueues a frame into `FrameIngestionChannel` (`BoundedChannel(DropOldest)`) for background processing by `FrameConsumerWorker`. | `202` / `400` / `401` |
| `POST` | `/api/gate/simulate/vehicle` | Generates a realistic `N`-frame burst (with optional blur and OCR confusion) and runs the full edge pipeline. | `200` / `400` / `401` |
| `POST` | `/api/gate/simulate/burst` | Simulates `1..30` sequential mixed vehicles for live telemetry benchmarking. | `200` / `400` / `401` |
| `GET` | `/api/gate/state` | Returns current barrier state, provider mode, offline flag, outbox counters, recent passages, and rolling P50/P95/P99 latency. | `200` |
| `GET` | `/api/gate/passages?limit=50` | Lists persisted passages from SQLite `WAL`. | `200` |
| `GET` | `/api/gate/stream` | Real-time Server-Sent Events (`text/event-stream`) feed. | `200` |

### 1.2. Access Policies (SQLite WAL + Atomic L1 Swap)

| Method | Route | Description | Responses |
| :---: | :--- | :--- | :---: |
| `GET` | `/api/policies` | Lists active policies from the lock-free `FrozenPolicyCache` snapshot. | `200` |
| `POST` | `/api/policies/bulk` | Validates and upserts up to 5,000 policies in a single SQLite WAL transaction, followed by one atomic L1 snapshot swap. | `200` / `400` / `401` |
| `PUT` | `/api/policies/{plate}` | Validates and upserts a policy in SQLite WAL and atomically swaps the L1 snapshot. | `200` / `400` / `401` |
| `DELETE` | `/api/policies/{plate}` | Deletes a policy from SQLite WAL and atomically swaps the L1 snapshot. | `204` / `401` / `404` |

### 1.3. Offline Sync, Health & Observability

| Method | Route | Description | Responses |
| :---: | :--- | :--- | :---: |
| `POST` | `/api/sync/network-mode` | Toggles simulated outage (`{"offline": true|false}`); reconnecting triggers immediate outbox drain. | `200` / `401` |
| `GET` | `/api/sync/outbox?limit=50` | Returns `pending`, `sent`, `deadLetter` counts and recent outbox messages. | `200` |
| `POST` | `/api/sync/drain` | Signals `OutboxSyncWorker` for immediate drain. | `202` / `401` |
| `POST` | `/api/sync/dead-letter/replay` | Resets `DeadLetter` events back to `Pending` and signals immediate retry. | `200` / `401` |
| `GET` | `/metrics` | OpenTelemetry Prometheus exposition endpoint. | `200` |
| `GET` | `/openapi/v1.json` | Native .NET 10 OpenAPI document. | `200` |
| `GET` | `/health/live` | Process liveness probe. | `200` |
| `GET` | `/health/ready` | Readiness probe verifying ANPR warm-up, SQLite `WAL` mode, and L1 cache initialization. | `200` / `503` |

---

## 2. SSE Event Catalog (`/api/gate/stream`)

Server-Sent Events provide unidirectional server-to-browser streaming with automatic browser reconnection and per-subscriber `DropOldest` backpressure:

| SSE Event | Payload Fields | Console Purpose |
| :--- | :--- | :--- |
| `frame.processed` | `gateId, frameIndex, rawOcr, normalizedPlate, plateFormat, correctionCount, confidence, bbox, imageDataUrl, timingsMs` | Renders frame + detection bounding box on HTML5 Canvas and raw vs. corrected OCR strip. |
| `consensus.updated` | `gateId, status, winningPlate, isFastTrack, candidates[{ plate, votes, weightedScore, averageConfidence }]` | Updates live sliding-window candidate bars. |
| `gate.decision` | `passageId, gateId, plate, plateFormat, vehicleType, decision, reason, barrierState, barrierOpened, offlineMode, confidence, votesCount, totalLatencyMs, decidedAtUtc` | Animates barrier arm and prepends row to passage audit log. |
| `sync.state` | `offlineSimulated, pendingCount, sentCount, deadLetterCount, targetMode` | Updates online/offline badge and outbox counters in real time. |
| `metrics.tick` | `p50Ms, p95Ms, p99Ms, stageAveragesMs, framesProcessed, totalAllowed, totalDenied, totalDebounced, totalCorrections` | Updates latency cards and stacked sub-50ms stage bar. |

---

## 3. Optional `ParkMesh` Integration (`ParkMeshAllocationSyncTarget`)

By default GateSight runs standalone with `"Sync:Target": "LocalSink"`. To forward admitted vehicles to `ParkMesh`:

```json
{
  "Sync": {
    "Target": "ParkMesh",
    "ParkMesh": {
      "BaseUrl": "http://localhost:5150",
      "TenantId": "shopping-norte",
      "ApiKey": "optional-api-key",
      "DefaultLeaseSeconds": 90,
      "TimeoutMs": 2000
    }
  }
}
```

- **HTTP Request:** `POST {BaseUrl}/api/parking/allocations`
- **Headers:** `X-Tenant-Id`, `Idempotency-Key`, and optional `X-Api-Key`
- **Payload:**
  ```json
  {
    "gateId": "GATE-N1",
    "vehicleSessionId": "GS-ABC1D23-019a2f3e",
    "vehicleType": "EV",
    "leaseSeconds": 90
  }
  ```
- **Response handling:** `2xx` and `409 Conflict` mark the outbox row `Sent`; `408`/`429`/`5xx`/timeouts schedule exponential backoff retry; other `4xx` or malformed payloads transition to `DeadLetter`. `VehicleDenied` events remain audited locally without allocating a ParkMesh bay.

---

## 4. Zero-Build Visual Simulator (`web/`)

Served directly by `GateSight.Edge.Api` at `http://localhost:5250/` (`index.html`, `styles.css`, `gate-canvas.js`, `app.js`):
1. **Camera Feed & Barrier Actuator:** Live rendered plate frame, bounding box overlay, raw vs. normalized OCR readout, and animated barrier arm (`CLOSED`, `OPEN`, `DENIED`).
2. **Multi-Frame Consensus & Controls:** Live candidate score bars plus one-click buttons for Authorized, Blacklisted, Blur + OCR Confusion, Anti-Passback (`2×`), 10-Vehicle Burst, Async Channel (`202`), Custom Plate, and Network Outage Toggle.
3. **Sub-50ms Latency Budget:** Stacked horizontal stage bar (`Preprocess`, `Detect`, `OCR`, `Decision`, `SQLite WAL`) against a 50 ms ceiling plus live P50/P95/P99 and OCR corrections KPIs.
4. **Offline-First SQLite WAL & Audit Table:** Live `Pending / Sent / DLQ` outbox counters and real-time passage history.
5. **L1 Policy Manager:** Live policy table (`Snapshot v#`) with inline `PUT /api/policies/{plate}` creation/updates and `DELETE /api/policies/{plate}` removal.
