# GateSight — Domain Rules, ANPR Pipeline & Sub-50ms Budget

Specification of Brazilian license plate normalization, positional OCR correction, multi-frame consensus, anti-passback protection, and per-stage latency budgets.

---

## 1. License Plate Normalization & Positional OCR Correction (`MercosulPlateNormalizer`)

Brazilian barriers must recognize two official 7-character formats simultaneously:

| Format | Positional Pattern | Example | Structural Regex |
| :--- | :--- | :--- | :--- |
| **Mercosul** | `L L L N L N N` | `ABC1D23` | `^[A-Z]{3}[0-9][A-Z][0-9]{2}$` |
| **Legacy (Gray)** | `L L L N N N N` | `ABC1234` | `^[A-Z]{3}[0-9]{4}$` |

> `L` = ASCII letter (`A-Z`), `N` = ASCII digit (`0-9`).

### Positional OCR Correction Table

Because indices **0, 1, 2** are always letters and indices **3, 5, 6** are always digits in both standards, deterministic OCR confusions are corrected strictly by position:

| Position | Expected Type | Deterministic Correction Mapping |
| :---: | :---: | :--- |
| `0, 1, 2` | **Always Letter (`A-Z`)** | `0 → O`, `1 → I`, `2 → Z`, `4 → A`, `5 → S`, `6 → G`, `8 → B` |
| `3, 5, 6` | **Always Digit (`0-9`)** | `O/Q/D → 0`, `I/L → 1`, `Z → 2`, `A → 4`, `S → 5`, `G → 6`, `T → 7`, `B → 8` |
| `4` | **Letter (Mercosul) or Digit (Legacy)** | Never altered — this position uniquely determines `PlateFormat.Mercosul` vs `PlateFormat.Legacy`. |

### Confidence Penalty & Low-GC Discipline

Each corrected character applies a linear confidence penalty:

```text
adjustedConfidence = clampedRawConfidence * (1.0 - 0.03 * correctionCount)
```

- Inputs requiring more than `DefaultMaxCorrections` (`2`) corrections are rejected to prevent false positives on heavily degraded frames.
- `MercosulPlateNormalizer` strips whitespace, hyphens, and punctuation over `ReadOnlySpan<char>` using `stackalloc char[7]`, allocating **0 B** for invalid inputs and **0 B** when called via `TryNormalize` into a caller-supplied `Span<char>`.

---

## 2. Multi-Frame Consensus (`MultiFrameConsensusAggregator`)

A single blurry frame must not prematurely open or block a barrier. Observations arriving within a sliding temporal window are aggregated per `GateId`.

### Default Parameters (`ConsensusOptions`)

| Parameter | Default | Description |
| :--- | :---: | :--- |
| `WindowDurationMs` | `450` | Active sliding window duration. |
| `MinVotesRequired` | `3` | Minimum agreeing frames required for standard quorum. |
| `MinFrameConfidence` | `0.65` | Minimum `AdjustedConfidence` to participate in voting. |
| `MinWeightedScore` | `2.40` | Minimum cumulative confidence score for the winning candidate. |
| `FastTrackConfidence` | `0.97` | Confidence threshold for early consensus closure. |
| `FastTrackMinVotes` | `2` | Consecutive high-confidence agreeing frames required to trigger fast-track. |

### Algorithm

1. **Sliding window eviction:** Remove observations older than `referenceNow - WindowDurationMs`.
2. **Noise filtering:** Invalid plates return `DroppedInvalid`; frames below `MinFrameConfidence` return `DroppedLowConfidence`.
3. **Fast-track check:** If the last `FastTrackMinVotes` consecutive entries match the same plate with confidence `>= FastTrackConfidence`, close consensus immediately (`IsFastTrack = true`).
4. **Weighted quorum & tie protection:** Aggregate votes and weighted score per plate. Consensus closes only when the top candidate meets both `MinVotesRequired` and `MinWeightedScore` **and** is not tied on score and votes with a runner-up.
5. **Post-consensus reset:** Clear the active window for `GateId` so residual frames do not bleed into the next vehicle.

---

