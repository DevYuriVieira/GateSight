# GateSight — Architectural Decision Records (ADRs)

Registro conciso das principais decisões de engenharia do `GateSight`, seus trade-offs e as alternativas descartadas.

---

## ADR-001: Processo Único de Borda (*Single-Node Edge*) em vez de Microsserviços

- **Status:** Accepted
- **Contexto:** Uma cancela autônoma tem orçamento de resposta inferior a 50 ms e opera em hardware local sujeito a oscilações de rede.
- **Decisão:** Implementar o `GateSight` como um único processo executável `.NET 10` (`GateSight.Edge.Api`) com módulos internos bem isolados (`Domain`, `Application`, `Inference`, `Storage`).
- **Alternativas Descartadas:**
  - *Microsserviço de visão em Python (FastAPI) + serviço de decisão em C# via HTTP/gRPC:* adiciona serialização de imagem em rede local, dobra o gerenciamento operacional e dificulta o orçamento sub-50ms.
  - *Broker externo (RabbitMQ/Kafka) na cancela:* complexidade e consumo de RAM incompatíveis com um nó de borda enxuto.
- **Consequências:**
  - (+) Latência determinística, deploy com 1 comando e zero dependência de containers externos para rodar o core.
  - (-) Escalabilidade horizontal é por cancela (1 instância por pista/gate), não por pool centralizado de inferência GPU — o que corresponde ao cenário real de *Edge*.

---

## ADR-002: SQLite em Disco com `WAL` em vez de SQLite `:memory:`

- **Status:** Accepted
- **Contexto:** A cancela precisa continuar operando e registrando passagens quando a conexão com o servidor central cai.
- **Decisão:** Persistir políticas locais, passagens e outbox em **SQLite em disco** com `PRAGMA journal_mode=WAL` e `synchronous=NORMAL`.
- **Alternativas Descartadas:**
  - *SQLite `:memory:` ou fila em memória:* qualquer reinício ou queda de energia perde eventos ainda não sincronizados.
  - *PostgreSQL local na cancela:* peso operacional desnecessário para um único nó embarcado.
- **Consequências:**
  - (+) Sobrevive a reinícios durante períodos offline, com leitores concorrentes sem bloquear gravações.
  - (-) Exige cuidado com `busy_timeout` e transações curtas para manter o commit abaixo de ~4 ms.

---

## ADR-003: `FrozenDictionary` com Swap Atômico para Cache L1 de Políticas

- **Status:** Accepted
- **Contexto:** O hot path de decisão consulta permissões da placa a cada passagem e não pode sofrer contenção de locks nem round-trip em disco.
- **Decisão:** Manter o snapshot ativo de `PlatePolicy` em um `FrozenDictionary<string, PlatePolicy>` lido com `Volatile.Read` e substituído integralmente via `Interlocked.Exchange` quando houver atualização.
- **Alternativas Descartadas:**
  - *Consultar SQLite a cada frame:* adiciona I/O evitável no caminho crítico.
  - *`ConcurrentDictionary` mutável:* lookup mais lento que `FrozenDictionary` para conjuntos predominantemente de leitura (99,9% reads vs 0,1% writes).
- **Consequências:**
  - (+) Leituras *lock-free* em nanosegundos e sem alocação.
  - (-) Atualizações em lote reconstroem o dicionário em background (aceitável para dezenas de milhares de placas, levando poucos milissegundos fora do hot path).

---

## ADR-004: Consenso Multi-Frame + Correção Posicional Mercosul

- **Status:** Accepted
- **Contexto:** Inferência em frame único produz falso-negativos sob desfoque de movimento, reflexo ou confusão de caracteres (`O↔0`, `B↔8`).
- **Decisão:** Combinar normalização posicional estrita para `Mercosul (LLLNLNN)` / `Legacy (LLLNNNN)` em `ReadOnlySpan<char>` com um agregador de votação ponderada por confiança em janela deslizante (~450 ms) e *fast-track* para 2 leituras com alta confiança (`>= 0.97`).
- **Consequências:**
  - (+) Reduz drasticamente erros por frame isolado e demonstra domínio de regras reais de ANPR no Brasil.
  - (-) Adiciona ~120–200 ms de janela temporal quando a câmera está em movimento — o que é o comportamento esperado na física de uma cancela (enquanto cada frame individual continua sendo processado em `< 50 ms`).

---

## ADR-005: ONNX Runtime Embarcado com Modo Sintético Determinístico

- **Status:** Accepted
- **Contexto:** Repositórios de portfólio com modelos de IA pesados costumam quebrar em máquinas sem GPU ou falhar no CI por falta de pesos binários no Git.
- **Decisão:** Suportar inferência real via `Microsoft.ML.OnnxRuntime` (com *session pooling*, *warm-up* e modelos plugáveis em `models/`) **e** fornecer um gerador sintético determinístico de frames de placas + motor determinístico como modo padrão imediato quando não houver `.onnx` local.
- **Consequências:**
  - (+) Qualquer avaliador ou pipeline de CI clona o repositório, executa `dotnet test` e `dotnet run` e vê o pipeline completo funcionando em segundos.
  - (+) A arquitetura e o código de pré/pós-processamento (`ArrayPool`, `Span`, NMS, CTC) permanecem 100% reais e testáveis com modelos ONNX reais.

---

## ADR-006: Hot Path Low-GC Validado com BenchmarkDotNet

- **Status:** Accepted
- **Contexto:** Afirmar "baixa latência" sem evidência mensurável enfraquece a credibilidade técnica.
- **Decisão:** Usar `ArrayPool<T>`, `Span<T>`, `stackalloc` e `Stopwatch.GetTimestamp()` no hot path e incluir o projeto `GateSight.Benchmarks` (BenchmarkDotNet com `[MemoryDiagnoser]`) medindo tempo e bytes alocados no normalizador, consenso, pré-processador e motor de decisão.
- **Consequências:**
  - (+) Dados empíricos reais (P50/P95/P99 e `Allocated Bytes`) publicáveis no `README.md`.
  - (-) Código do hot path exige disciplina extra (devolver buffers alugados sempre em `finally`, evitar closures/LINQ dentro do loop de frame).

---

## ADR-007: Integração Opcional com `ParkMesh` via Adaptador do Outbox

- **Status:** Accepted
- **Contexto:** `GateSight` e `ParkMesh` formam uma dupla complementar (Edge ANPR → Core Routing), mas devem permanecer repositórios e produtos independentes.
- **Decisão:** Expor a interface `ISyncTarget` no `OutboxSyncWorker` com duas implementações: `LocalSinkTarget` (padrão standalone) e `ParkMeshAllocationSyncTarget` (habilitada por configuração, traduzindo `VehicleAdmitted` para `POST /api/parking/allocations` com idempotência).
- **Consequências:**
  - (+) Zero acoplamento de código ou build entre os dois repositórios.
  - (+) Permite demonstrar o fluxo completo "placa lida na cancela → rota A* acendendo no mapa do ParkMesh" em poucos minutos de configuração.
