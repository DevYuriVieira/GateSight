# GateSight — Contratos de API, SSE, Integração ParkMesh & Console Visual

## 1. Minimal APIs (REST + RFC 9457 `ProblemDetails`)

Todos os erros retornam `application/problem+json` (RFC 9457) com `traceId` e código estável. Endpoints administrativos/caos aceitam header opcional `X-Api-Key` quando configurado.

### 1.1. Processamento de Frames & Simulação de Cancela

| Método | Rota | Objetivo | Respostas |
| :---: | :--- | :--- | :---: |
| `POST` | `/api/gate/frames` | Envia 1 frame (imagem base64/multipart ou frame sintético) para o pipeline ANPR. | `200 OK` / `400` |
| `POST` | `/api/gate/simulate/vehicle` | Gera uma rajada realista de `N` frames (ex.: 4 frames, podendo incluir 1 borrado) para uma placa específica e executa o pipeline completo. | `200 OK` / `400` |
| `POST` | `/api/gate/simulate/burst` | Simula passagem sequencial de `1..30` veículos mistos (autorizados, bloqueados, com ruído OCR) para benchmark ao vivo. | `200 OK` |
| `GET` | `/api/gate/state` | Snapshot atual da cancela (`BarrierState`, modo offline, fila outbox, últimas passagens e métricas P50/P95/P99). | `200 OK` |
| `GET` | `/api/gate/passages?limit=50` | Lista histórico de passagens persistidas no SQLite `WAL`. | `200 OK` |

#### Exemplo: `POST /api/gate/simulate/vehicle`

```json
{
  "gateId": "GATE-N1",
  "plate": "ABC1D23",
  "frameCount": 4,
  "injectBlurryFrames": 1,
  "injectOcrConfusion": true
}
```

Resposta (`200 OK`):

```json
{
  "gateId": "GATE-N1",
  "framesProcessed": 4,
  "consensusReached": true,
  "plate": "ABC1D23",
  "plateFormat": "Mercosul",
  "decision": "Allow",
  "barrierOpened": true,
  "offlineQueued": false,
  "confidence": 0.92,
  "stageTimingsMs": {
    "preprocess": 1.4,
    "detect": 8.2,
    "ocr": 5.1,
    "consensusAndDecision": 0.08,
    "sqliteCommit": 1.9,
    "total": 16.68
  },
  "passageId": "019a2f3e-8b10-7c4d-9e11-2a3b4c5d6e7f"
}
```

### 1.2. Políticas de Acesso (Cache L1 + SQLite)

| Método | Rota | Objetivo | Respostas |
| :---: | :--- | :--- | :---: |
| `GET` | `/api/policies` | Lista todas as placas do snapshot L1 atual (`Authorized`, `Vip`, `Blacklisted`). | `200 OK` |
| `PUT` | `/api/policies/{plate}` | Cadastra ou atualiza política de uma placa (persiste no SQLite e executa swap atômico no `FrozenDictionary`). | `200 OK` / `400` |
| `DELETE` | `/api/policies/{plate}` | Remove política da placa e atualiza L1 atomicamente. | `204` / `404` |

### 1.3. Resiliência Offline, Outbox & Observabilidade

| Método | Rota | Objetivo | Respostas |
| :---: | :--- | :--- | :---: |
| `POST` | `/api/sync/network-mode` | Alterna modo de rede simulado (`{"offline": true}` ou `{"offline": false}`). Ao religar, aciona drenagem imediata do outbox. | `200 OK` |
| `GET` | `/api/sync/outbox` | Retorna contadores (`pending`, `sent`, `deadLetter`) e últimos eventos da fila. | `200 OK` |
| `POST` | `/api/sync/drain` | Força ciclo imediato de drenagem do `OutboxSyncWorker`. | `202 Accepted` |
| `POST` | `/api/sync/dead-letter/replay` | Reenfileira eventos `DeadLetter` para nova tentativa. | `200 OK` |
| `GET` | `/api/gate/stream` | **Server-Sent Events (SSE)** em tempo real para o console visual. | `text/event-stream` |
| `GET` | `/metrics` | Métricas Prometheus (OpenTelemetry). | `200 OK` |
| `GET` | `/health/live` | Liveness probe do processo Edge. | `200 OK` |
| `GET` | `/health/ready` | Readiness probe (SQLite WAL acessível + ONNX/Synthetic engine aquecido + L1 carregado). | `200` / `503` |

---

## 2. Catálogo de Eventos SSE (`/api/gate/stream`)

Escolhemos **SSE (Server-Sent Events)** em vez de WebSockets/SignalR porque o fluxo da cancela para o monitor visual é unidirecional (servidor → navegador), funciona nativamente em qualquer browser sem biblioteca cliente e reconecta automaticamente.