## 3. Decision Engine & Anti-Passback (`GateDecisionEngine`)

```mermaid
stateDiagram-v2
    [*] --> CheckAntiPassback: Consensus reached
    CheckAntiPassback --> DebounceIgnored: Same (GateId, Plate) within 15s cooldown
    CheckAntiPassback --> LookupL1Cache: Outside cooldown
    LookupL1Cache --> DenyBlacklisted: Active Blacklisted policy
    LookupL1Cache --> Allow: Active Authorized / Vip policy
    LookupL1Cache --> CheckUnknownOrExpired: Missing or expired policy
    CheckUnknownOrExpired --> Allow: GateMode == OpenVisitorAllowed
    CheckUnknownOrExpired --> DenyUnknown: GateMode == StrictWhitelistOnly
    Allow --> RecordCooldown: Open barrier + commit SQLite WAL + enqueue VehicleAdmitted
    DenyBlacklisted --> RecordAudit: Keep closed + commit SQLite WAL + enqueue VehicleDenied
    DenyUnknown --> RecordAudit: Keep closed + commit SQLite WAL + enqueue VehicleDenied
```

### Decision Outcomes (`DecisionOutcome`)

| Outcome | Opens Barrier | Persists Passage | Enqueues Outbox | Records Cooldown |
| :--- | :---: | :---: | :---: | :---: |
| `Allow` | Yes | Yes | Yes (`VehicleAdmitted`) | Yes (15s) |
| `DenyBlacklisted` | No | Yes | Yes (`VehicleDenied`) | No |
| `DenyUnknown` | No | Yes | Yes (`VehicleDenied`) | No |
| `DebounceIgnored` | No | No | No | Keeps active |
| `LowConfidenceHold` | No | No | No | No |

---

## 4. Inference Modes (`OnnxAnprEngine` & `DeterministicAnprEngine`)

- **ONNX Runtime Mode (`Provider = "Onnx"` or `"Auto"` with local `.onnx` files):** Uses `OnnxSessionPool` (`ORT_ENABLE_ALL`, `ORT_SEQUENTIAL`), `OnnxWarmupHostedService`, `RgbToTensorPreprocessor` (`ArrayPool<float>`), in-place `NonMaxSuppression` (`Span<Detection>`), and `CtcGreedyDecoder`.
- **Deterministic Synthetic Mode (`Provider = "Synthetic"` or `"Auto"` fallback):** Renders realistic Mercosul plates in memory (`SyntheticPlateFrameGenerator` + zero-dependency `Rgb24PngEncoder`), runs the identical `RgbToTensorPreprocessor` and `NonMaxSuppression` pipeline, and supports controlled blur and OCR confusion injection for deterministic testing, demos, and CI.

---

## 5. Sub-50ms Latency Budget (Per Stage)

Every stage is timed individually using `Stopwatch.GetTimestamp()` and exposed via OpenTelemetry (`gatesight.pipeline.stage_duration_ms`):

| Stage | P95 Target | Allocation Discipline |
| :--- | :---: | :--- |
| **1. Preprocess / ROI Resize** | `< 4 ms` | Pooled `float[]` (`ArrayPool<float>`) + `stackalloc int[]` X-offsets |
| **2. Plate Detection (ONNX INT8 320×320)** | `< 22 ms` | Reused ONNX arena + in-place `Span<Detection>` NMS (`0 B`) |
| **3. Plate OCR (Crop 128×64)** | `< 14 ms` | Pooled logit buffer + `stackalloc` CTC decoder |
| **4. Mercosul Normalizer + Consensus** | `< 0.2 ms` | `0 B` on invalid/span paths, `40 B` on valid string (~`0.00032 ms` measured) |
| **5. Policy Lookup + Anti-Passback** | `< 0.1 ms` | `0 B` lock-free `FrozenDictionary` (~`0.00012 ms` measured) |
| **6. SQLite WAL Commit** | `< 4 ms` | Dedicated WAL writer connection (`synchronous=NORMAL`) |
| **Total Edge End-to-End (P95)** | **`< 45 ms`** | ~5 ms headroom beneath the 50 ms ceiling |
