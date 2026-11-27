namespace GateSight.Inference.Onnx;

public sealed record OnnxInferenceOptions
{
    public string Provider { get; init; } = "Auto";
    public string DetectorModelPath { get; init; } = "models/plate-detector.onnx";
    public string OcrModelPath { get; init; } = "models/plate-ocr.onnx";
    public int DetectorInputWidth { get; init; } = 320;
    public int DetectorInputHeight { get; init; } = 320;
    public int OcrInputWidth { get; init; } = 128;
    public int OcrInputHeight { get; init; } = 64;
    public int SessionPoolSize { get; init; } = 2;
    public int IntraOpNumThreads { get; init; } = 2;
    public float ConfidenceThreshold { get; init; } = 0.45f;
    public float IouThreshold { get; init; } = 0.45f;
    public string OcrAlphabet { get; init; } = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public int WarmupIterations { get; init; } = 3;

    public bool HasLocalModels =>
        File.Exists(DetectorModelPath) && File.Exists(OcrModelPath);
}
