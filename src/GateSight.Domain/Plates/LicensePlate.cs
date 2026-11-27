namespace GateSight.Domain.Plates;

public readonly record struct LicensePlate
{
    public string Value { get; }
    public PlateFormat Format { get; }

    private LicensePlate(string value, PlateFormat format)
    {
        Value = value;
        Format = format;
    }

    public static bool TryParse(
        ReadOnlySpan<char> rawInput,
        out LicensePlate plate,
        int maxCorrections = MercosulPlateNormalizer.DefaultMaxCorrections)
    {
        var result = MercosulPlateNormalizer.Normalize(rawInput, rawConfidence: 1.0, maxCorrections: maxCorrections);
        if (!result.IsValid || result.NormalizedPlate is null)
        {
            plate = default;
            return false;
        }

        plate = new LicensePlate(result.NormalizedPlate, result.Format);
        return true;
    }

    public static LicensePlate Parse(
        ReadOnlySpan<char> rawInput,
        int maxCorrections = MercosulPlateNormalizer.DefaultMaxCorrections)
    {
        if (!TryParse(rawInput, out var plate, maxCorrections))
        {
            throw new FormatException($"Invalid Brazilian license plate: '{rawInput.ToString()}'.");
        }

        return plate;
    }

    public override string ToString() => Value ?? string.Empty;
}
