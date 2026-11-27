# GateSight — Domínio, Pipeline ANPR & Orçamento Sub-50ms

Este documento especifica todas as regras de domínio, o algoritmo de correção posicional Mercosul, o consenso multi-frame, o anti-passback e o orçamento de latência por etapa.

---

## 1. Normalização e Correção Posicional de Placas (`MercosulPlateNormalizer`)

No Brasil, uma cancela precisa lidar simultaneamente com dois formatos oficiais de 7 caracteres (sem hífen):

| Formato | Padrão Posicional | Exemplo | Regex Estrutural |
| :--- | :--- | :--- | :--- |
| **Mercosul** | `L L L N L N N` | `ABC1D23` | `^[A-Z]{3}[0-9][A-Z][0-9]{2}$` |
| **Padrão Antigo (Cinza)** | `L L L N N N N` | `ABC1234` | `^[A-Z]{3}[0-9]{4}$` |

> `L` = letra ASCII (`A-Z`), `N` = dígito ASCII (`0-9`).

### Por que a correção posicional importa no OCR?

Em placas reais (sujeira, parafuso no caractere, ângulo oblíquo ou reflexo do farol), modelos de OCR frequentemente confundem caracteres visualmente parecidos: `O` com `0`, `I` com `1`, `B` com `8`, `S` com `5`, `Z` com `2`, `G` com `6`.

Como as posições **0, 1, 2** são **sempre letras** e as posições **3, 5, 6** são **sempre dígitos** em **ambos** os formatos, o normalizador corrige erros determinísticos com base na posição esperada — sem precisar de heurísticas mágicas:

| Posição | Tipo Esperado | Tabela de Correção Automática |
| :---: | :---: | :--- |
| `0, 1, 2` | **Sempre Letra (`A-Z`)** | `0 → O`, `1 → I`, `2 → Z`, `4 → A`, `5 → S`, `6 → G`, `8 → B` |
| `3, 5, 6` | **Sempre Dígito (`0-9`)** | `O/Q/D → 0`, `I/L → 1`, `Z → 2`, `A → 4`, `S → 5`, `G → 6`, `T → 7`, `B → 8` |
| `4` | **Letra (Mercosul) ou Dígito (Antiga)** | Mantém o caractere lido se já for válido (`A-Z` ou `0-9`), pois essa posição define o formato (`Mercosul` vs `Legacy`). |

### Penalidade de Confiança por Correção

Cada caractere que precisou ser corrigido reduz levemente a confiança ajustada da leitura para evitar falsos positivos em placas muito degradadas:

```text
adjustedConfidence = rawConfidence * (1.0 - 0.03 * correctionCount)
```

- Se `correctionCount > 2`, a leitura é considerada de baixa confiabilidade (ou rejeitada caso `adjustedConfidence < MinFrameConfidence`).
- **Regra Low-GC:** o método público opera sobre `ReadOnlySpan<char>` com `stackalloc char[7]` interno, removendo espaços, hífens e símbolos antes da validação — alocando apenas a `string` final se a placa for válida (e **0 bytes** para leituras inválidas/ruído).

```csharp
public readonly record struct PlateNormalizationResult(
    bool IsValid,
    string? NormalizedPlate,
    PlateFormat Format,
    int CorrectionCount,
    double AdjustedConfidence);
```

---

## 2. Consenso Multi-Frame (`MultiFrameConsensusAggregator`)

Um único frame não deve abrir nem negar uma cancela imediatamente (exceto em modo *single-frame* explícito de teste). Quando um veículo se aproxima do laço indutivo, a câmera captura uma sequência de frames em 200–500 ms.

### Parâmetros Configuráveis (`ConsensusOptions`)

| Parâmetro | Valor Padrão | Significado |
| :--- | :---: | :--- |
| `WindowDurationMs` | `450` | Janela deslizante para manter observações ativas da mesma cancela. |
| `MinVotesRequired` | `3` | Número mínimo de frames concordando com a mesma placa. |
| `MinFrameConfidence` | `0.65` | Confiança mínima para um frame entrar na votação. |
| `MinWeightedScore` | `2.40` | Soma mínima de `AdjustedConfidence` dos votos da placa vencedora (ex.: 3 frames com média ≥ 0.80). |
| `FastTrackConfidence` | `0.97` | Se 2 frames consecutivos atingirem `>= 0.97` com a mesma placa, fecha o consenso antecipadamente (reduz latência percebida). |

