using System.Runtime.CompilerServices;

namespace GateSight.Domain.Plates;

/// <summary>
/// Low-GC normalizer and positional OCR corrector for Brazilian license plates:
/// Mercosul (LLLNLNN, e.g. ABC1D23) and Legacy (LLLNNNN, e.g. ABC1234).
/// Operates over <see cref="ReadOnlySpan{T}"/> with stack allocation so invalid
/// or noisy reads allocate 0 bytes on the managed heap.
/// </summary>
public static class MercosulPlateNormalizer
{
    public const int PlateLength = 7;
    public const double CorrectionConfidencePenalty = 0.03;
    public const int DefaultMaxCorrections = 2;

    /// <summary>
    /// Normalizes a raw OCR plate string, applying positional corrections and confidence penalty.
    /// Allocates 0 bytes when the input is invalid.
    /// </summary>
    public static PlateNormalizationResult Normalize(
        ReadOnlySpan<char> rawInput,
        double rawConfidence = 1.0,
        int maxCorrections = DefaultMaxCorrections)
    {
        Span<char> buffer = stackalloc char[PlateLength];
        if (!TryNormalize(
                rawInput,
                buffer,
                rawConfidence,
                out var format,
                out var correctionCount,
                out var adjustedConfidence,
                maxCorrections))
        {
            return PlateNormalizationResult.Invalid;
        }

        return new PlateNormalizationResult(
            IsValid: true,
            NormalizedPlate: new string(buffer),
            Format: format,
            CorrectionCount: correctionCount,
            AdjustedConfidence: adjustedConfidence);
    }

    /// <summary>
    /// Zero-allocation normalization into a caller-provided buffer of at least 7 characters.
    /// </summary>
    public static bool TryNormalize(
        ReadOnlySpan<char> rawInput,
        Span<char> destination,
        double rawConfidence,
        out PlateFormat format,
        out int correctionCount,
        out double adjustedConfidence,
        int maxCorrections = DefaultMaxCorrections)
    {
        if (destination.Length < PlateLength)
        {
            throw new ArgumentException($"Destination buffer must have length >= {PlateLength}.", nameof(destination));
        }

        format = PlateFormat.Unknown;
        correctionCount = 0;
        adjustedConfidence = 0.0;

        if (maxCorrections < 0 || rawInput.Length < PlateLength)
        {
            return false;
        }

        var count = 0;
        for (var i = 0; i < rawInput.Length; i++)
        {
            var c = rawInput[i];

            if (IsAsciiUpper(c) || IsAsciiDigit(c))
            {
                if (count == PlateLength)
                {
                    return false;
                }

                destination[count++] = c;
            }
            else if (IsAsciiLower(c))
            {
                if (count == PlateLength)
                {
                    return false;
                }

                destination[count++] = (char)(c - 32);
            }
            else if (char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c))
            {
                continue;
            }
            else
            {
                return false;
            }
        }

        if (count != PlateLength)
        {
            return false;
        }

        var corrections = 0;

        // Positions 0, 1, 2: always letters (A-Z)
        for (var i = 0; i <= 2; i++)
        {
            if (!TryNormalizeLetter(destination[i], out var normalized, out var corrected))
            {
                return false;
            }

            destination[i] = normalized;
            if (corrected)
            {
                corrections++;
            }
        }

        // Position 3: always digit (0-9)
        if (!TryNormalizeDigit(destination[3], out var digit3, out var corrected3))
        {
            return false;
        }

        destination[3] = digit3;
        if (corrected3)
        {
            corrections++;
        }

        // Position 4: defines format (A-Z => Mercosul, 0-9 => Legacy), never altered
        var pos4 = destination[4];
        if (IsAsciiUpper(pos4))
        {
            format = PlateFormat.Mercosul;
        }
        else if (IsAsciiDigit(pos4))
        {
            format = PlateFormat.Legacy;
        }
        else
        {
            return false;
        }

        // Positions 5, 6: always digits (0-9)
        for (var i = 5; i <= 6; i++)
        {
            if (!TryNormalizeDigit(destination[i], out var normalized, out var corrected))
            {
                return false;
            }

            destination[i] = normalized;
            if (corrected)
            {
                corrections++;
            }
        }

        if (corrections > maxCorrections)
        {
            format = PlateFormat.Unknown;
            return false;
        }

        var clampedConfidence = double.IsNaN(rawConfidence) || double.IsInfinity(rawConfidence)
            ? 0.0
            : Math.Clamp(rawConfidence, 0.0, 1.0);

        correctionCount = corrections;
        adjustedConfidence = Math.Max(0.0, clampedConfidence * (1.0 - (CorrectionConfidencePenalty * corrections)));
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiUpper(char c) => (uint)(c - 'A') <= ('Z' - 'A');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiLower(char c) => (uint)(c - 'a') <= ('z' - 'a');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiDigit(char c) => (uint)(c - '0') <= ('9' - '0');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryNormalizeLetter(char c, out char normalized, out bool corrected)
    {
        if (IsAsciiUpper(c))
        {
            normalized = c;
            corrected = false;
            return true;
        }

        corrected = true;
        switch (c)
        {
            case '0': normalized = 'O'; return true;
            case '1': normalized = 'I'; return true;
            case '2': normalized = 'Z'; return true;
            case '4': normalized = 'A'; return true;
            case '5': normalized = 'S'; return true;
            case '6': normalized = 'G'; return true;
            case '8': normalized = 'B'; return true;
            default:
                normalized = '\0';
                corrected = false;
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryNormalizeDigit(char c, out char normalized, out bool corrected)
    {
        if (IsAsciiDigit(c))
        {
            normalized = c;
            corrected = false;
            return true;
        }

        corrected = true;
        switch (c)
        {
            case 'O':
            case 'Q':
            case 'D':
                normalized = '0';
                return true;
            case 'I':
            case 'L':
                normalized = '1';
                return true;
            case 'Z':
                normalized = '2';
                return true;
            case 'A':
                normalized = '4';
                return true;
            case 'S':
                normalized = '5';
                return true;
            case 'G':
                normalized = '6';
                return true;
            case 'T':
                normalized = '7';
                return true;
            case 'B':
                normalized = '8';
                return true;
            default:
                normalized = '\0';
                corrected = false;
                return false;
        }
    }
}