| Evento SSE | Payload Resumido | Uso no Console Visual |
| :--- | :--- | :--- |
| `frame.processed` | `{ gateId, frameIndex, rawOcr, normalizedPlate, confidence, bbox, imageDataUrl, timingsMs }` | Desenha o frame + *bounding box* verde/âmbar no Canvas e mostra leitura bruta vs. corrigida. |
| `consensus.updated` | `{ gateId, candidates: [{ plate, votes, weightedScore }], status }` | Atualiza barras de votação multi-frame ao vivo. |
| `gate.decision` | `{ passageId, gateId, plate, decision, barrierState, offlineMode, totalLatencyMs }` | Anima a cancela abrindo/negando e insere linha no log de passagens. |
| `sync.state` | `{ offlineSimulated, pendingCount, sentCount, deadLetterCount, lastSyncedEventId, targetMode }` | Atualiza badge `ONLINE / OFFLINE (WAL)` e contador da fila drenando em tempo real. |
| `metrics.tick` | `{ p50Ms, p95Ms, p99Ms, stageAveragesMs, fps, totalAllowed, totalDenied, totalDebounced }` | Atualiza os cards de latência e contadores operacionais. |

---

## 3. Integração Opcional Plug-and-Play com o `ParkMesh`

O `GateSight` funciona 100% standalone usando `LocalSinkTarget` por padrão (`Sync:Target = "LocalSink"`).

Quando o operador quiser demonstrar a **dupla `GateSight` + `ParkMesh` rodando junta**, basta configurar no `appsettings.json`:

```json
{
  "Sync": {
    "Target": "ParkMesh",
    "ParkMesh": {
      "BaseUrl": "http://localhost:5150",
      "TenantId": "shopping-norte",
      "ApiKey": "dev-secret-if-configured",
      "DefaultLeaseSeconds": 90,
      "TimeoutMs": 2000
    }
  }
}
```

### Tradução Automática no `ParkMeshAllocationSyncTarget`

Quando o `OutboxSyncWorker` drena um evento `VehicleAdmitted`:

- **Entrada (`GateSight` Outbox):**
  ```json
  {
    "eventId": "evt_019a2f3e...",
    "gateId": "GATE-N1",
    "plate": "ABC1D23",
    "vehicleType": "EV",
    "confidence": 0.94,
    "decision": "Allow",
    "capturedAtUtc": "2026-11-27T22:25:00Z"
  }
  ```
- **Saída (`POST {BaseUrl}/api/parking/allocations` no `ParkMesh`):**
  - Headers: `X-Tenant-Id: shopping-norte`, `X-Api-Key: ...`
  - Body:
    ```json
    {
      "gateId": "GATE-N1",
      "vehicleSessionId": "GS-ABC1D23-019a2f3e",
      "vehicleType": "EV",
      "leaseSeconds": 90
    }
    ```
- **Idempotência ponta a ponta:** como o `ParkMesh` já trata retries idempotentes por `(TenantId, VehicleSessionId)`, reenvios do `OutboxSyncWorker` após falhas transitórias de rede **nunca criam alocações duplicadas**.

---

## 4. Especificação do Console Visual Leve (`web/`)

Seguindo o mesmo padrão limpo do `ParkMesh`, `web/` é um simulador visual **zero-build** (HTML5 + CSS + Vanilla JS modular) servido diretamente pelo `GateSight.Edge.Api` em `http://localhost:5250`:

### Layout Sugerido (4 Blocos Limpos)
1. **Viewport da Câmera & Cancela (Canvas 2D):**
   - Exibe o frame da placa capturada com retângulo de detecção (*bounding box*), texto OCR bruto (`A8C-1D23`) → normalizado (`ABC1D23 • Mercosul`) e barra de confiança.
   - Animação visual clara da haste da cancela (`FECHADA` em âmbar, `ABERTA` em verde, `BLOQUEADA` em vermelho).
2. **Painel de Consenso Multi-Frame & Controles de Teste:**
   - Mostra os votos de cada frame da janela atual (`3/3 votos • score 2.71`).
   - Botões de ação direta:
     - **Carro Autorizado (Mercosul)**
     - **Placa Bloqueada (Blacklist)**
     - **Rajada com Frame Borrado + Confusão OCR** *(prova o consenso + corretor Mercosul)*
     - **Testar Anti-Passback (Mesmo Carro 2×)**
     - **Toggle Cortar Rede (Modo Offline WAL)** / **Reconectar & Drenar Outbox**
3. **Telemetria de Latência Sub-50ms:**
   - Barras horizontais empilhadas mostrando cada etapa (`Preprocess`, `Detect`, `OCR`, `Decision`, `SQLite WAL`) em relação à linha de corte de `50ms`, mais P50/P95/P99 globais.
4. **Status Offline-First & Log de Passagens:**
   - Badge de conectividade (`ONLINE` vs `OFFLINE — SQLite WAL`), contador `Outbox Pending / Sent / DeadLetter` e tabela das últimas passagens.
