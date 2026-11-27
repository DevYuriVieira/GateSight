# GateSight

**Motor de Cancela Autônoma *Edge* de Baixa Latência com Visão Computacional Embarcada (ANPR/LPR)**, construído em **.NET 10 (C# 14)** com foco em operação **Offline-First**, orçamento de latência **sub-50ms** e **hot path Low-GC**.

---

## 1. O Problema Real

Cancelas tradicionais de estacionamentos, condomínios logísticos e pedágios *Free-Flow* falham em quatro pontos críticos:

1. **Dependência de rede no caminho crítico:** quando a internet oscila ou o servidor central fica lento, a cancela trava e forma fila.
2. **Falso-negativos por frame borrado:** um único frame da câmera com desfoque de movimento ou reflexo lê `ABC1D28` em vez de `ABC1D23` e bloqueia um motorista autorizado.
3. **Pressão de Garbage Collector em alta taxa de frames:** alocar novos arrays de imagem/tensor e strings a 15–30 FPS por câmera gera pausas de GC (Gen2/LOH) e *tail latency* (P99 imprevisível).
4. **Perda de auditoria em queda de energia/rede:** soluções *in-memory* perdem eventos de passagem se o equipamento reiniciar sem conectividade.

## 2. Como o GateSight Resolve

- **Single-Node Edge (.NET 10):** 1 único processo enxuto rodando localmente na cancela — sem microsserviços, sem Redis/RabbitMQ/PostgreSQL na borda.
- **Visão Computacional Embarcada (ONNX Runtime):** detecção de placa + OCR locais com *session pooling*, *warm-up* no startup e **gerador sintético determinístico** de frames para testes, benchmarks e CI sem câmera física.
- **Hot Path Low-GC (`Span<T>` & `ArrayPool<T>`):** pré-processamento com buffers reaproveitados e normalização/correção posicional de placas **Mercosul (`AAA0A00`) e padrão antigo (`AAA0000`)** com alocação mínima comprovada via **BenchmarkDotNet**.
- **Consenso Multi-Frame + Anti-Passback:** janela temporal deslizante (3–5 frames) com votação ponderada por confiança antes de acionar a cancela, combinada com *cooldown* por placa para impedir múltiplos acionamentos para o mesmo veículo.
- **Offline-First Real (L1 `FrozenDictionary` + SQLite `WAL`):** decisões de acesso em nanosegundos em memória (swap atômico, zero lock) + persistência durável em disco (`SQLite WAL` + outbox local) com drenagem idempotente e *exponential backoff* quando a rede retornar.
- **Integração Opcional com o `ParkMesh`:** 100% independente em execução isolada, mas capaz de encaminhar eventos `VehicleAdmitted` diretamente para `POST /api/parking/allocations` do `ParkMesh` quando online.
- **Simulador Visual Leve (`web/`):** console HTML5/Canvas zero-build via SSE para acompanhar frames, *bounding boxes*, consenso OCR, estado da cancela, simulação de queda de rede e P50/P95/P99 por etapa ao vivo.

---

## 3. Visão Rápida do Fluxo

```mermaid
flowchart LR
    Cam["Câmera / Simulador"] --> Pre["Preprocess (ArrayPool/Span)"]
    Pre --> Onnx["ONNX Runtime (Detect + OCR)"]
    Onnx --> Norm["Mercosul Normalizer + Consenso Multi-Frame"]
    Norm --> Policy["Policy Engine (L1 FrozenDictionary + Anti-Passback)"]
    Policy --> Barrier["Atuador Cancela + SSE Console"]
    Policy --> Wal["SQLite WAL (Passages + Outbox)"]
    Wal --> Sync["OutboxSyncWorker (Backoff + Idempotency)"]
    Sync -. "Opcional (quando online)" .-> ParkMesh["ParkMesh API / Sink Local"]
```

---

## 4. Índice de Documentação

Toda a especificação de engenharia está organizada na pasta `docs/`:

| Documento | Conteúdo |
| :--- | :--- |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Arquitetura de borda, estrutura da `GateSight.sln`, dependências entre camadas, modelo de concorrência e *guardrails* contra overengineering. |
| [docs/DOMAIN-AND-PIPELINE.md](docs/DOMAIN-AND-PIPELINE.md) | Regras de placas Mercosul/Antiga, tabela de correção posicional de OCR, algoritmo de consenso multi-frame, anti-passback e orçamento sub-50ms por etapa. |
| [docs/STORAGE-AND-OFFLINE-SYNC.md](docs/STORAGE-AND-OFFLINE-SYNC.md) | Schema SQLite `WAL` completo, swap atômico do cache L1 (`FrozenDictionary`), `OutboxSyncWorker`, simulação de queda de rede e matriz de falhas. |
| [docs/API-CONTRACTS-AND-INTEGRATION.md](docs/API-CONTRACTS-AND-INTEGRATION.md) | Contratos REST (Minimal APIs + RFC 9457), catálogo de eventos SSE, adaptador opcional para o `ParkMesh` e especificação do simulador visual `web/`. |
| [docs/ADRS.md](docs/ADRS.md) | 7 Architectural Decision Records (`ADR-001` a `ADR-007`) com contexto, alternativas descartadas e trade-offs explícitos. |
| [docs/ROADMAP-AND-TESTING.md](docs/ROADMAP-AND-TESTING.md) | Plano de execução em 3 fases, pacotes NuGet, estratégia de testes (unitários, integração, falhas e BenchmarkDotNet) e catálogo de métricas OpenTelemetry. |

---

## 5. Como Começar a Implementação

O projeto segue um roadmap enxuto de **3 fases incrementais** detalhado em [docs/ROADMAP-AND-TESTING.md](docs/ROADMAP-AND-TESTING.md):

1. **Fase 1 — Domínio Low-GC, Consenso & Benchmarks:** `GateSight.sln`, normalizador Mercosul (`ReadOnlySpan<char>`), consenso multi-frame, anti-passback, cache L1 `FrozenDictionary`, testes unitários e `BenchmarkDotNet`.
2. **Fase 2 — Inferência ONNX Runtime + SQLite WAL Offline-First:** pipeline ONNX (*session pooling*, *warm-up*, `ArrayPool<T>`), gerador sintético determinístico, SQLite `WAL` + outbox local, `OutboxSyncWorker` e testes de integração com queda/recuperação de rede.
3. **Fase 3 — Edge API, Simulador Visual (`web/`) & Integração Opcional `ParkMesh`:** Minimal APIs, stream SSE, console visual leve zero-build, adaptador `ParkMesh` e métricas OpenTelemetry/Prometheus.
