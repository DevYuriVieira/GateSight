using BenchmarkDotNet.Attributes;
using GateSight.Application.Abstractions;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Inference.Postprocessing;
using GateSight.Inference.Preprocessing;
using GateSight.Inference.Synthetic;
using GateSight.Storage.Sqlite;

namespace GateSight.Benchmarks;

[MemoryDiagnoser]
public class PipelineStageBenchmarks
{
    private byte[] _rgbFrame = null!;
    private Detection[] _nmsSource = null!;
    private Detection[] _nmsScratch = null!;
    private float[] _ctcLogits = null!;
    private string _tempDir = null!;
    private SqliteEdgeStore _sqliteStore = null!;
    private long _passageCounter;

    private const string OcrAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    [GlobalSetup]
    public void Setup()
    {
        var generator = new SyntheticPlateFrameGenerator();
        var frame = generator.GenerateFrame("GATE-BM", "ABC1D23", DateTimeOffset.UtcNow);
        _rgbFrame = frame.Rgb24Pixels;

        _nmsSource =
        [
            new Detection(new BoundingBox(0.20f, 0.40f, 0.56f, 0.28f), 0.96f, 0),
            new Detection(new BoundingBox(0.21f, 0.41f, 0.56f, 0.28f), 0.89f, 0),
            new Detection(new BoundingBox(0.22f, 0.40f, 0.55f, 0.27f), 0.82f, 0),
            new Detection(new BoundingBox(0.19f, 0.39f, 0.57f, 0.29f), 0.77f, 0),
            new Detection(new BoundingBox(0.65f, 0.15f, 0.20f, 0.12f), 0.51f, 0),
            new Detection(new BoundingBox(0.66f, 0.16f, 0.20f, 0.12f), 0.48f, 0),
            new Detection(new BoundingBox(0.10f, 0.10f, 0.15f, 0.10f), 0.32f, 0),
            new Detection(new BoundingBox(0.80f, 0.75f, 0.15f, 0.10f), 0.25f, 0),
            new Detection(new BoundingBox(0.30f, 0.70f, 0.25f, 0.14f), 0.19f, 0),
            new Detection(new BoundingBox(0.45f, 0.20f, 0.18f, 0.10f), 0.12f, 0)
        ];
        _nmsScratch = new Detection[_nmsSource.Length];

        const int timeSteps = 24;
        const int numClasses = 37;
        _ctcLogits = new float[timeSteps * numClasses];
        Array.Fill(_ctcLogits, -2.0f);
        var plate = "ABC1D23";
        for (var i = 0; i < plate.Length; i++)
        {
            var t = i * 3;
            var cls = OcrAlphabet.IndexOf(plate[i]) + 1;
            _ctcLogits[(t * numClasses) + cls] = 7.5f;
        }

        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-bm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "bench-wal.db");
        _sqliteStore = new SqliteEdgeStore(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = dbPath }));
        _sqliteStore.InitializeAsync().GetAwaiter().GetResult();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _sqliteStore?.Dispose();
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

    [Benchmark(Description = "Preprocess: 320x180 RGB24 -> 320x320 NCHW (ArrayPool, 0 B)")]
    public int Preprocess_320x180_To_320x320_ArrayPool()
    {
        using var tensor = RgbToTensorPreprocessor.RentAndConvert(
            _rgbFrame,
            SyntheticPlateFrameGenerator.DefaultWidth,
            SyntheticPlateFrameGenerator.DefaultHeight,
            320,
            320);
        return tensor.Length;
    }

    [Benchmark(Description = "Postprocess: Span NonMaxSuppression in-place (10 boxes, 0 B)")]
    public int Nms_SpanInPlace_10Detections()
    {
        _nmsSource.AsSpan().CopyTo(_nmsScratch);
        return NonMaxSuppression.FilterInPlace(_nmsScratch);
    }

    [Benchmark(Description = "OCR Postprocess: CtcGreedyDecoder (24x37 logits)")]
    public int CtcGreedyDecode_24Steps_37Classes() =>
        CtcGreedyDecoder.Decode(_ctcLogits, 24, 37, OcrAlphabet.AsSpan()).Text.Length;

    [Benchmark(Description = "Storage: SQLite WAL atomic passage + outbox commit")]
    public Task SqliteWal_RecordPassageAndOutbox()
    {
        var seq = Interlocked.Increment(ref _passageCounter);
        var now = DateTimeOffset.UtcNow;
        var passageId = Guid.CreateVersion7(now);
        var eventId = Guid.CreateVersion7(now);

        var passage = new GatePassageRecord(
            passageId,
            "GATE-BM",
            "ABC1D23",
            PlateFormat.Mercosul,
            VehicleType.EV,
            DecisionOutcome.Allow,
            0.95,
            3,
            OfflineMode: false,
            new StageTimings(1.1, 8.2, 4.1, 0.05, 0.0),
            now);

        var outbox = new OutboxMessage(
            eventId,
            $"GATE-BM:{seq}:{passageId:D}",
            "VehicleAdmitted",
            "{\"plate\":\"ABC1D23\"}",
            OutboxStatus.Pending,
            0,
            10,
            now,
            null,
            now,
            null);

        return _sqliteStore.RecordPassageAndOutboxAsync(passage, outbox);
    }
}
