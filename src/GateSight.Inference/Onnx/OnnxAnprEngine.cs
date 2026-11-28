using System.Buffers;
using System.Diagnostics;
using GateSight.Application.Abstractions;
using GateSight.Domain.Consensus;
using GateSight.Inference.Postprocessing;
using GateSight.Inference.Preprocessing;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GateSight.Inference.Onnx;

public sealed class OnnxAnprEngine : IAnprEngine, IDisposable
{
    private readonly OnnxInferenceOptions _options;
    private readonly OnnxSessionPool _detectorPool;
    private readonly OnnxSessionPool _ocrPool;
    private int _isWarmedUp;

    public OnnxAnprEngine(OnnxInferenceOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _detectorPool = new OnnxSessionPool(_options.DetectorModelPath, _options.SessionPoolSize, _options.IntraOpNumThreads);
        try
        {
            _ocrPool = new OnnxSessionPool(_options.OcrModelPath, _options.SessionPoolSize, _options.IntraOpNumThreads);
        }
        catch
        {
            _detectorPool.Dispose();
            throw;
        }
    }

    public string ProviderName => "Onnx";
    public bool IsWarmedUp => Volatile.Read(ref _isWarmedUp) == 1;

    public async Task WarmupAsync(CancellationToken cancellationToken = default)
    {
        var dummyRgb = ArrayPool<byte>.Shared.Rent(_options.DetectorInputWidth * _options.DetectorInputHeight * 3);
        try
        {
            Array.Clear(dummyRgb, 0, _options.DetectorInputWidth * _options.DetectorInputHeight * 3);
            var dummyFrame = new FrameEnvelope(
                "WARMUP",
                dummyRgb,
                _options.DetectorInputWidth,
                _options.DetectorInputHeight,
                DateTimeOffset.UtcNow);

            var iterations = Math.Max(1, _options.WarmupIterations);
            for (var i = 0; i < iterations; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ProcessFrameAsync(dummyFrame, cancellationToken).ConfigureAwait(false);
            }

            Volatile.Write(ref _isWarmedUp, 1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(dummyRgb);
        }
    }

    public async ValueTask<AnprInferenceResult> ProcessFrameAsync(
        FrameEnvelope frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var preStart = Stopwatch.GetTimestamp();
        using var detTensorBuffer = RgbToTensorPreprocessor.RentAndConvert(
            frame.Rgb24Pixels,
            frame.Width,
            frame.Height,
            _options.DetectorInputWidth,
            _options.DetectorInputHeight);
        var preprocessMs = Stopwatch.GetElapsedTime(preStart).TotalMilliseconds;

        var detStart = Stopwatch.GetTimestamp();
        var bestDetection = await RunDetectorAsync(detTensorBuffer, cancellationToken).ConfigureAwait(false);
        var detectMs = Stopwatch.GetElapsedTime(detStart).TotalMilliseconds;

        if (bestDetection is null)
        {
            return new AnprInferenceResult(
                PlateDetected: false,
                RawOcrText: string.Empty,
                RawConfidence: 0.0,
                BoundingBox: default,
                PreprocessMs: preprocessMs,
                DetectMs: detectMs,
                OcrMs: 0.0,
                ProviderName: ProviderName);
        }

        var ocrPreStart = Stopwatch.GetTimestamp();
        using var ocrTensorBuffer = RgbToTensorPreprocessor.RentAndConvert(
            frame.Rgb24Pixels,
            frame.Width,
            frame.Height,
            _options.OcrInputWidth,
            _options.OcrInputHeight,
            bestDetection.Value.Box);
        preprocessMs += Stopwatch.GetElapsedTime(ocrPreStart).TotalMilliseconds;

        var ocrStart = Stopwatch.GetTimestamp();
        var decoded = await RunOcrAsync(ocrTensorBuffer, cancellationToken).ConfigureAwait(false);
        var ocrMs = Stopwatch.GetElapsedTime(ocrStart).TotalMilliseconds;

        var combinedConfidence = Math.Clamp(
            (bestDetection.Value.Confidence + decoded.AverageConfidence) * 0.5,
            0.0,
            1.0);

        return new AnprInferenceResult(
            PlateDetected: !string.IsNullOrEmpty(decoded.Text),
            RawOcrText: decoded.Text,
            RawConfidence: combinedConfidence,
            BoundingBox: bestDetection.Value.Box,
            PreprocessMs: preprocessMs,
            DetectMs: detectMs,
            OcrMs: ocrMs,
            ProviderName: ProviderName);
    }

    private async ValueTask<Detection?> RunDetectorAsync(
        RentedTensorBuffer tensorBuffer,
        CancellationToken cancellationToken)
    {
        var inputTensor = new DenseTensor<float>(
            tensorBuffer.Memory,
            [1, 3, tensorBuffer.Height, tensorBuffer.Width]);

        var inputs = new[] { NamedOnnxValue.CreateFromTensor(_detectorPool.FirstInputName, inputTensor) };

        using var pooled = await _detectorPool.RentAsync(cancellationToken).ConfigureAwait(false);
        using var results = pooled.Session.Run(inputs);
        var output = results[0].AsTensor<float>();

        var dims = output.Dimensions;
        if (dims.Length < 2)
        {
            return null;
        }

        // Supports standard [1, N, 5+] box-row layout: [cx, cy, w, h, conf, ...].
        var rowCount = dims.Length == 3 ? dims[1] : dims[0];
        var cols = dims[^1];
        if (cols < 5 || rowCount <= 0)
        {
            return null;
        }

        var rentedDetections = ArrayPool<Detection>.Shared.Rent(rowCount);
        try
        {
            var span = rentedDetections.AsSpan(0, rowCount);
            var count = 0;

            for (var r = 0; r < rowCount; r++)
            {
                var conf = dims.Length == 3 ? output[0, r, 4] : output[r, 4];
                if (conf < _options.ConfidenceThreshold)
                {
                    continue;
                }

                var cx = dims.Length == 3 ? output[0, r, 0] : output[r, 0];
                var cy = dims.Length == 3 ? output[0, r, 1] : output[r, 1];
                var w = dims.Length == 3 ? output[0, r, 2] : output[r, 2];
                var h = dims.Length == 3 ? output[0, r, 3] : output[r, 3];

                if (w > 1.0f || h > 1.0f)
                {
                    cx /= _options.DetectorInputWidth;
                    cy /= _options.DetectorInputHeight;
                    w /= _options.DetectorInputWidth;
                    h /= _options.DetectorInputHeight;
                }

                var box = new BoundingBox(
                    Math.Clamp(cx - (w * 0.5f), 0f, 1f),
                    Math.Clamp(cy - (h * 0.5f), 0f, 1f),
                    Math.Clamp(w, 0f, 1f),
                    Math.Clamp(h, 0f, 1f));

                span[count++] = new Detection(box, conf, 0);
            }

            var kept = NonMaxSuppression.FilterInPlace(
                span[..count],
                _options.IouThreshold,
                _options.ConfidenceThreshold);

            return kept > 0 ? span[0] : null;
        }
        finally
        {
            ArrayPool<Detection>.Shared.Return(rentedDetections);
        }
    }

    private async ValueTask<CtcDecodeResult> RunOcrAsync(
        RentedTensorBuffer tensorBuffer,
        CancellationToken cancellationToken)
    {
        var inputTensor = new DenseTensor<float>(
            tensorBuffer.Memory,
            [1, 3, tensorBuffer.Height, tensorBuffer.Width]);

        var inputs = new[] { NamedOnnxValue.CreateFromTensor(_ocrPool.FirstInputName, inputTensor) };

        using var pooled = await _ocrPool.RentAsync(cancellationToken).ConfigureAwait(false);
        using var results = pooled.Session.Run(inputs);
        var output = results[0].AsTensor<float>();

        var dims = output.Dimensions;
        if (dims.Length < 2)
        {
            return new CtcDecodeResult(string.Empty, 0.0);
        }

        var timeSteps = dims.Length == 3 ? dims[1] : dims[0];
        var numClasses = dims[^1];
        var total = timeSteps * numClasses;

        var rentedLogits = ArrayPool<float>.Shared.Rent(total);
        try
        {
            var idx = 0;
            for (var t = 0; t < timeSteps; t++)
            {
                for (var c = 0; c < numClasses; c++)
                {
                    rentedLogits[idx++] = dims.Length == 3 ? output[0, t, c] : output[t, c];
                }
            }

            return CtcGreedyDecoder.Decode(
                rentedLogits.AsSpan(0, total),
                timeSteps,
                numClasses,
                _options.OcrAlphabet.AsSpan());
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rentedLogits);
        }
    }

    public void Dispose()
    {
        _detectorPool.Dispose();
        _ocrPool.Dispose();
    }
}
