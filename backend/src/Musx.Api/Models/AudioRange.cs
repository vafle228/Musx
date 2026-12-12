using System.Net.Http.Headers;

namespace Musx.Api.Models;

internal readonly record struct AudioRange(long Start, long End)
{
    public long Length => End - Start + 1;

    public static AudioRange? Parse(string? value, long size)
    {
        if (value is null)
            return new AudioRange(0, size - 1);

        if (!RangeHeaderValue.TryParse(value, out var range)
            || range.Ranges.Count != 1
            || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase))
            return null;

        var part = range.Ranges.Single();
        if (part.From is long start)
        {
            var end = Math.Min(part.To ?? size - 1, size - 1);

            return start <= end ? new AudioRange(start, end) : null;
        }

        // Суффикс bytes=-N запрашивает последние N байтов.
        var length = part.To.GetValueOrDefault();

        return length > 0 ? new AudioRange(Math.Max(0, size - length), size - 1) : null;
    }
}
