namespace Musx.Core.Playback;

// Последовательные пары начала и конца участка дорожки в миллисекундах.
public static class PlayedRanges
{
    public static bool IsValid(long[]? ranges, long listenedMs)
    {
        if (ranges is null)
            return true;

        if (ranges.Length % 2 != 0)
            return false;

        var previous = 0L;
        for (var i = 0; i < ranges.Length; i += 2)
        {
            var start = ranges[i];
            var end = ranges[i + 1];
            if (start < previous || start >= end)
                return false;

            listenedMs -= end - start;
            if (listenedMs < 0)
                return false;

            previous = end;
        }

        return true;
    }

    internal static long Duration(long[] ranges, long durationMs)
    {
        var total = 0L;
        for (var i = 0; i < ranges.Length && ranges[i] < durationMs; i += 2)
            total += Math.Min(ranges[i + 1], durationMs) - ranges[i];

        return total;
    }

    // Устройства могут воспроизвести часть одной и той же записи повторно.
    internal static long[] Merge(long[] first, long[]? second)
    {
        if (second is null || second.Length == 0)
            return first;

        if (first.Length == 0)
            return second;

        var merged = new List<long>(first.Length + second.Length);
        var i = 0;
        var j = 0;
        while (i < first.Length || j < second.Length)
        {
            var left = j == second.Length || i < first.Length && first[i] <= second[j];
            var start = left ? first[i++] : second[j++];
            var end = left ? first[i++] : second[j++];
            if (merged.Count == 0 || start > merged[^1])
            {
                merged.Add(start);
                merged.Add(end);
            }
            else
                merged[^1] = Math.Max(merged[^1], end);
        }

        return merged.ToArray();
    }
}
