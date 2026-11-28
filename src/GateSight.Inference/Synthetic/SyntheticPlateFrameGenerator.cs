using System.Buffers;
using GateSight.Application.Abstractions;
using GateSight.Domain.Consensus;

namespace GateSight.Inference.Synthetic;

public sealed class SyntheticPlateFrameGenerator
{
    public const int DefaultWidth = 320;
    public const int DefaultHeight = 180;

    public static BoundingBox DefaultPlateRoi { get; } = new(0.22f, 0.42f, 0.56f, 0.28f);

    public FrameEnvelope GenerateFrame(
        string gateId,
        string plateText,
        DateTimeOffset capturedAtUtc,
        int frameIndex = 0,
        bool injectBlur = false,
        bool injectOcrConfusion = false,
        bool includeImageDataUrl = false,
        int width = DefaultWidth,
        int height = DefaultHeight,
        bool rentFromPool = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(plateText);

        var byteLength = width * height * 3;
        var rgb = rentFromPool ? ArrayPool<byte>.Shared.Rent(byteLength) : new byte[byteLength];
        try
        {
            var normalizedText = plateText.Trim().ToUpperInvariant();

            FillVehicleBackground(rgb, width, height);
            DrawMercosulPlate(rgb, width, height, normalizedText);

            if (injectBlur)
            {
                ApplyBoxBlur(rgb, width, height);
                ApplyDeterministicNoise(rgb, byteLength, seed: HashCode.Combine(normalizedText, frameIndex, 17), amplitude: 18);
            }
            else
            {
                ApplyDeterministicNoise(rgb, byteLength, seed: HashCode.Combine(normalizedText, frameIndex), amplitude: 4);
            }

            string? dataUrl = null;
            if (includeImageDataUrl)
            {
                dataUrl = EncodePngDataUrl(rgb.AsSpan(0, byteLength), width, height);
            }

            return new FrameEnvelope(
                GateId: gateId,
                Rgb24Pixels: rgb,
                Width: width,
                Height: height,
                CapturedAtUtc: capturedAtUtc,
                FrameIndex: frameIndex,
                SyntheticHintPlate: normalizedText,
                InjectBlur: injectBlur,
                InjectOcrConfusion: injectOcrConfusion,
                ImageDataUrl: dataUrl,
                IsPooledBuffer: rentFromPool);
        }
        catch
        {
            if (rentFromPool)
            {
                ArrayPool<byte>.Shared.Return(rgb);
            }

            throw;
        }
    }

    public IReadOnlyList<FrameEnvelope> GenerateVehicleBurst(
        string gateId,
        string plateText,
        DateTimeOffset startUtc,
        int frameCount = 4,
        int blurryFrames = 0,
        bool injectOcrConfusion = false,
        int frameIntervalMs = 60,
        bool includeImageDataUrl = false,
        bool rentFromPool = false)
    {
        if (frameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "Frame count must be positive.");
        }

