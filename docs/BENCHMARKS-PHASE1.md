# GateSight — Relatório Inicial de Benchmarks (Fase 1)

Medições empíricas reais obtidas via **BenchmarkDotNet v0.14.0** com `[MemoryDiagnoser]` no projeto `tests/GateSight.Benchmarks`.

## Ambiente de Execução

- **OS:** Windows 11 (`10.0.26200.9974`)
- **SDK:** `.NET SDK 10.0.303`
- **Runtime:** `.NET 10.0.11 (10.0.1126.37416), X64 RyuJIT AVX2`
- **GC:** `Concurrent Workstation`
- **Job:** `ShortRun (IterationCount=3, LaunchCount=1, WarmupCount=3)`
- **Políticas carregadas no Cache L1 (`FrozenPolicyCache`):** `10.000` placas

### Comando para Reprodução

```bash
dotnet run --project tests/GateSight.Benchmarks/GateSight.Benchmarks.csproj -c Release -- --filter * --job short --exporters markdown
```

---

## Resultados (`HotPathBenchmarks`)

| Benchmark | Mean | Error | StdDev | Gen0 | Allocated |
| :--- | ---: | ---: | ---: | ---: | ---: |
| `Normalizer: Invalid noise (target: 0 B)` | **8.293 ns** | 0.5758 ns | 0.0316 ns | — | **0 B** |
| `Normalizer: Invalid short (target: 0 B)` | **3.147 ns** | 0.9744 ns | 0.0534 ns | — | **0 B** |
| `Normalizer: Valid Mercosul clean` | **16.598 ns** | 1.7673 ns | 0.0969 ns | 0.0063 | **40 B** |
| `Normalizer: Valid Mercosul + OCR correction` | **23.483 ns** | 7.7227 ns | 0.4233 ns | 0.0063 | **40 B** |
| `Normalizer: Valid Legacy clean` | **15.880 ns** | 2.4853 ns | 0.1362 ns | 0.0063 | **40 B** |
| `Normalizer Span TryNormalize (target: 0 B)` | **12.474 ns** | 2.7562 ns | 0.1511 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, string hit, 0 B)` | **4.648 ns** | 1.8856 ns | 0.1034 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span hit, 0 B)` | **11.458 ns** | 1.8901 ns | 0.1036 ns | — | **0 B** |
| `L1 FrozenPolicyCache lookup (10k policies, Span miss, 0 B)` | **12.173 ns** | 3.1984 ns | 0.1753 ns | — | **0 B** |
| `Hot Path: Span Normalize + L1 Policy Lookup (0 B)` | **22.051 ns** | 7.8637 ns | 0.4310 ns | — | **0 B** |
| `GateDecisionEngine: Evaluate authorized plate` | **123.751 ns** | 139.4643 ns | 7.6445 ns | 0.0203 | **128 B** |
| `Consensus: 3-frame weighted quorum cycle` | **320.200 ns** | 168.7302 ns | 9.2487 ns | 0.0610 | **384 B** |

---

## Validação contra o Orçamento da Fase 1

- **Placas inválidas / ruído:** **0 B** alocados em ~**3.1–8.3 ns** (meta: `0 B`).
- **Normalização + correção OCR + lookup L1 (`ReadOnlySpan<char>` sobre 10k placas):** **22.05 ns** com **0 B** alocados (meta: sub-microssegundo e `0 B`).
- **Normalização retornando `string` (`Normalize`):** **15.9–23.5 ns** alocando apenas **40 B** (a própria `string` de 7 chars; meta: `< 64 B`).
- **Ciclo completo de consenso (3 frames) + decisão (`GateDecisionEngine`):** **~444 ns (~0.00044 ms)** combinados, muito abaixo da meta combinada de `< 0.3 ms` definida em [docs/DOMAIN-AND-PIPELINE.md](DOMAIN-AND-PIPELINE.md).
