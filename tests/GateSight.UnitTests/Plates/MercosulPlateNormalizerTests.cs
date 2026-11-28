using GateSight.Domain.Plates;
using Xunit;

namespace GateSight.UnitTests.Plates;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class MercosulPlateNormalizerTests
{
    [Theory]
    [InlineData("ABC1D23", "ABC1D23", PlateFormat.Mercosul, 0)]
    [InlineData("abc1d23", "ABC1D23", PlateFormat.Mercosul, 0)]
    [InlineData("ABC-1D23", "ABC1D23", PlateFormat.Mercosul, 0)]
    [InlineData("  ABC · 1D23  ", "ABC1D23", PlateFormat.Mercosul, 0)]
    [InlineData("ABC1234", "ABC1234", PlateFormat.Legacy, 0)]
    [InlineData("abc-1234", "ABC1234", PlateFormat.Legacy, 0)]
    [InlineData("XYZ9999", "XYZ9999", PlateFormat.Legacy, 0)]
    public void Normalize_ValidCleanPlates_SucceedsWithZeroCorrections(
        string raw,
        string expectedPlate,
        PlateFormat expectedFormat,
        int expectedCorrections)
    {
        var result = MercosulPlateNormalizer.Normalize(raw.AsSpan(), rawConfidence: 0.95);

        Assert.True(result.IsValid);
        Assert.Equal(expectedPlate, result.NormalizedPlate);
        Assert.Equal(expectedFormat, result.Format);
        Assert.Equal(expectedCorrections, result.CorrectionCount);
        Assert.Equal(0.95, result.AdjustedConfidence, precision: 6);
    }

