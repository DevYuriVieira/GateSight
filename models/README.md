# ONNX Models Directory

GateSight automatically starts in **Synthetic** mode when no `.onnx` files are present in this folder, exercising the full preprocessing (`ArrayPool<float>` / `Span<byte>`), NMS (`Span<Detection>`), Mercosul normalizer, multi-frame consensus, policy engine, and SQLite WAL outbox pipeline out of the box.

## Plugging Real ONNX Models

Place your quantized CPU-friendly models here and set `"Inference:Provider": "Auto"` (default) or `"Onnx"` in `src/GateSight.Edge.Api/appsettings.json`:

1. `models/plate-detector.onnx` — Plate ROI detector accepting NCHW float tensor `[1, 3, 320, 320]` normalized `[0..1]` and emitting `[1, N, 5+]` box rows `[cx, cy, w, h, confidence, ...]`.
2. `models/plate-ocr.onnx` — CTC plate OCR model accepting NCHW float tensor `[1, 3, 64, 128]` normalized `[0..1]` and emitting `[1, T, C]` logits matching `Inference:OcrAlphabet` (index `0` = CTC blank).

Large `.onnx` binaries are git-ignored by default.
