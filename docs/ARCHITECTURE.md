# GateSight — Arquitetura do Sistema

## 1. Princípio Central: Single-Node Edge, Offline-First

Diferente de um motor central de estacionamento (como o `ParkMesh`, que enxerga todas as vagas e coordena sensores distribuídos via MQTT/Redis/PostgreSQL), o **`GateSight` roda fisicamente na cancela (Edge Node)**.

Essa topologia impõe três requisitos inegociáveis:
1. **Autonomia total sem rede:** a decisão de abrir ou negar a cancela **nunca** faz chamada HTTP/RPC síncrona para a nuvem ou para o servidor central.
2. **Latência determinística (sub-50ms no hot path):** todo o processamento entre a chegada do frame e o comando de abertura precisa acontecer dentro do mesmo processo, com controle rígido de alocações e sem locks pesados.
3. **Durabilidade local resistente a queda de energia:** eventos de passagem e fila de sincronização são persistidos em disco via **SQLite em modo `WAL`**, nunca apenas em memória volátil.

---

## 2. Diagrama de Arquitetura de Componentes

```mermaid
flowchart TD
    subgraph Input ["Entrada de Frames"]
        LiveCam["Câmera IP / RTSP (Opcional)"]
        SynthGen["SyntheticPlateFrameGenerator (Testes / Demo / CI)"]
        HttpIngest["POST /api/gate/frames ou /burst"]
    end

    subgraph EdgeHost ["GateSight.Edge.Api (.NET 10 Single Process)"]
        Channel["BoundedChannel<FrameEnvelope> (DropOldest Backpressure)"]

        subgraph HotPath ["Caminho Crítico Sub-50ms (Low-GC)"]
            Pre["FramePreprocessor (ArrayPool / Span)"]
            Onnx["OnnxAnprEngine (Session Pool + Warm-up)"]
            Norm["MercosulPlateNormalizer (ReadOnlySpan<char>)"]
            Cons["MultiFrameConsensusAggregator (Janela 400ms)"]
            Dec["GateDecisionEngine (L1 FrozenDictionary + Anti-Passback)"]
        end

        subgraph SideEffects ["Efeitos Colaterais Desacoplados"]
            Barrier["IBarrierActuator (Simulado / Hardware)"]
            Sse["GateEventBroadcaster (SSE /api/gate/stream)"]
            Sqlite["SQLite WAL Store (gate_passages + outbox_events + plate_policies)"]
            Metrics["OpenTelemetry Metrics (Histograms P50/P95/P99)"]
        end

        subgraph BgWorkers ["Background Workers"]
            SyncWorker["OutboxSyncWorker (Backoff Exponencial + Jitter)"]
            PolicyRefresher["PolicySnapshotRefresher (Atomic Swap L1)"]
        end
    end

    subgraph Downstream ["Sistemas Externos (Desacoplados)"]
        LocalSink["Local Audit Receiver (Modo Standalone)"]
        ParkMesh["ParkMesh API (POST /api/parking/allocations)"]
    end

    LiveCam --> Channel
    SynthGen --> Channel
    HttpIngest --> Channel

    Channel --> Pre --> Onnx --> Norm --> Cons --> Dec

    Dec --> Barrier
    Dec --> Sse
    Dec --> Sqlite
    Dec --> Metrics

    Sqlite --> SyncWorker
    SyncWorker --> LocalSink
    SyncWorker -. "Adaptador Opcional" .-> ParkMesh
    PolicyRefresher --> Sqlite
    PolicyRefresher --> Dec
```

---

## 3. Estrutura da Solution (`GateSight.sln`)

