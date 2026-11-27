using System.Diagnostics;
using GateSight.Application.Abstractions;
using GateSight.Domain.Consensus;
using GateSight.Inference.Postprocessing;
using GateSight.Inference.Preprocessing;

namespace GateSight.Inference.Synthetic;

public sealed class DeterministicAnprEngine : IAnprEngine
{
    private const int DetectorWidth = 320;
    private const int DetectorHeight = 320;
    private const int OcrWidth = 128;
    private const int OcrHeight = 64;

    private int _isWarmedUp;

    public string ProviderName => "Synthetic";
    public bool IsWarmedUp => Volatile.Read(ref _isWarmedUp) == 1;

    public Task WarmupAsync(CancellationToken cancellationToken = default)
    {
        var generator = new SyntheticPlateFrameGenerator();
        var dummy = generator.GenerateFrame("WARMUP", "ABC1D23", DateTimeOffset.UtcNow);

        for (var i = 0; i < 3; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var det = RgbToTensorPreprocessor.RentAndConvert(
                dummy.Rgb24Pixels,
                dummy.Width,
                dummy.Height,
                DetectorWidth,
                DetectorHeight);
            using var ocr = RgbToTensorPreprocessor.RentAndConvert(
                dummy.Rgb24Pixels,
                dummy.Width,
                dummy.Height,
                OcrWidth,
                OcrHeight,
                SyntheticPlateFrameGenerator.DefaultPlateRoi);
        }

        Volatile.Write(ref _isWarmedUp, 1);
        return Task.CompletedTask;
    }

    public ValueTask<AnprInferenceResult> ProcessFrameAsync(
        FrameEnvelope frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        // Execute the real ArrayPool/Span preprocessing path so latency and GC behavior remain representative.
        var preStart = Stopwatch.GetTimestamp();
        using var detTensor = RgbToTensorPreprocessor.RentAndConvert(
            frame.Rgb24Pixels,
            frame.Width,
            frame.Height,
            DetectorWidth,
            DetectorHeight);
        var preprocessMs = Stopwatch.GetElapsedTime(preStart).TotalMilliseconds;

        var detStart = Stopwatch.GetTimestamp();
        Span<Detection> candidates = stackalloc Detection[2];
        var baseRoi = SyntheticPlateFrameGenerator.DefaultPlateRoi;
        candidates[0] = new Detection(baseRoi, frame.InjectBlur ? 0.78f : 0.96f, 0);
        candidates[1] = new Detection(
            new BoundingBox(baseRoi.X + 0.01f, baseRoi.Y + 0.01f, baseRoi.Width, baseRoi.Height),
            0.71f,
            0);

        var kept = NonMaxSuppression.FilterInPlace(candidates, iouThreshold: 0.45f, minConfidence: 0.45f);
        var detectMs = Stopwatch.GetElapsedTime(detStart).TotalMilliseconds;

        if (kept == 0 || string.IsNullOrWhiteSpace(frame.SyntheticHintPlate))
        {
            return ValueTask.FromResult(new AnprInferenceResult(
                PlateDetected: false,
                RawOcrText: string.Empty,
                RawConfidence: 0.0,
                BoundingBox: default,
                PreprocessMs: preprocessMs,
                DetectMs: detectMs,
                OcrMs: 0.0,
                ProviderName: ProviderName));
        }

        var ocrPreStart = Stopwatch.GetTimestamp();
        using var ocrTensor = RgbToTensorPreprocessor.RentAndConvert(
            frame.Rgb24Pixels,
            frame.Width,
            frame.Height,
            OcrWidth,
            OcrHeight,
            candidates[0].Box);
        preprocessMs += Stopwatch.GetElapsedTime(ocrPreStart).TotalMilliseconds;

        var ocrStart = Stopwatch.GetTimestamp();
        var (rawText, rawConfidence) = SynthesizeOcrRead(
            frame.SyntheticHintPlate,
            frame.InjectBlur,
            frame.InjectOcrConfusion,
            frame.FrameIndex);
        var ocrMs = Stopwatch.GetElapsedTime(ocrStart).TotalMilliseconds;

        return ValueTask.FromResult(new AnprInferenceResult(
            PlateDetected: true,
            RawOcrText: rawText,
            RawConfidence: rawConfidence,
            BoundingBox: candidates[0].Box,
            PreprocessMs: preprocessMs,
            DetectMs: detectMs,
            OcrMs: ocrMs,
            ProviderName: ProviderName));
    }

    private static (string RawOcr, double Confidence) SynthesizeOcrRead(
        string hintPlate,
        bool injectBlur,
        bool injectOcrConfusion,
        int frameIndex)
    {
        Span<char> chars = stackalloc char[hintPlate.Length];
        var len = 0;
        for (var i = 0; i < hintPlate.Length; i++)
        {
            var c = char.ToUpperInvariant(hintPlate[i]);
            if (char.IsLetterOrDigit(c))
            {
                chars[len++] = c;
            }
        }

        var clean = chars[..len];
        if (len != 7)
        {
            return (hintPlate, 0.50);
        }

        if (injectBlur)
        {
            // Simulate a motion-blurred frame misreading the final digit with degraded confidence.
            clean[6] = clean[6] == '8' ? '3' : '8';
            return (new string(clean), 0.71);
        }

        if (injectOcrConfusion)
        {
            ApplyDeterministicConfusion(clean);
            return (new string(clean), 0.89);
        }

        var confidence = frameIndex switch
        {
            0 => 0.91,
            1 => 0.92,
            2 => 0.94,
            _ => 0.93
        };

        return (new string(clean), confidence);
    }

    private static void ApplyDeterministicConfusion(Span<char> plate)
    {
        for (var i = 0; i <= 2; i++)
        {
            var confused = plate[i] switch
            {
                'B' => '8',
                'O' => '0',
                'I' => '1',
                'S' => '5',
                'Z' => '2',
                'A' => '4',
                'G' => '6',
                _ => '\0'
            };

            if (confused != '\0')
            {
                plate[i] = confused;
                return;
            }
        }

        ReadOnlySpan<int> digitIndices = [3, 5, 6];
        foreach (var idx in digitIndices)
        {
            var confused = plate[idx] switch
            {
                '0' => 'O',
                '1' => 'I',
                '2' => 'Z',
                '4' => 'A',
                '5' => 'S',
                '6' => 'G',
                '7' => 'T',
                '8' => 'B',
                _ => '\0'
            };

            if (confused != '\0')
            {
                plate[idx] = confused;
                return;
            }
        }
    }
}
