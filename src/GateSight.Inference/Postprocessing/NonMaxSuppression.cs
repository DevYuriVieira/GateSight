using GateSight.Domain.Consensus;

namespace GateSight.Inference.Postprocessing;

public readonly record struct Detection(BoundingBox Box, float Confidence, int ClassId = 0);

public static class NonMaxSuppression
{
    public static int FilterInPlace(
        Span<Detection> detections,
        float iouThreshold = 0.45f,
        float minConfidence = 0.45f)
    {
        if (detections.IsEmpty)
        {
            return 0;
        }

        var validCount = 0;
        for (var i = 0; i < detections.Length; i++)
        {
            var d = detections[i];
            if (float.IsFinite(d.Confidence) &&
                d.Confidence >= minConfidence &&
                float.IsFinite(d.Box.X) &&
                float.IsFinite(d.Box.Y) &&
                float.IsFinite(d.Box.Width) &&
                float.IsFinite(d.Box.Height) &&
                d.Box.Width > 0f &&
                d.Box.Height > 0f)
            {
                detections[validCount++] = d;
            }
        }

        if (validCount <= 1)
        {
            return validCount;
        }

        var active = detections[..validCount];

        for (var i = 1; i < active.Length; i++)
        {
            var current = active[i];
            var j = i - 1;
            while (j >= 0 && active[j].Confidence < current.Confidence)
            {
                active[j + 1] = active[j];
                j--;
            }

            active[j + 1] = current;
        }

        var keptCount = 0;
        for (var i = 0; i < active.Length; i++)
        {
            var candidate = active[i];
            var suppressed = false;

            for (var k = 0; k < keptCount; k++)
            {
                if (active[k].ClassId == candidate.ClassId &&
                    ComputeIoU(active[k].Box, candidate.Box) > iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                active[keptCount++] = candidate;
            }
        }

        return keptCount;
    }

    public static float ComputeIoU(BoundingBox a, BoundingBox b)
    {
        var ax2 = a.X + a.Width;
        var ay2 = a.Y + a.Height;
        var bx2 = b.X + b.Width;
        var by2 = b.Y + b.Height;

        var interX1 = MathF.Max(a.X, b.X);
        var interY1 = MathF.Max(a.Y, b.Y);
        var interX2 = MathF.Min(ax2, bx2);
        var interY2 = MathF.Min(ay2, by2);

        var interW = MathF.Max(0f, interX2 - interX1);
        var interH = MathF.Max(0f, interY2 - interY1);
        var interArea = interW * interH;

        if (interArea <= 0f)
        {
            return 0f;
        }

        var areaA = MathF.Max(0f, a.Width) * MathF.Max(0f, a.Height);
        var areaB = MathF.Max(0f, b.Width) * MathF.Max(0f, b.Height);
        var unionArea = areaA + areaB - interArea;

        return unionArea <= 0f ? 0f : interArea / unionArea;
    }
}