```text
GateSight/
├── Directory.Build.props                    # net10.0, C# 14, Nullable=enable, TreatWarningsAsErrors=true
├── GateSight.sln
├── src/
│   ├── GateSight.Domain/                    # Núcleo puro (zero dependências externas)
│   │   ├── Plates/                          # LicensePlate, PlateFormat (Mercosul/Legacy), MercosulPlateNormalizer
│   │   ├── Consensus/                       # FrameObservation, ConsensusResult, MultiFrameConsensusAggregator
│   │   ├── Policies/                        # PlatePolicy, AccessRule, VehicleCategory, AntiPassbackGuard
│   │   ├── Decisions/                       # GateDecision, DecisionReason, GateDecisionEngine, BarrierState
│   │   └── Events/                          # VehicleAdmittedEvent, OutboxMessage, StageTimings
│   │
│   ├── GateSight.Application/               # Orquestração, portas/interfaces e pipelines
│   │   ├── Abstractions/                    # IAnprEngine, IPolicyCache, IEdgeStorage, IBarrierActuator, ISyncTarget
│   │   ├── Pipeline/                        # GateProcessingPipeline, FrameIngestionChannel, PipelineMetrics
│   │   ├── Sync/                            # OutboxSyncService, NetworkFaultToggle, SyncRetryPolicy
│   │   └── Contracts/                       # DTOs de API, eventos SSE e payload VehicleAdmitted
│   │
│   ├── GateSight.Inference/                 # Visão computacional, ONNX Runtime & buffers Low-GC
│   │   ├── Preprocessing/                   # RgbToTensorPreprocessor (ArrayPool<float>, Span<byte>)
│   │   ├── Onnx/                            # OnnxSessionPool, OnnxAnprEngine, OnnxWarmupHostedService
│   │   ├── Postprocessing/                  # NonMaxSuppression (Span<T>), CtcGreedyDecoder
│   │   └── Synthetic/                       # SyntheticPlateFrameGenerator, DeterministicAnprEngine
│   │
│   ├── GateSight.Storage/                   # Persistência Edge Offline-First & Cache L1
│   │   ├── Sqlite/                          # SqliteConnectionFactory (WAL pragmas), SchemaInitializer, SqliteEdgeStore
│   │   └── Cache/                           # FrozenPolicyCache (Volatile.Read / Interlocked.Exchange)
│   │
│   └── GateSight.Edge.Api/                  # Host executável (.NET 10 Minimal API)
│       ├── Endpoints/                       # GateEndpoints, PolicyEndpoints, ChaosEndpoints, HealthEndpoints
│       ├── Streaming/                       # SseEventStreamHub (/api/gate/stream)
│       ├── Workers/                         # FrameConsumerWorker, OutboxSyncWorker
│       ├── Integrations/                    # LocalSinkTarget, ParkMeshAllocationSyncTarget
│       └── Program.cs                       # DI, OpenTelemetry, Static Files (web/), Warm-up
│
├── tests/
│   ├── GateSight.UnitTests/                 # Domínio, normalizador, consenso, anti-passback, NMS, cache swap
│   ├── GateSight.IntegrationTests/          # Pipeline completo, SQLite WAL crash/offline, SSE, API + ParkMesh mock
│   └── GateSight.Benchmarks/                # BenchmarkDotNet (alocações + latência hot path)
│
├── web/                                     # Console visual leve zero-build (HTML5 Canvas + SSE)
│   ├── index.html
│   ├── styles.css
│   ├── app.js
│   └── gate-canvas.js
│
├── models/                                  # Modelos ONNX locais (ou baixados sob demanda via script) + README
├── docs/                                    # Documentação arquitetural e ADRs
└── README.md
```

### Regras Estritas de Dependência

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

- **`GateSight.Domain`** não referencia **nenhum** pacote NuGet (nem `Microsoft.Data.Sqlite`, nem `OnnxRuntime`, nem `ASP.NET Core`). Tudo é C# puro com `Span<T>`, `TimeProvider` e tipos imutáveis.
- **`GateSight.Application`** define as abstrações (`IAnprEngine`, `IEdgeStorage`, `ISyncTarget`, `IPolicyCache`) e coordena o fluxo sem conhecer detalhes de SQLite ou ONNX.
- **`GateSight.Inference`** e **`GateSight.Storage`** nunca se referenciam entre si; são compostos apenas no `GateSight.Edge.Api`.

---

## 4. Modelo de Concorrência & Backpressure

| Componente | Mecanismo | Motivo |
| :--- | :--- | :--- |
| **Ingestão de Frames** | `BoundedChannel<FrameEnvelope>` (`Capacity = 16`, `FullMode = DropOldest`) | Em uma câmera de 30 FPS, se um frame atrasar, **processar um frame antigo é pior do que descartá-lo** — a cancela sempre quer o frame mais recente. |
| **Inferência ONNX** | `ObjectPool` / pool fixo de `InferenceSession` (tamanho = `1..2`) | `InferenceSession` não deve ser recriado por request; reutilizar sessões pré-aquecidas evita latência de inicialização e contenção de memória. |
| **Buffers de Imagem/Tensor** | `ArrayPool<byte>.Shared` e `ArrayPool<float>.Shared` com `try/finally Return` | Elimina alocações na Large Object Heap (LOH > 85KB) e mantém Gen2 praticamente zerado. |
| **Cache L1 de Políticas** | `FrozenDictionary<string, PlatePolicy>` trocado via `Interlocked.Exchange` | Leitura 100% *lock-free* em nanosegundos no hot path; atualizações de whitelist/blacklist montam um novo snapshot em background e trocam o ponteiro atomicamente. |
| **Consenso & Anti-Passback** | Estado particionado por `GateId` com `System.Threading.Lock` (.NET 9+/10) | Contenção mínima (uma cancela processa 1 veículo por vez) com proteção segura contra chamadas concorrentes de API/simulador. |
| **SQLite WAL** | 1 *writer* serializado (ou `busy_timeout=3000`) + múltiplos *readers* concorrentes | `WAL` permite leituras simultâneas (SSE/API/OutboxSync) enquanto novas passagens são gravadas sem `SQLITE_BUSY`. |

---

## 5. Guardrails Anti-Overengineering (O que NÃO Entrará)

Para manter o `GateSight` fiel a um nó de borda real e fácil de rodar localmente com **um único `dotnet run`**:

- **Sem microsserviços:** tudo roda no processo `GateSight.Edge.Api`.
- **Sem Redis, RabbitMQ ou PostgreSQL na borda:** Edge de verdade usa memória local (`FrozenDictionary`) + armazenamento embarcado em disco (`SQLite WAL`).
- **Sem Keycloak/OAuth pesado:** autenticação opcional via header `X-Api-Key` simples para endpoints administrativos/simulação.
- **Sem framework frontend (React/Angular/Vite) em `web/`:** apenas HTML/CSS/JS modular zero-build servido pelo próprio Kestrel para inspeção ao vivo do motor.
- **Sem dataset de gigabytes no Git:** o projeto funciona imediatamente *out-of-the-box* com gerador sintético determinístico e aceita modelos `.onnx` reais plugáveis na pasta `models/`.