        var frames = new FrameEnvelope[frameCount];
        var created = 0;
        try
        {
            for (var i = 0; i < frameCount; i++)
            {
                var isBlurry = i < blurryFrames;
                var applyConfusion = injectOcrConfusion && !isBlurry && i == blurryFrames;

                frames[i] = GenerateFrame(
                    gateId,
                    plateText,
                    startUtc.AddMilliseconds(i * frameIntervalMs),
                    frameIndex: i,
                    injectBlur: isBlurry,
                    injectOcrConfusion: applyConfusion,
                    includeImageDataUrl: includeImageDataUrl,
                    rentFromPool: rentFromPool);
                created++;
            }

            return frames;
        }
        catch
        {
            if (rentFromPool)
            {
                for (var i = 0; i < created; i++)
                {
                    frames[i].ReleaseBuffer();
                }
            }

            throw;
        }
    }

    private static void FillVehicleBackground(byte[] rgb, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var shade = (byte)(24 + (y * 28 / height));
            var rowOffset = y * width * 3;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + (x * 3);
                rgb[idx] = shade;
                rgb[idx + 1] = (byte)(shade + 4);
                rgb[idx + 2] = (byte)(shade + 10);
            }
        }
    }

    private static void DrawMercosulPlate(byte[] rgb, int width, int height, string text)
    {
        var px = (int)(DefaultPlateRoi.X * width);
        var py = (int)(DefaultPlateRoi.Y * height);
        var pw = (int)(DefaultPlateRoi.Width * width);
        var ph = (int)(DefaultPlateRoi.Height * height);

        FillRect(rgb, width, height, px - 2, py - 2, pw + 4, ph + 4, 15, 23, 42);
        FillRect(rgb, width, height, px, py, pw, ph, 241, 245, 249);

        var headerHeight = Math.Max(8, ph / 4);
        FillRect(rgb, width, height, px, py, pw, headerHeight, 0, 56, 168);

        var cleanChars = new string(text.Where(char.IsLetterOrDigit).Take(7).ToArray());
        if (cleanChars.Length == 0)
        {
            return;
        }

        var scale = Math.Max(2, Math.Min((pw - 16) / (cleanChars.Length * 6), (ph - headerHeight - 8) / 7));
        var glyphWidth = 5 * scale;
        var spacing = scale;
        var totalTextWidth = (cleanChars.Length * glyphWidth) + ((cleanChars.Length - 1) * spacing);
        var startX = px + ((pw - totalTextWidth) / 2);
        var startY = py + headerHeight + ((ph - headerHeight - (7 * scale)) / 2);

        for (var i = 0; i < cleanChars.Length; i++)
        {
            DrawGlyph(rgb, width, height, cleanChars[i], startX + (i * (glyphWidth + spacing)), startY, scale);
        }
    }

    private static void DrawGlyph(byte[] rgb, int width, int height, char c, int x, int y, int scale)
    {
        var bitmap = GetGlyph5x7(c);
        for (var row = 0; row < 7; row++)
        {
            var bits = bitmap[row];
            for (var col = 0; col < 5; col++)
            {
                if (((bits >> (4 - col)) & 1) == 1)
                {
                    FillRect(rgb, width, height, x + (col * scale), y + (row * scale), scale, scale, 15, 23, 42);
                }
            }
        }
    }

    private static void FillRect(byte[] rgb, int width, int height, int x, int y, int w, int h, byte r, byte g, byte b)
    {
        var xStart = Math.Clamp(x, 0, width);
        var yStart = Math.Clamp(y, 0, height);
        var xEnd = Math.Clamp(x + w, 0, width);
        var yEnd = Math.Clamp(y + h, 0, height);

        for (var py = yStart; py < yEnd; py++)
        {
            var rowOffset = py * width * 3;
            for (var px = xStart; px < xEnd; px++)
            {
                var idx = rowOffset + (px * 3);
                rgb[idx] = r;
                rgb[idx + 1] = g;
                rgb[idx + 2] = b;
            }
        }
    }

    private static void ApplyBoxBlur(byte[] rgb, int width, int height)
    {
        var byteLength = width * height * 3;
        var copy = ArrayPool<byte>.Shared.Rent(byteLength);
        try
        {
            Buffer.BlockCopy(rgb, 0, copy, 0, byteLength);

            for (var y = 1; y < height - 1; y++)
            {
                for (var x = 1; x < width - 1; x++)
                {
                    var dstIdx = ((y * width) + x) * 3;
                    for (var c = 0; c < 3; c++)
                    {
                        var sum = 0;
                        for (var ky = -1; ky <= 1; ky++)
                        {
                            var row = (y + ky) * width;
                            for (var kx = -1; kx <= 1; kx++)
                            {
                                sum += copy[((row + x + kx) * 3) + c];
                            }
                        }

                        rgb[dstIdx + c] = (byte)(sum / 9);
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(copy);
        }
    }

    private static void ApplyDeterministicNoise(byte[] rgb, int byteLength, int seed, int amplitude)
    {
        var rng = new Random(seed);
        for (var i = 0; i < byteLength; i++)
        {
            var delta = rng.Next(-amplitude, amplitude + 1);
            rgb[i] = (byte)Math.Clamp(rgb[i] + delta, 0, 255);
        }
    }

    private static string EncodePngDataUrl(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var pngBytes = Rgb24PngEncoder.Encode(rgb, width, height);
        return $"data:image/png;base64,{Convert.ToBase64String(pngBytes)}";
    }

    private static ReadOnlySpan<byte> GetGlyph5x7(char c) => c switch
    {
        '0' => [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        '1' => [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        '2' => [0x0E, 0x11, 0x01, 0x06, 0x08, 0x10, 0x1F],
        '3' => [0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E],
        '4' => [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        '5' => [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        '6' => [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        '7' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        '8' => [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        '9' => [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        'A' => [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'B' => [0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E],
        'C' => [0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E],
        'D' => [0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C],
        'E' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'G' => [0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F],
        'H' => [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'I' => [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        'J' => [0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C],
        'K' => [0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11],
        'L' => [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        'M' => [0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11],
        'N' => [0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11],
        'O' => [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'P' => [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        'Q' => [0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D],
        'R' => [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        'U' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'V' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        'W' => [0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11],
        'X' => [0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11],
        'Y' => [0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04],
        'Z' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F],
        _ => [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]
    };
}
