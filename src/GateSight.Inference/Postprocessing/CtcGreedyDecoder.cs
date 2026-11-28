namespace GateSight.Inference.Postprocessing;

public readonly record struct CtcDecodeResult(string Text, double AverageConfidence);

public static class CtcGreedyDecoder
{
    public static CtcDecodeResult Decode(
        ReadOnlySpan<float> logits,
        int timeSteps,
        int numClasses,
        ReadOnlySpan<char> alphabet,
        int blankIndex = 0)
    {
        if (timeSteps <= 0 || numClasses <= 0)
        {
            return new CtcDecodeResult(string.Empty, 0.0);
        }

        if ((uint)blankIndex >= (uint)numClasses)
        {
            throw new ArgumentOutOfRangeException(nameof(blankIndex), "Blank index must be within [0, numClasses).");
        }

        if (logits.Length < (long)timeSteps * numClasses)
        {
            throw new ArgumentException("Logits length is smaller than timeSteps * numClasses.", nameof(logits));
        }

        Span<char> buffer = timeSteps <= 256 ? stackalloc char[timeSteps] : new char[timeSteps];
        var charCount = 0;
        var confidenceSum = 0.0;
        var previousClass = -1;

        for (var t = 0; t < timeSteps; t++)
        {
            var row = logits.Slice(t * numClasses, numClasses);

            var bestClass = -1;
            var maxLogit = float.NegativeInfinity;
            var hasNaN = false;

            for (var c = 0; c < numClasses; c++)
            {
                var val = row[c];
                if (float.IsNaN(val))
                {
                    hasNaN = true;
                    break;
                }

                if (val > maxLogit)
                {
                    maxLogit = val;
                    bestClass = c;
                }
            }

            if (hasNaN || bestClass < 0 || float.IsInfinity(maxLogit))
            {
                previousClass = blankIndex;
                continue;
            }

            if (bestClass != blankIndex && bestClass != previousClass)
            {
                var alphabetIndex = bestClass > blankIndex ? bestClass - 1 : bestClass;
                if ((uint)alphabetIndex < (uint)alphabet.Length)
                {
                    var expSum = 0.0;
                    for (var c = 0; c < numClasses; c++)
                    {
                        expSum += Math.Exp(row[c] - maxLogit);
                    }

                    buffer[charCount++] = alphabet[alphabetIndex];
                    confidenceSum += expSum > 0.0 && double.IsFinite(expSum) ? 1.0 / expSum : 0.0;
                }
            }

            previousClass = bestClass;
        }

        if (charCount == 0)
        {
            return new CtcDecodeResult(string.Empty, 0.0);
        }

        return new CtcDecodeResult(new string(buffer[..charCount]), confidenceSum / charCount);
    }
}
