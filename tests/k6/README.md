# GateSight — k6 Performance, Stress & Offline-Chaos Suite

Load, spike, and offline-resilience scripts targeting the live `GateSight.Edge.Api` host and asserting the **sub-50ms P95** edge processing SLA (`gatesight_edge_total_latency_ms p(95) < 50`).

## Scripts

| Script | Purpose | Key Thresholds |
| :--- | :--- | :--- |
| `smoke.js` | 1 VU / 10s liveness, readiness (`WAL`), blurry + OCR simulation, Prometheus check | `http_req_failed == 0`, `edge P95 < 50ms` |
| `load.js` | Ramping 5 → 15 VUs across 4 gates mixing seeded + unique Mercosul plates | `http_req_failed < 1%`, `edge P95 < 50ms` |
| `stress-and-spike.js` | 40-VU rush-hour spike combined with concurrent `PUT /api/policies/{plate}` atomic L1 swaps | `http_req_failed < 1%`, zero `SQLITE_BUSY` / 5xx, `edge P95 < 50ms` |
| `offline-chaos.js` | Forces offline mode (`SQLite WAL`), sustains multi-gate traffic, reconnects, and asserts full outbox drain (`pending == 0`, `deadLetter == 0`) | `http_req_failed == 0`, `edge P95 < 50ms` |

## Running

Start `GateSight.Edge.Api` first:

```bash
dotnet run --project src/GateSight.Edge.Api/GateSight.Edge.Api.csproj -c Release
```

### Option 1 — Native k6 CLI

```bash
k6 run tests/k6/smoke.js
k6 run tests/k6/load.js
k6 run tests/k6/stress-and-spike.js
k6 run tests/k6/offline-chaos.js
```

With custom URL or optional `X-Api-Key`:

```bash
k6 run -e BASE_URL=http://localhost:5250 -e API_KEY=your-key tests/k6/load.js
```

### Option 2 — Docker (`grafana/k6`)

```bash
docker run --rm -v "${PWD}/tests/k6:/scripts" -e BASE_URL=http://host.docker.internal:5250 grafana/k6 run /scripts/smoke.js
```
