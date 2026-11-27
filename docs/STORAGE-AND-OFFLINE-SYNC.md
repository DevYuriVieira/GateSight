# GateSight — Armazenamento Edge (SQLite WAL) & Sincronização Offline-First

Este documento detalha como o `GateSight` garante **zero perda de dados** em quedas de rede ou energia sem depender de banco externo na cancela.

---

## 1. Por que SQLite em Disco com `WAL` (e não `:memory:`)

Um erro comum em protótipos *Edge* é usar SQLite `:memory:` ou fila em RAM. Se a energia da cancela cair durante um período offline, todas as passagens não sincronizadas desaparecem.

O `GateSight` abre um banco SQLite em disco (`data/gatesight-edge.db`) aplicando os seguintes `PRAGMA`s na inicialização de toda conexão:

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -16000; -- ~16 MB de page cache local
```

- **`WAL` (Write-Ahead Logging):** leitores (`OutboxSyncWorker`, endpoints de consulta/métricas) nunca bloqueiam escritores (decisão da cancela) e vice-versa.
- **`synchronous = NORMAL`:** em modo `WAL`, garante durabilidade contra crash do processo e excelente latência de commit (~1–4 ms em SSD), com checkpoint periódico seguro.
- **`busy_timeout = 3000`:** evita falhas espúrias de `SQLITE_BUSY` sob picos concorrentes de escrita.

---

## 2. Schema Completo do SQLite (`SchemaInitializer.cs`)

### 2.1. `plate_policies` — Snapshot Local de Autorização (Base do Cache L1)

```sql
CREATE TABLE IF NOT EXISTS plate_policies (
    plate             TEXT    PRIMARY KEY,          -- Normalizada sem hífen: 'ABC1D23'
    access_rule       TEXT    NOT NULL,             -- 'Authorized' | 'Vip' | 'Blacklisted'
    vehicle_type      TEXT    NOT NULL DEFAULT 'Standard', -- 'Standard' | 'EV' | 'SUV' | 'PCD' | 'Moto'
    owner_label       TEXT    NULL,                 -- Identificação mascarada/opcional (ex.: 'Mensalista #104')
    valid_until_utc   TEXT    NULL,                 -- ISO-8601 UTC (NULL = sem expiração)
    version           INTEGER NOT NULL DEFAULT 1,
    updated_at_utc    TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_plate_policies_rule
    ON plate_policies (access_rule);
```

### 2.2. `gate_passages` — Auditoria Imutável de Passagens na Cancela

```sql
CREATE TABLE IF NOT EXISTS gate_passages (
    passage_id         TEXT    PRIMARY KEY,         -- UUIDv7 / ULID ordenável por tempo
    gate_id            TEXT    NOT NULL,            -- Ex.: 'GATE-N1'
    plate              TEXT    NOT NULL,
    plate_format       TEXT    NOT NULL,            -- 'Mercosul' | 'Legacy' | 'Unknown'
    vehicle_type       TEXT    NOT NULL,
    decision           TEXT    NOT NULL,            -- 'Allow' | 'DenyBlacklisted' | 'DenyUnknown'
    confidence         REAL    NOT NULL,            -- Confiança consolidada do consenso (0..1)
    votes_count        INTEGER NOT NULL,
    offline_mode       INTEGER NOT NULL DEFAULT 0,  -- 1 se decidido enquanto rede estava offline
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
```

### 2.3. `outbox_events` — Fila Local Transacional de Sincronização

Gravada **na mesma transação SQLite** que `gate_passages`, garantindo consistência atômica (*no dual-write hazard*):

```sql
CREATE TABLE IF NOT EXISTS outbox_events (
    event_id           TEXT    PRIMARY KEY,
    idempotency_key    TEXT    NOT NULL UNIQUE,     -- Determinística: '{gateId}:{passageId}'
    event_type         TEXT    NOT NULL,            -- 'VehicleAdmitted' | 'VehicleDenied'
    payload_json       TEXT    NOT NULL,
    status             TEXT    NOT NULL DEFAULT 'Pending', -- 'Pending' | 'Sent' | 'DeadLetter'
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

---

## 3. Cache L1 em Memória com Swap Atômico (`FrozenPolicyCache`)

Para que a verificação de autorização ocorra em **nanosegundos** e sem locks no caminho crítico:

1. No startup, o `FrozenPolicyCache` carrega todas as linhas de `plate_policies` do SQLite e constrói um `FrozenDictionary<string, PlatePolicy>` (otimizado pelo runtime do .NET para leituras extremamente rápidas).
2. A referência ativa fica em um campo privado lido com `Volatile.Read(ref _snapshot)`.
3. Quando uma política é criada, atualizada ou sincronizada via API (`POST/PUT/DELETE /api/policies`), o sistema:
   - Persiste primeiro no SQLite (`plate_policies`);
   - Constrói o novo `FrozenDictionary<string, PlatePolicy>` fora do hot path;
   - Executa `Interlocked.Exchange(ref _snapshot, nextSnapshot)`.
4. Leituras concorrentes em voo continuam enxergando o snapshot anterior sem nenhum bloqueio; leituras novas já enxergam o novo snapshot instantaneamente.

---

## 4. `OutboxSyncWorker` — Drenagem Resiliente & Recuperação de Rede

```mermaid
sequenceDiagram
    autonumber
    participant Dec as GateDecisionEngine
    participant DB as SQLite WAL (Disk)
    participant Worker as OutboxSyncWorker
    participant Net as NetworkFaultToggle
    participant Target as ParkMesh / LocalSink

    Dec->>DB: BEGIN TX -> INSERT gate_passages + INSERT outbox_events -> COMMIT
    Note over Dec: Cancela já abriu em < 50ms (não espera rede!)

    loop A cada 1s (ou sinalizado por SemaphoreSlim)
        Worker->>DB: SELECT Pending WHERE next_attempt_utc <= now LIMIT 20
        Worker->>Net: IsOfflineSimulated?
        alt Rede Offline ou Timeout
            Net-->>Worker: SimulatedNetworkOutage
            Worker->>DB: UPDATE attempt_count+1, next_attempt_utc = now + backoff(jitter)
        else Rede Online
            Worker->>Target: POST evento (Header: Idempotency-Key)
            alt HTTP 2xx / 409 (já processado)
                Target-->>Worker: 200/201 OK
                Worker->>DB: UPDATE status = 'Sent', sent_at_utc = now
            else HTTP 5xx / Timeout
                Target-->>Worker: 503 Unavailable
                Worker->>DB: UPDATE attempt_count+1, next_attempt_utc = backoff (ou DeadLetter se >= max)
            end
        end
    end
```

### Política de Backoff Exponencial com Jitter

- Tentativa 1: `1s`
- Tentativa 2: `2s`
- Tentativa 3: `4s`
- Tentativa 4: `8s`
- Tentativa 5+: teto de `30s` (`±20%` jitter aleatório)
- Ao atingir `max_attempts` (padrão `10`), o registro passa para `status = 'DeadLetter'` (nunca deletado silenciosamente) e pode ser reprocessado manualmente via endpoint administrativo (`POST /api/sync/dead-letter/replay`).
- Quando o operador desativa o modo offline (**"Reconectar & Sincronizar"**), o worker recebe um sinal imediato (`TriggerImmediateDrain()`) que reseta `next_attempt_utc` dos pendentes para `now` e drena toda a fila acumulada em segundos.

---

## 5. Matriz de Cenários de Falha

| Cenário de Falha | Comportamento Esperado do GateSight | Garantia |
| :--- | :--- | :--- |
| **Internet cai totalmente** | L1 `FrozenDictionary` decide normalmente em `< 50ms`; passagens acumulam no SQLite `WAL` (`outbox_events.status = 'Pending'`). | **Zero travamento de cancela** |
| **Queda de energia após abertura** | Commit `WAL` já persistido em disco; ao religar, `OutboxSyncWorker` detecta os pendentes e sincroniza automaticamente. | **Zero perda de eventos confirmados** |
| **`ParkMesh` retorna HTTP 500/503** | Não afeta a cancela; worker aplica backoff com jitter e reenvia com mesma `Idempotency-Key`. | **Isolamento de falhas (*Bulkhead*)** |
| **Frame corrompido / bytes inválidos** | Rejeitado na borda com `400 Bad Request` (HTTP) ou descartado com métrica `InvalidFrameTotal`, sem derrubar o worker. | **Estabilidade contínua** |
| **Rajada acima da capacidade (60 FPS)** | `BoundedChannel(DropOldest)` descarta frames antigos e incrementa `FramesDroppedBackpressureTotal`. | **Latência sempre atualizada** |
| **Mesmo carro parado na câmera por 10s** | `AntiPassbackGuard` reconhece `(GateId, Plate)` dentro do cooldown de 15s e retorna `DebounceIgnored`. | **Zero abertura duplicada / zero flood no outbox** |
