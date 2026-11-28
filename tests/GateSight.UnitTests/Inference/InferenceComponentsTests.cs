using GateSight.Domain.Consensus;
using GateSight.Domain.Plates;
using GateSight.Inference.Postprocessing;
using GateSight.Inference.Preprocessing;
using GateSight.Inference.Synthetic;
using Xunit;

namespace GateSight.UnitTests.Inference;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class InferenceComponentsTests
{
    [Fact]
    public void RgbToTensorPreprocessor_ConvertsToNormalizedNchwAndSupportsRoiCrop()
    {
        var rgb = new byte[4 * 4 * 3];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var idx = ((y * 4) + x) * 3;
                rgb[idx] = x >= 2 ? (byte)255 : (byte)0;
                rgb[idx + 1] = 128;
                rgb[idx + 2] = 64;
            }
        }

        using var full = RgbToTensorPreprocessor.RentAndConvert(rgb, 4, 4, 2, 2);
        Assert.Equal(3 * 2 * 2, full.Length);
        Assert.Equal(0.0f, full.Span[0], precision: 4);
        Assert.Equal(1.0f, full.Span[1], precision: 4);
        Assert.Equal(128f / 255f, full.Span[4], precision: 4);
        Assert.Equal(64f / 255f, full.Span[8], precision: 4);

        var rightHalfRoi = new BoundingBox(0.5f, 0.0f, 0.5f, 1.0f);
        using var cropped = RgbToTensorPreprocessor.RentAndConvert(rgb, 4, 4, 2, 2, rightHalfRoi);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(1.0f, cropped.Span[i], precision: 4);
        }
    }

    [Fact]
    public void NonMaxSuppression_SuppressesOverlappingLowerConfidenceBoxesWithZeroAllocations()
    {
        Span<Detection> warmup =
        [
            new Detection(new BoundingBox(0.1f, 0.1f, 0.4f, 0.2f), 0.90f, 0),
            new Detection(new BoundingBox(0.11f, 0.11f, 0.4f, 0.2f), 0.70f, 0)
        ];
        _ = NonMaxSuppression.FilterInPlace(warmup);

        Span<Detection> detections =
        [
            new Detection(new BoundingBox(0.10f, 0.10f, 0.40f, 0.20f), 0.72f, 0),
            new Detection(new BoundingBox(0.11f, 0.10f, 0.40f, 0.20f), 0.95f, 0),
            new Detection(new BoundingBox(0.60f, 0.60f, 0.30f, 0.15f), 0.81f, 0),
            new Detection(new BoundingBox(0.10f, 0.10f, 0.40f, 0.20f), 0.80f, 1),
            new Detection(new BoundingBox(0.20f, 0.20f, 0.10f, 0.10f), 0.20f, 0)
        ];

        var before = GC.GetAllocatedBytesForCurrentThread();
        var kept = NonMaxSuppression.FilterInPlace(detections, iouThreshold: 0.45f, minConfidence: 0.45f);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
        Assert.Equal(3, kept);
        Assert.Equal(0.95f, detections[0].Confidence);
        Assert.Equal(0.81f, detections[1].Confidence);
        Assert.Equal(0.80f, detections[2].Confidence);
    }

    [Fact]
    public void CtcGreedyDecoder_CollapsesRepeatsAndRespectsBlankSeparation()
    {
        ReadOnlySpan<char> alphabet = "ABC".AsSpan();
        int[] winners = [1, 1, 0, 1, 2, 2, 3];
        var logits = new float[winners.Length * 4];

        for (var t = 0; t < winners.Length; t++)
        {
            for (var c = 0; c < 4; c++)
            {
                logits[(t * 4) + c] = c == winners[t] ? 6.0f : -2.0f;
            }
        }

        var decoded = CtcGreedyDecoder.Decode(logits, winners.Length, 4, alphabet, blankIndex: 0);

        Assert.Equal("AABC", decoded.Text);
        Assert.True(decoded.AverageConfidence > 0.99);
    }

    [Fact]
    public void CtcGreedyDecoder_BlankOnlySequence_AllocatesZeroBytes()
    {
        ReadOnlySpan<char> alphabet = "ABC".AsSpan();
        Span<float> logits = [5f, 0f, 0f, 0f, 5f, 0f, 0f, 0f];

        _ = CtcGreedyDecoder.Decode(logits, 2, 4, alphabet);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var decoded = CtcGreedyDecoder.Decode(logits, 2, 4, alphabet);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(string.Empty, decoded.Text);
        Assert.Equal(0.0, decoded.AverageConfidence);
        Assert.Equal(0, after - before);
    }

    [Fact]
    public async Task DeterministicAnprEngine_WarmsUpAndHandlesBlurAndOcrConfusion()
    {
        var generator = new SyntheticPlateFrameGenerator();
        var engine = new DeterministicAnprEngine();

        Assert.False(engine.IsWarmedUp);
        await engine.WarmupAsync();
        Assert.True(engine.IsWarmedUp);

        var now = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        var burst = generator.GenerateVehicleBurst(
            "GATE-N1",
            "ABC1D23",
            now,
            frameCount: 4,
            blurryFrames: 1,
            injectOcrConfusion: true,
            includeImageDataUrl: true);

        Assert.Equal(4, burst.Count);
        Assert.StartsWith("data:image/png;base64,", burst[0].ImageDataUrl);

        var blurryRead = await engine.ProcessFrameAsync(burst[0]);
        Assert.True(blurryRead.PlateDetected);
        Assert.NotEqual("ABC1D23", blurryRead.RawOcrText);
        Assert.True(blurryRead.RawConfidence < 0.75);

        var confusedRead = await engine.ProcessFrameAsync(burst[1]);
        Assert.Equal("4BC1D23", confusedRead.RawOcrText);
        var normalized = MercosulPlateNormalizer.Normalize(confusedRead.RawOcrText.AsSpan(), confusedRead.RawConfidence);
        Assert.True(normalized.IsValid);
        Assert.Equal("ABC1D23", normalized.NormalizedPlate);
        Assert.Equal(1, normalized.CorrectionCount);
    }

    [Fact]
    public void CtcDecodeNmsAndPooledGenerator_HandleNaNNonZeroBlankOverflowAndBufferReturn()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CtcGreedyDecoder.Decode([1f, 2f], 1, 2, "ABC".AsSpan(), blankIndex: 2));
        Assert.Throws<ArgumentException>(() => CtcGreedyDecoder.Decode([1f, 2f], 50_000, 50_000, "ABC".AsSpan(), blankIndex: 0));

        float[] logitsWithNaN =
        [
            8f, -2f, -2f, -2f,
            float.NaN, 9f, -2f, -2f,
            8f, -2f, -2f, -2f
        ];
        var decoded = CtcGreedyDecoder.Decode(logitsWithNaN, timeSteps: 3, numClasses: 4, "ABC".AsSpan(), blankIndex: 3);
        Assert.Equal("AA", decoded.Text);
        Assert.True(double.IsFinite(decoded.AverageConfidence) && decoded.AverageConfidence > 0.90);

        Span<Detection> nonFiniteBoxes =
        [
            new Detection(new BoundingBox(float.NaN, 0.2f, 0.3f, 0.2f), 0.99f, 0),
            new Detection(new BoundingBox(0.1f, 0.2f, float.PositiveInfinity, 0.2f), 0.95f, 0),
            new Detection(new BoundingBox(0.2f, 0.3f, 0.4f, 0.2f), float.NaN, 0),
            new Detection(new BoundingBox(0.2f, 0.3f, 0.4f, 0.2f), 0.88f, 0)
        ];
        var kept = NonMaxSuppression.FilterInPlace(nonFiniteBoxes);
        Assert.Equal(1, kept);
        Assert.Equal(0.88f, nonFiniteBoxes[0].Confidence);

        var generator = new SyntheticPlateFrameGenerator();
        var pooledFrame = generator.GenerateFrame("G1", "ABC1D23", DateTimeOffset.UtcNow, injectBlur: true, includeImageDataUrl: true, rentFromPool: true);
        Assert.True(pooledFrame.IsPooledBuffer);
        pooledFrame.ReleaseBuffer();
    }
}