### Algoritmo de Votação Ponderada

Para cada nova `FrameObservation(GateId, Plate, AdjustedConfidence, BoundingBox, TimestampUtc)`:

1. **Descarte de expirados:** remove observações da fila da `GateId` com `TimestampUtc < now - WindowDurationMs`.
2. **Filtro de ruído:** se `!IsValid` ou `AdjustedConfidence < MinFrameConfidence`, ignora (emite telemetria `LowConfidenceFrameDropped`).
3. **Acúmulo por placa candidata:** soma `score[plate] += AdjustedConfidence` e `votes[plate] += 1`.
4. **Verificação de Quórum:**
   - **Fast-Track:** `votes[plate] >= 2` e últimos 2 frames com `AdjustedConfidence >= FastTrackConfidence` → **Consenso Atingido**.
   - **Quórum Padrão:** `votes[plate] >= MinVotesRequired` e `score[plate] >= MinWeightedScore` → **Consenso Atingido**.
   - Caso contrário → retorna `ConsensusStatus.Pending` (aguarda próximo frame).
5. **Limpeza pós-consenso:** limpa a janela ativa da `GateId` para que os frames residuais da mesma passagem não contaminem o próximo veículo.

### Exemplo Prático (Rajada com Frame Borrado)

| Frame | OCR Bruto | Normalizado | Confiança Ajustada | Estado do Consenso |
| :---: | :---: | :---: | :---: | :--- |
| #1 (`t=0ms`) | `ABC1D28` | `ABC1D28` | `0.71` | `Pending` (`ABC1D28`: 1 voto, score 0.71) |
| #2 (`t=60ms`) | `ABC-1D23` | `ABC1D23` | `0.91` | `Pending` (`ABC1D23`: 1 voto, score 0.91) |
| #3 (`t=120ms`) | `A8C1D23` | `ABC1D23` *(1 correção)* | `0.86` | `Pending` (`ABC1D23`: 2 votos, score 1.77) |
| #4 (`t=180ms`) | `ABC1D23` | `ABC1D23` | `0.94` | **`Reached` (`ABC1D23`, 3 votos, score 2.71)** |

Resultado: o frame borrado `#1` não bloqueia o motorista nem gera decisão errada.

---

## 3. Motor de Decisão & Anti-Passback (`GateDecisionEngine`)

Assim que o consenso fecha uma placa válida, o `GateDecisionEngine` avalia a decisão em memória (sem I/O de rede):

```mermaid
stateDiagram-v2
    [*] --> CheckAntiPassback: Placa consolidada
    CheckAntiPassback --> DebounceIgnored: Mesmo (GateId, Plate) dentro do Cooldown (15s)
    CheckAntiPassback --> LookupL1Cache: Fora do Cooldown
    LookupL1Cache --> DenyBlacklisted: Policy == Blacklisted
    LookupL1Cache --> Allow: Policy == Authorized / Subscriber / Vip
    LookupL1Cache --> CheckUnknownPolicy: Não encontrada no L1
    CheckUnknownPolicy --> Allow: GateMode == OpenVisitorAllowed
    CheckUnknownPolicy --> DenyUnknown: GateMode == StrictWhitelistOnly
    Allow --> RecordCooldown: Aciona cancela + grava SQLite WAL
    DenyBlacklisted --> RecordAudit: Mantém fechada + alerta + grava SQLite WAL
    DenyUnknown --> RecordAudit: Mantém fechada + grava SQLite WAL
```

### Decisões e Códigos de Motivo (`DecisionOutcome`)

| Outcome | Cancela Abre? | Grava em `gate_passages`? | Enfileira no Outbox? | Descrição |
| :--- | :---: | :---: | :---: | :--- |
| `Allow` | Sim | Sim | Sim (`VehicleAdmitted`) | Placa autorizada (mensalista/VIP/visitante liberado). |
| `DenyBlacklisted` | Não | Sim | Sim (`VehicleDenied`) | Placa na lista de bloqueio/alerta de segurança. |
| `DenyUnknown` | Não | Sim | Sim (`VehicleDenied`) | Placa não cadastrada em modo `StrictWhitelistOnly`. |
| `DebounceIgnored` | Não (já aberta) | Não | Não | Mesmo carro ainda passando pelo laço dentro do cooldown de 15s. |
| `LowConfidenceHold` | Não | Opcional (métrica) | Não | Janela expirou sem atingir quórum de confiança mínima. |

