namespace AIplayer.Capture;

/// <summary>Pixel matching kept separate from Win32 scrolling so its behavior is deterministic.</summary>
internal static class ScrollingCaptureStitcher
{
    public static bool AreEquivalent(byte[] first, byte[] second, int width, int height)
    {
        Validate(first, second, width, height);
        long difference = 0;
        var samples = 0;
        for (var y = 0; y < height; y += 20)
        for (var x = 0; x < width; x += 20)
        {
            var index = (y * width + x) * 4;
            difference += ColorDistance(first, index, second, index);
            samples++;
        }

        return samples == 0 || difference / (double)(samples * 3) < 1.5;
    }

    public static int FindVerticalShift(byte[] previous, byte[] current, int width, int height)
    {
        Validate(previous, current, width, height);
        var minimumShift = Math.Max(12, height / 60);
        var maximumShift = Math.Max(minimumShift, height * 2 / 3);
        var bestShift = 0;
        var bestScore = 0.0;
        for (var shift = minimumShift; shift <= maximumShift; shift += 4)
        {
            var score = ScoreShift(previous, current, width, height, shift);
            if (score <= bestScore) continue;
            bestScore = score;
            bestShift = shift;
        }

        if (bestShift == 0) return 0;
        var coarseShift = bestShift;
        for (var shift = Math.Max(minimumShift, coarseShift - 3); shift <= Math.Min(maximumShift, coarseShift + 3); shift++)
        {
            var score = ScoreShift(previous, current, width, height, shift);
            if (score <= bestScore) continue;
            bestScore = score;
            bestShift = shift;
        }

        return bestScore >= 0.52 ? bestShift : 0;
    }

    public static byte[] CopyBottomRows(byte[] pixels, int width, int height, int rowCount)
    {
        if (rowCount <= 0 || rowCount > height) throw new ArgumentOutOfRangeException(nameof(rowCount));
        var rowBytes = checked(width * 4);
        var result = new byte[checked(rowBytes * rowCount)];
        Buffer.BlockCopy(pixels, checked((height - rowCount) * rowBytes), result, 0, result.Length);
        return result;
    }

    private static double ScoreShift(byte[] previous, byte[] current, int width, int height, int shift)
    {
        // Browser tabs, address bars, and sticky page headers do not move. Ignore the upper
        // part of the window and pixels that stayed fixed at the same screen coordinate.
        var topMargin = Math.Max(4, height / 6);
        var bottom = height - shift - Math.Max(4, height / 16);
        var left = Math.Max(2, width / 10);
        var right = width - left;
        var informative = 0;
        var matches = 0;
        for (var y = topMargin; y < bottom; y += 7)
        for (var x = left; x < right; x += 14)
        {
            var sameIndex = (y * width + x) * 4;
            if (ColorDistance(previous, sameIndex, current, sameIndex) < 18) continue;
            var previousIndex = ((y + shift) * width + x) * 4;
            var neighborIndex = ((y + shift) * width + Math.Max(0, x - 2)) * 4;
            if (ColorDistance(previous, previousIndex, previous, neighborIndex) < 24) continue;
            informative++;
            var currentIndex = (y * width + x) * 4;
            if (ColorDistance(previous, previousIndex, current, currentIndex) <= 36) matches++;
        }

        return informative < 25 ? 0 : matches / (double)informative;
    }

    private static int ColorDistance(byte[] first, int firstIndex, byte[] second, int secondIndex) =>
        Math.Abs(first[firstIndex] - second[secondIndex]) +
        Math.Abs(first[firstIndex + 1] - second[secondIndex + 1]) +
        Math.Abs(first[firstIndex + 2] - second[secondIndex + 2]);

    private static void Validate(byte[] first, byte[] second, int width, int height)
    {
        var expected = checked(width * height * 4);
        if (width <= 0 || height <= 0 || first.Length < expected || second.Length < expected)
            throw new ArgumentException("Pixel buffers do not match the supplied dimensions.");
    }
}