    [Theory]
    [InlineData("0BC1D23", "OBC1D23", 1)]
    [InlineData("1BC1D23", "IBC1D23", 1)]
    [InlineData("2BC1D23", "ZBC1D23", 1)]
    [InlineData("4BC1D23", "ABC1D23", 1)]
    [InlineData("5BC1D23", "SBC1D23", 1)]
    [InlineData("6BC1D23", "GBC1D23", 1)]
    [InlineData("A8C1D23", "ABC1D23", 1)]
    [InlineData("08C1D23", "OBC1D23", 2)]
    public void Normalize_LetterPositions012_CorrectsOcrConfusion(
        string raw,
        string expected,
        int expectedCorrections)
    {
        var result = MercosulPlateNormalizer.Normalize(raw.AsSpan(), rawConfidence: 0.90);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.NormalizedPlate);
        Assert.Equal(PlateFormat.Mercosul, result.Format);
        Assert.Equal(expectedCorrections, result.CorrectionCount);
        Assert.Equal(0.90 * (1.0 - 0.03 * expectedCorrections), result.AdjustedConfidence, precision: 6);
    }

    [Theory]
    [InlineData("ABCOD23", "ABC0D23", 1)]
    [InlineData("ABCQD23", "ABC0D23", 1)]
    [InlineData("ABCDD23", "ABC0D23", 1)]
    [InlineData("ABCID23", "ABC1D23", 1)]
    [InlineData("ABCLD23", "ABC1D23", 1)]
    [InlineData("ABCZD23", "ABC2D23", 1)]
    [InlineData("ABCAD23", "ABC4D23", 1)]
    [InlineData("ABCSD23", "ABC5D23", 1)]
    [InlineData("ABCGD23", "ABC6D23", 1)]
    [InlineData("ABCTD23", "ABC7D23", 1)]
    [InlineData("ABCBD23", "ABC8D23", 1)]
    [InlineData("ABC1DZB", "ABC1D28", 2)]
    [InlineData("ABC1D2O", "ABC1D20", 1)]
    public void Normalize_DigitPositions356_CorrectsOcrConfusion(
        string raw,
        string expected,
        int expectedCorrections)
    {
        var result = MercosulPlateNormalizer.Normalize(raw.AsSpan(), rawConfidence: 0.88);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.NormalizedPlate);
        Assert.Equal(PlateFormat.Mercosul, result.Format);
        Assert.Equal(expectedCorrections, result.CorrectionCount);
        Assert.Equal(0.88 * (1.0 - 0.03 * expectedCorrections), result.AdjustedConfidence, precision: 6);
    }

    [Theory]
    [InlineData("ABC1O23", "ABC1O23", PlateFormat.Mercosul)]
    [InlineData("ABC1023", "ABC1023", PlateFormat.Legacy)]
    [InlineData("ABC1I23", "ABC1I23", PlateFormat.Mercosul)]
    [InlineData("ABC1123", "ABC1123", PlateFormat.Legacy)]
    [InlineData("ABC1B23", "ABC1B23", PlateFormat.Mercosul)]
    [InlineData("ABC1823", "ABC1823", PlateFormat.Legacy)]
    [InlineData("ABC1S23", "ABC1S23", PlateFormat.Mercosul)]
    [InlineData("ABC1523", "ABC1523", PlateFormat.Legacy)]
    public void Normalize_Position4_PreservesCharacterAndDeterminesFormatWithoutCorrection(
        string raw,
        string expected,
        PlateFormat expectedFormat)
    {
        var result = MercosulPlateNormalizer.Normalize(raw.AsSpan(), rawConfidence: 0.92);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.NormalizedPlate);
        Assert.Equal(expectedFormat, result.Format);
        Assert.Equal(0, result.CorrectionCount);
    }

    [Fact]
    public void Normalize_MoreThanMaxCorrections_ReturnsInvalidByDefaultAndCanBeConfigured()
    {
        // 3 corrections: 0->O, 8->B, O->0
        const string heavilyDegraded = "08C1D2O";

        var defaultResult = MercosulPlateNormalizer.Normalize(heavilyDegraded.AsSpan(), rawConfidence: 0.90);
        Assert.False(defaultResult.IsValid);
        Assert.Null(defaultResult.NormalizedPlate);

        var relaxedResult = MercosulPlateNormalizer.Normalize(heavilyDegraded.AsSpan(), rawConfidence: 0.90, maxCorrections: 3);
        Assert.True(relaxedResult.IsValid);
        Assert.Equal("OBC1D20", relaxedResult.NormalizedPlate);
        Assert.Equal(3, relaxedResult.CorrectionCount);
        Assert.Equal(0.90 * 0.91, relaxedResult.AdjustedConfidence, precision: 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABC1D2")]
    [InlineData("ABC1D234")]
    [InlineData("3BC1D23")] // 3 cannot map to a letter
    [InlineData("7BC1D23")] // 7 cannot map to a letter
    [InlineData("9BC1D23")] // 9 cannot map to a letter
    [InlineData("ABCKD23")] // K cannot map to a digit
    [InlineData("ABC1DX3")] // X cannot map to a digit
    [InlineData("ÁBC1D23")] // non-ASCII letter
    [InlineData("NOISE-999999")]
    public void Normalize_InvalidInputs_ReturnsInvalid(string raw)
    {
        var result = MercosulPlateNormalizer.Normalize(raw.AsSpan(), rawConfidence: 0.99);

        Assert.False(result.IsValid);
        Assert.Null(result.NormalizedPlate);
        Assert.Equal(PlateFormat.Unknown, result.Format);
        Assert.Equal(0, result.CorrectionCount);
        Assert.Equal(0.0, result.AdjustedConfidence);
    }

    [Fact]
    public void Normalize_InvalidInput_AllocatesZeroBytes()
    {
        ReadOnlySpan<char> noise = "NOISE-999999".AsSpan();

        // Warm up JIT
        _ = MercosulPlateNormalizer.Normalize(noise, 0.90);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = MercosulPlateNormalizer.Normalize(noise, 0.90);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.False(result.IsValid);
        Assert.Equal(0, after - before);
    }

    [Fact]
    public void TryNormalize_ValidInputIntoStackallocSpan_AllocatesZeroBytes()
    {
        ReadOnlySpan<char> input = "A8C-1D2O".AsSpan();
        Span<char> dest = stackalloc char[MercosulPlateNormalizer.PlateLength];

        // Warm up JIT
        _ = MercosulPlateNormalizer.TryNormalize(input, dest, 0.95, out _, out _, out _);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var ok = MercosulPlateNormalizer.TryNormalize(input, dest, 0.95, out var format, out var corrections, out var confidence);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(ok);
        Assert.Equal(PlateFormat.Mercosul, format);
        Assert.Equal(2, corrections);
        Assert.Equal(0.95 * 0.94, confidence, precision: 6);
        Assert.True(dest.SequenceEqual("ABC1D20".AsSpan()));
        Assert.Equal(0, after - before);
    }

    [Fact]
    public void LicensePlate_TryParseAndParse_WorkAsExpected()
    {
        Assert.True(LicensePlate.TryParse("abc-1d23", out var plate));
        Assert.Equal("ABC1D23", plate.Value);
        Assert.Equal(PlateFormat.Mercosul, plate.Format);

        Assert.Throws<FormatException>(() => LicensePlate.Parse("INVALID"));
    }
}