---

## 4. Pipeline ONNX Runtime & Modo Sintético Determinístico

Para que o `GateSight` combine **engenharia real de inferência ONNX** com **100% de reprodutibilidade no CI e em qualquer máquina**:

### Modo 1 — `OnnxAnprEngine` (Produção / Benchmark Real)
- Usa `Microsoft.ML.OnnxRuntime` com `SessionOptions`:
  - `GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL`
  - `ExecutionMode = ExecutionMode.ORT_SEQUENTIAL`
  - `IntraOpNumThreads` configurável (ex.: 2–4 threads para evitar oversubscription)
- **Warm-up obrigatório no startup (`OnnxWarmupHostedService`):** executa 3 inferências *dummy* antes do endpoint `/health/ready` retornar `200 OK`, eliminando o spike de JIT + alocação inicial de arena do ONNX Runtime no primeiro veículo real.
- **Pré-processamento sem alocação na LOH:** aluga buffer de tensor `float[]` via `ArrayPool<float>.Shared.Rent(3 * width * height)`, converte RGB/grayscale normalizado `[0..1]` em `Span<float>` e devolve no `finally`.
- **Pipeline em 2 estágios (ou modelo único plugável):**
  1. **Detector de ROI (ex.: YOLOv8n-plate quantizado INT8/FP16):** retorna *bounding box* + confiança com **NMS em `Span<Detection>`**.
  2. **OCR sobre o crop da placa (ex.: CRNN / LPRNet / fast-plate-ocr ONNX):** decodifica caracteres via *CTC Greedy Decoder* diretamente sobre `ReadOnlySpan<float>`.

### Modo 2 — `SyntheticPlateFrameGenerator` + `DeterministicAnprEngine` (Demo / CI / Testes de Carga)
- Gera frames reais em memória (imagem RGB/PNG com fundo de veículo + retângulo da placa Mercosul renderizado com fonte nítida, inclinação leve e ruído gaussiano/blur configurável).
- Quando nenhum arquivo `.onnx` externo estiver presente na pasta `models/`, o host sobe automaticamente em modo `Synthetic` (sinalizado claramente no `/health/ready` e no console visual), executando **exatamente o mesmo pipeline** (`Channel → Preprocess ArrayPool → Engine → MercosulNormalizer → MultiFrameConsensus → GateDecisionEngine → SQLite WAL → OutboxSync`).
- Quando os modelos `.onnx` estiverem presentes em `models/`, basta configurar `"Inference:Provider": "Onnx"` (ou detecção automática) para rodar inferência neural real.

---

## 5. Orçamento de Latência Sub-50ms (Por Etapa)

> [!IMPORTANT]
> Em CPU pura (mesmo com AVX2), o orçamento **sub-50ms** exige disciplina em cada etapa e resolução de entrada controlada (ex.: ROI `320×320` ou `416×416` com modelo quantizado INT8, não Full HD bruto). Por isso, o `GateSight` mede e expõe **cada etapa separadamente** via `Stopwatch.GetTimestamp()`.

| Etapa | Orçamento Alvo (P95) | Alocação Alvo | Observação Técnica |
| :--- | :---: | :---: | :--- |
| **1. Preprocess / ROI Resize** | `< 4 ms` | `0 B` heap (via `ArrayPool<float>`) | Crop + downscale direto para tensor reutilizado. |
| **2. ONNX Plate Detection** | `< 22 ms` | Controlada (arena ONNX reutilizada) | Modelo leve (`YOLOv8n` quantizado INT8, input `320×320`). |
| **3. ONNX Plate OCR** | `< 14 ms` | Controlada (crop pequeno ~`128×64`) | Executa somente sobre a ROI recortada. |
| **4. Mercosul Normalizer + Consenso** | `< 0.2 ms` | `0 B` em inválidos / `< 64 B` em válidos | `ReadOnlySpan<char>` + `stackalloc`. |
| **5. Policy Lookup + Anti-Passback** | `< 0.1 ms` | `0 B` | `FrozenDictionary` lock-free. |
| **6. SQLite WAL Commit (Local)** | `< 4 ms` | Baixa | `WAL` + `synchronous=NORMAL` em disco local SSD/NVMe. |
| **Total Edge End-to-End (P95)** | **`< 45 ms`** | **Baixíssima pressão de GC** | Margem de segurança de ~5 ms abaixo do teto de 50 ms. |
