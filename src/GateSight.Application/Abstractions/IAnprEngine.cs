using System.Buffers;
using GateSight.Domain.Consensus;

namespace GateSight.Application.Abstractions;

public sealed record FrameEnvelope(
    string GateId,
    byte[] Rgb24Pixels,
    int Width,
    int Height,
    DateTimeOffset CapturedAtUtc,
    int FrameIndex = 0,
    string? SyntheticHintPlate = null,
    bool InjectBlur = false,
    bool InjectOcrConfusion = false,
    string? ImageDataUrl = null,
    bool IsPooledBuffer = false)
{
    public void ReleaseBuffer()
    {
        if (IsPooledBuffer && Rgb24Pixels.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(Rgb24Pixels);
        }
    }
}

public sealed record AnprInferenceResult(
    bool PlateDetected,
    string RawOcrText,
    double RawConfidence,
    BoundingBox BoundingBox,
    double PreprocessMs,
    double DetectMs,
    double OcrMs,
    string ProviderName);

public interface IAnprEngine
{
    string ProviderName { get; }
    bool IsWarmedUp { get; }

    Task WarmupAsync(CancellationToken cancellationToken = default);
    ValueTask<AnprInferenceResult> ProcessFrameAsync(FrameEnvelope frame, CancellationToken cancellationToken = default);
}
