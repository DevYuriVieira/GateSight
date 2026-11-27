# GateSight — Roadmap de Implementação, Testes & Observabilidade

Plano de execução enxuto em **3 fases incrementais**, com critérios claros de conclusão (*Definition of Done*) para cada etapa.

---

## 1. Pacotes NuGet Previstos (Enxutos e Justificados)

| Projeto | Pacotes | Motivo |
| :--- | :--- | :--- |
| `GateSight.Domain` | *(nenhum)* | Domínio 100% puro, testável sem I/O. |
| `GateSight.Application` | `Microsoft.Extensions.Logging.Abstractions`, `Microsoft.Extensions.Options` | Abstrações leves de pipeline e logging. |
| `GateSight.Inference` | `Microsoft.ML.OnnxRuntime`, `SixLabors.ImageSharp` *(ou decoder leve dedicado)* | Inferência ONNX embarcada e manipulação/renderização de frames sintéticos. |
| `GateSight.Storage` | `Microsoft.Data.Sqlite` | Driver nativo SQLite sem peso de ORM para commits WAL ultra-rápidos. |
| `GateSight.Edge.Api` | `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.Prometheus.AspNetCore`, `Microsoft.AspNetCore.OpenApi` | Métricas Prometheus, OpenAPI nativo .NET 10 e Minimal APIs. |
| `GateSight.UnitTests` | `xunit`, `Microsoft.NET.Test.Sdk`, `FluentAssertions` *(ou Assert nativo)* | Testes rápidos e determinísticos com `FakeTimeProvider`. |
| `GateSight.IntegrationTests` | `xunit`, `Microsoft.AspNetCore.Mvc.Testing` | Testes ponta a ponta com SQLite em arquivo temporário e HTTP mock. |
| `GateSight.Benchmarks` | `BenchmarkDotNet` | Medição real de latência e `Allocated Bytes` (`[MemoryDiagnoser]`). |

---

## 2. Roadmap Detalhado em 3 Fases

### Fase 1 — Fundação, Domínio Low-GC, Consenso & Benchmarks
- [x] Inicializar Git, `.gitignore`, `Directory.Build.props` (`net10.0`, `Nullable=enable`, `TreatWarningsAsErrors=true`) e `GateSight.sln`.
- [x] Criar todos os projetos em `src/` e `tests/` com as referências respeitando o grafo de dependências.
- [x] Implementar `MercosulPlateNormalizer` em `ReadOnlySpan<char>` + `stackalloc` (Mercosul + Padrão Antigo + tabela de correção posicional + penalidade de confiança).
- [x] Implementar `MultiFrameConsensusAggregator` (janela deslizante com `TimeProvider`, votação ponderada por confiança e *fast-track*).
- [x] Implementar `AntiPassbackGuard` (cooldown por `(GateId, Plate)` com `TimeProvider` e limpeza de expirados).
- [x] Implementar `FrozenPolicyCache` (`FrozenDictionary` + `Volatile.Read` / `Interlocked.Exchange`) e `GateDecisionEngine`.
- [x] Escrever suíte de **testes unitários** cobrindo todos os casos de borda (correção OCR, confusão na posição 4, empates no consenso, expiração de janela, anti-passback, blacklist, swap concorrente do L1).
- [x] Criar `GateSight.Benchmarks` com **BenchmarkDotNet** validando `0 B` alocados em placas inválidas e tempo sub-microssegundo no normalizador + lookup L1.

**Definition of Done (Fase 1):** `dotnet build` sem warnings, `dotnet test` 100% verde e relatório inicial do `BenchmarkDotNet` salvo/validado em [docs/BENCHMARKS-PHASE1.md](BENCHMARKS-PHASE1.md).

---

