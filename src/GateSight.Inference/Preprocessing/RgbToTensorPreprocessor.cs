using System.Buffers;
using GateSight.Domain.Consensus;

namespace GateSight.Inference.Preprocessing;

public readonly struct RentedTensorBuffer : IDisposable
{
    private readonly float[] _array;

    public RentedTensorBuffer(float[] array, int length, int width, int height)
    {
        _array = array;
        Length = length;
        Width = width;
        Height = height;
    }

    public int Length { get; }
    public int Width { get; }
    public int Height { get; }

    public Span<float> Span => _array.AsSpan(0, Length);
    public Memory<float> Memory => _array.AsMemory(0, Length);

    public void Dispose()
    {
        if (_array is not null)
        {
            ArrayPool<float>.Shared.Return(_array);
        }
    }
}

public static class RgbToTensorPreprocessor
{
    public const int MaxDimension = 4096;

    public static RentedTensorBuffer RentAndConvert(
        ReadOnlySpan<byte> rgb24Pixels,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight,
        BoundingBox? normalizedRoi = null)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || sourceWidth > MaxDimension || sourceHeight > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), $"Source dimensions must be between 1 and {MaxDimension}.");
        }

        if (targetWidth <= 0 || targetHeight <= 0 || targetWidth > MaxDimension || targetHeight > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(targetWidth), $"Target dimensions must be between 1 and {MaxDimension}.");
        }

        var requiredBytes = (long)sourceWidth * sourceHeight * 3L;
        if (rgb24Pixels.Length < requiredBytes)
        {
            throw new ArgumentException($"Expected at least {requiredBytes} RGB24 bytes.", nameof(rgb24Pixels));
        }

        var tensorLength = 3 * targetWidth * targetHeight;
        var rented = ArrayPool<float>.Shared.Rent(tensorLength);

        try
        {
            ConvertInto(
                rgb24Pixels,
                sourceWidth,
                sourceHeight,
                rented.AsSpan(0, tensorLength),
                targetWidth,
                targetHeight,
                normalizedRoi);

            return new RentedTensorBuffer(rented, tensorLength, targetWidth, targetHeight);
        }
        catch
        {
            ArrayPool<float>.Shared.Return(rented);
            throw;
        }
    }

    public static void ConvertInto(
        ReadOnlySpan<byte> rgb24Pixels,
        int sourceWidth,
        int sourceHeight,
        Span<float> destinationNchw,
        int targetWidth,
        int targetHeight,
        BoundingBox? normalizedRoi = null)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || sourceWidth > MaxDimension || sourceHeight > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), $"Source dimensions must be between 1 and {MaxDimension}.");
        }

        if (targetWidth <= 0 || targetHeight <= 0 || targetWidth > MaxDimension || targetHeight > MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(targetWidth), $"Target dimensions must be between 1 and {MaxDimension}.");
        }

        var requiredBytes = (long)sourceWidth * sourceHeight * 3L;
        if (rgb24Pixels.Length < requiredBytes)
        {
            throw new ArgumentException($"Expected at least {requiredBytes} RGB24 bytes.", nameof(rgb24Pixels));
        }

        var planeSize = targetWidth * targetHeight;
        if (destinationNchw.Length < (long)planeSize * 3L)
        {
            throw new ArgumentException("Destination tensor span is too small.", nameof(destinationNchw));
        }

        var roiX = 0;
        var roiY = 0;
        var roiW = sourceWidth;
        var roiH = sourceHeight;

        if (normalizedRoi is { Width: > 0f, Height: > 0f } roi)
        {
            roiX = Math.Clamp((int)(roi.X * sourceWidth), 0, sourceWidth - 1);
            roiY = Math.Clamp((int)(roi.Y * sourceHeight), 0, sourceHeight - 1);
            roiW = Math.Clamp((int)(roi.Width * sourceWidth), 1, sourceWidth - roiX);
            roiH = Math.Clamp((int)(roi.Height * sourceHeight), 1, sourceHeight - roiY);
        }

        var rPlane = destinationNchw[..planeSize];
        var gPlane = destinationNchw.Slice(planeSize, planeSize);
        var bPlane = destinationNchw.Slice(planeSize * 2, planeSize);

        const float inv255 = 1.0f / 255.0f;
        var scaleX = (float)roiW / targetWidth;
        var scaleY = (float)roiH / targetHeight;

        Span<int> srcXOffsets = targetWidth <= 512 ? stackalloc int[targetWidth] : new int[targetWidth];
        for (var x = 0; x < targetWidth; x++)
        {
            var srcX = Math.Min(roiX + (int)(x * scaleX), sourceWidth - 1);
            srcXOffsets[x] = srcX * 3;
        }

        var rowStride = sourceWidth * 3;
        for (var y = 0; y < targetHeight; y++)
        {
            var srcY = Math.Min(roiY + (int)(y * scaleY), sourceHeight - 1);
            var srcRowOffset = srcY * rowStride;
            var dstRowOffset = y * targetWidth;

            for (var x = 0; x < targetWidth; x++)
            {
                var srcIdx = srcRowOffset + srcXOffsets[x];
                var dstIdx = dstRowOffset + x;

                rPlane[dstIdx] = rgb24Pixels[srcIdx] * inv255;
                gPlane[dstIdx] = rgb24Pixels[srcIdx + 1] * inv255;
                bPlane[dstIdx] = rgb24Pixels[srcIdx + 2] * inv255;
            }
        }
    }
}
