using System.Buffers.Binary;
using GateSight.Application.Abstractions;
using GateSight.Domain.Plates;
using GateSight.Inference.Onnx;
using GateSight.Inference.Synthetic;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GateSight.UnitTests.Inference;

[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class OnnxRuntimeInferenceTests : IDisposable
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private readonly string _tempDir;

    public OnnxRuntimeInferenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-onnx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    public async Task OnnxAnprEngine_WithRealOnnxRuntimeModels_WarmsUpDetectsAndDecodesPlate()
    {
        var detectorPath = Path.Combine(_tempDir, "detector.onnx");
        var ocrPath = Path.Combine(_tempDir, "ocr.onnx");

        float[] detectorOutput =
        [
            0.50f, 0.50f, 0.40f, 0.20f, 0.94f,
            0.51f, 0.50f, 0.40f, 0.20f, 0.70f
        ];

        var detectorBytes = MinimalOnnxModelBuilder.BuildConstantOutputModel(
            "images", [1, 3, 32, 32],
            "output0", [1, 2, 5],
            detectorOutput);
        await File.WriteAllBytesAsync(detectorPath, detectorBytes);

        var ocrLogits = BuildCtcLogitsForPlate("ABC1D23");
        var ocrBytes = MinimalOnnxModelBuilder.BuildConstantOutputModel(
            "input", [1, 3, 16, 32],
            "logits", [1, 7, Alphabet.Length + 1],
            ocrLogits);
        await File.WriteAllBytesAsync(ocrPath, ocrBytes);

        var options = new OnnxInferenceOptions
        {
            Provider = "Onnx",
            DetectorModelPath = detectorPath,
            OcrModelPath = ocrPath,
            DetectorInputWidth = 32,
            DetectorInputHeight = 32,
            OcrInputWidth = 32,
            OcrInputHeight = 16,
            SessionPoolSize = 2,
            IntraOpNumThreads = 1,
            WarmupIterations = 2
        };

        Assert.True(options.HasLocalModels);

        using var engine = new OnnxAnprEngine(options);
        Assert.Equal("Onnx", engine.ProviderName);
        Assert.False(engine.IsWarmedUp);

        var warmupHostedService = new OnnxWarmupHostedService(engine, NullLogger<OnnxWarmupHostedService>.Instance);
        await warmupHostedService.StartAsync(CancellationToken.None);
        Assert.True(engine.IsWarmedUp);

        var generator = new SyntheticPlateFrameGenerator();
        var frame = generator.GenerateFrame("GATE-ONNX", "ABC1D23", DateTimeOffset.UtcNow, width: 64, height: 48);

        var result = await engine.ProcessFrameAsync(frame);

        Assert.True(result.PlateDetected);
        Assert.Equal("ABC1D23", result.RawOcrText);
        Assert.Equal("Onnx", result.ProviderName);
        Assert.True(result.RawConfidence > 0.90);
        Assert.True(result.PreprocessMs >= 0.0);
        Assert.True(result.DetectMs >= 0.0);
        Assert.True(result.OcrMs >= 0.0);

        await warmupHostedService.StopAsync(CancellationToken.None);
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    public async Task OnnxAnprEngine_WhenNoBoxExceedsConfidenceThreshold_ReturnsPlateNotDetected()
    {
        var detectorPath = Path.Combine(_tempDir, "detector-empty.onnx");
        var ocrPath = Path.Combine(_tempDir, "ocr-empty.onnx");

        await File.WriteAllBytesAsync(detectorPath, MinimalOnnxModelBuilder.BuildConstantOutputModel(
            "images", [1, 3, 16, 16],
            "output0", [1, 1, 5],
            [0.5f, 0.5f, 0.3f, 0.2f, 0.10f]));

        await File.WriteAllBytesAsync(ocrPath, MinimalOnnxModelBuilder.BuildConstantOutputModel(
            "input", [1, 3, 16, 32],
            "logits", [1, 1, Alphabet.Length + 1],
            new float[Alphabet.Length + 1]));

        using var engine = new OnnxAnprEngine(new OnnxInferenceOptions
        {
            DetectorModelPath = detectorPath,
            OcrModelPath = ocrPath,
            DetectorInputWidth = 16,
            DetectorInputHeight = 16,
            OcrInputWidth = 32,
            OcrInputHeight = 16,
            SessionPoolSize = 1,
            ConfidenceThreshold = 0.45f
        });

        var frame = new FrameEnvelope("GATE-EMPTY", new byte[16 * 16 * 3], 16, 16, DateTimeOffset.UtcNow);
        var result = await engine.ProcessFrameAsync(frame);

        Assert.False(result.PlateDetected);
        Assert.Equal(string.Empty, result.RawOcrText);
        Assert.Equal(0.0, result.OcrMs);
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    public async Task OnnxSessionPool_ValidatesPoolSizeSupportsConcurrentRentAndThrowsAfterDispose()
    {
        var modelPath = Path.Combine(_tempDir, "pool.onnx");
        await File.WriteAllBytesAsync(modelPath, MinimalOnnxModelBuilder.BuildConstantOutputModel(
            "images", [1, 3, 8, 8],
            "output0", [1, 1, 5],
            [0.5f, 0.5f, 0.2f, 0.2f, 0.9f]));

        Assert.Throws<ArgumentOutOfRangeException>(() => new OnnxSessionPool(modelPath, poolSize: 0, intraOpNumThreads: 1));

        var pool = new OnnxSessionPool(modelPath, poolSize: 2, intraOpNumThreads: 1);
        Assert.Equal("images", pool.FirstInputName);

        using (var s1 = await pool.RentAsync())
        using (var s2 = await pool.RentAsync())
        {
            Assert.NotSame(s1.Session, s2.Session);
        }

        pool.Dispose();
        pool.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pool.RentAsync());
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    public async Task OnnxPoolAndEngine_SafeInFlightDisposeMissingOcrCleanupAndOverflowGuard_WorkSafely()
    {
        var modelPath = Path.Combine(_tempDir, "inflight.onnx");
        await File.WriteAllBytesAsync(modelPath, MinimalOnnxModelBuilder.BuildConstantOutputModel(
            "images", [1, 3, 8, 8],
            "output0", [1, 1, 5],
            [0.5f, 0.5f, 0.2f, 0.2f, 0.9f]));

        var pool = new OnnxSessionPool(modelPath, poolSize: 1, intraOpNumThreads: 1);
        var rented = await pool.RentAsync();

        pool.Dispose();
        Assert.NotNull(rented.Session.InputMetadata);

        rented.Dispose();
        rented.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pool.RentAsync());

        Assert.ThrowsAny<Exception>(() => new OnnxAnprEngine(new OnnxInferenceOptions
        {
            DetectorModelPath = modelPath,
            OcrModelPath = Path.Combine(_tempDir, "missing-ocr.onnx"),
            SessionPoolSize = 1
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GateSight.Inference.Preprocessing.RgbToTensorPreprocessor.RentAndConvert(
                new byte[16],
                sourceWidth: 50_000,
                sourceHeight: 50_000,
                targetWidth: 32,
                targetHeight: 32));
    }

    [Fact]
    [Trait("TestLevel", "Unit")]
    public async Task DeterministicAnprEngineAndPngEncoder_CoverMissingHintDigitConfusionAndValidPngChunks()
    {
        var generator = new SyntheticPlateFrameGenerator();
        var engine = new DeterministicAnprEngine();

        var noHintFrame = new FrameEnvelope("G1", new byte[32 * 32 * 3], 32, 32, DateTimeOffset.UtcNow, SyntheticHintPlate: null);
        var noHintResult = await engine.ProcessFrameAsync(noHintFrame);
        Assert.False(noHintResult.PlateDetected);

        var digitConfFrame = generator.GenerateFrame(
            "G1",
            "KMP1234",
            DateTimeOffset.UtcNow,
            injectOcrConfusion: true,
            includeImageDataUrl: true,
            width: 80,
            height: 40);

        var digitConfResult = await engine.ProcessFrameAsync(digitConfFrame);
        Assert.True(digitConfResult.PlateDetected);
        Assert.Equal("KMPI234", digitConfResult.RawOcrText);

        var normalized = MercosulPlateNormalizer.Normalize(digitConfResult.RawOcrText.AsSpan(), digitConfResult.RawConfidence);
        Assert.True(normalized.IsValid);
        Assert.Equal("KMP1234", normalized.NormalizedPlate);
        Assert.Equal(PlateFormat.Legacy, normalized.Format);

        Assert.NotNull(digitConfFrame.ImageDataUrl);
        var pngBytes = Convert.FromBase64String(digitConfFrame.ImageDataUrl["data:image/png;base64,".Length..]);
        Assert.Equal([137, 80, 78, 71, 13, 10, 26, 10], pngBytes[..8]);
        Assert.Equal(80, BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4)));
        Assert.Equal(40, BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4)));
        Assert.Equal("IEND"u8.ToArray(), pngBytes[^8..^4]);
    }

    private static float[] BuildCtcLogitsForPlate(string plate)
    {
        var numClasses = Alphabet.Length + 1;
        var logits = new float[plate.Length * numClasses];
        Array.Fill(logits, -3.0f);

        for (var t = 0; t < plate.Length; t++)
        {
            var alphaIdx = Alphabet.IndexOf(plate[t]);
            logits[(t * numClasses) + alphaIdx + 1] = 8.0f;
        }

        return logits;
    }
}