### Fase 2 — Inferência ONNX Runtime + SQLite WAL Offline-First
- [x] Implementar `RgbToTensorPreprocessor` usando `ArrayPool<float>` e `Span<byte>` com devolução garantida em `finally`.
- [x] Implementar `NonMaxSuppression` em `Span<Detection>` e `CtcGreedyDecoder`.
- [x] Implementar `OnnxAnprEngine` (pool de `InferenceSession` + `OnnxWarmupHostedService`) e `SyntheticPlateFrameGenerator` + `DeterministicAnprEngine` (com injeção controlada de blur e confusão OCR).
- [x] Implementar `SqliteEdgeStore` com `PRAGMA journal_mode=WAL`, criação automática de schema (`plate_policies`, `gate_passages`, `outbox_events`) e escrita atômica `passage + outbox` na mesma transação.
- [x] Implementar `GateProcessingPipeline` com `BoundedChannel<FrameEnvelope>(DropOldest)` e medição individual por etapa via `Stopwatch.GetTimestamp()`.
- [x] Implementar `OutboxSyncWorker` com `NetworkFaultToggle`, backoff exponencial com jitter, `DeadLetter` e drenagem imediata ao reconectar.
- [x] Escrever **testes de integração** provando:
  1. Pipeline completo gerando decisão + persistência WAL + outbox `Sent`;
  2. Corte de rede (`offline = true`): cancela continua abrindo, eventos ficam `Pending` em disco;
  3. Reinício do store (nova instância apontando para o mesmo `.db`) + reconexão: 100% dos eventos drenados sem duplicidade;
  4. Falha HTTP 503 intermitente → retry com mesma `Idempotency-Key` → sucesso (e transição para `DeadLetter` após `max_attempts`).

**Definition of Done (Fase 2):** testes unitários + integração 100% verdes, modo offline comprovado com persistência em disco e métricas por etapa coletadas.

---

### Fase 3 — Edge API, Simulador Visual (`web/`), Observabilidade & Adaptador `ParkMesh`
- [ ] Implementar Minimal APIs (`/api/gate/*`, `/api/policies/*`, `/api/sync/*`, `/health/live`, `/health/ready`, `/openapi/v1.json`) com RFC 9457 `ProblemDetails` e `X-Api-Key` opcional.
- [ ] Implementar `SseEventStreamHub` (`/api/gate/stream`) com eventos em tempo real e reconexão limpa.
- [ ] Implementar `ParkMeshAllocationSyncTarget` (adaptador opcional para `POST /api/parking/allocations` com testes usando `HttpMessageHandler` mock).
- [ ] Instrumentar `System.Diagnostics.Metrics` + OpenTelemetry + endpoint Prometheus `/metrics`.
- [ ] Construir o console visual leve zero-build em `web/` (Canvas da câmera com *bounding box*, barras de consenso multi-frame, animação da cancela, breakdown visual `< 50ms`, botão **Cortar Rede / Reconectar** e log ao vivo).
- [ ] Executar validação final ponta a ponta (API + console visual no browser + suíte completa de testes + benchmarks) e consolidar métricas reais no `README.md` (em inglês e português, no padrão do `ParkMesh`).

**Definition of Done (Fase 3):** `dotnet run` sobe API + console visual funcionando *out-of-the-box*, testes unitários/integração verdes, métricas `/metrics` ativas e documentação final refletindo apenas números reais medidos.

---

## 3. Catálogo de Métricas OpenTelemetry (`GateSight.Metrics`)

| Métrica | Tipo | Labels | O que Mede |
| :--- | :---: | :--- | :--- |
| `gatesight.pipeline.stage_duration_ms` | Histogram | `stage` (`preprocess`, `detect`, `ocr`, `decision`, `sqlite_commit`) | Latência P50/P95/P99 isolada por etapa. |
| `gatesight.pipeline.total_duration_ms` | Histogram | `provider` (`onnx`, `synthetic`), `decision` | Latência total Edge ponta a ponta (alvo P95 `< 50ms`). |
| `gatesight.decisions.total` | Counter | `gate_id`, `outcome`, `offline_mode` | Total de `Allow`, `DenyBlacklisted`, `DenyUnknown`, `DebounceIgnored`. |
| `gatesight.frames.dropped_total` | Counter | `reason` (`backpressure`, `low_confidence`, `invalid_plate`) | Descartes no `BoundedChannel` e filtro de qualidade. |
| `gatesight.ocr.corrections_total` | Counter | `format` (`mercosul`, `legacy`) | Quantidade de leituras salvas pela correção posicional Mercosul. |
| `gatesight.outbox.pending` | ObservableGauge | — | Quantidade atual de eventos aguardando sincronização no SQLite WAL. |
| `gatesight.outbox.sync_attempts_total` | Counter | `target`, `result` (`success`, `retry`, `dead_letter`) | Saúde da drenagem assíncrona. |
