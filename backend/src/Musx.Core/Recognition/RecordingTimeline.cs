using System.Numerics;

namespace Musx.Core.Recognition;

internal sealed class RecordingTimeline
{
    // Chromaprint algorithm 2 выдаёт один элемент на 1365 отсчётов при частоте 11 025 Гц.
    private const double StepMs = 1000d * (4096 / 3) / AudioFingerprint.SampleRate;
    private const int SpectrumStep = 1000 / SpectralComparison.FramesPerSecond;
    private const int MinimumOverlap = 32;
    private const int SearchSteps = 48;
    private readonly uint?[] values;
    private readonly int available;
    private readonly bool[] visited;

    public SpectrumFrame?[] Frames { get; }
    public bool Conflict { get; }

    public RecordingTimeline(RecordingProfile recording, CancellationToken token)
    {
        var end = recording.Fragments.Max(f => f.EndMs);
        values = new uint?[(int)Math.Ceiling(end / StepMs) + 1];
        Frames = new SpectrumFrame?[end / SpectrumStep + 1];
        visited = new bool[Frames.Length];
        foreach (var part in recording.Fragments.OrderBy(f => f.StartMs).ThenByDescending(f => f.EndMs))
        {
            token.ThrowIfCancellationRequested();
            var position = (int)Math.Round(part.StartMs / StepMs);
            for (var i = 0; i < part.Chromaprint.Length; i++)
                values[position + i] ??= part.Chromaprint[i];

            position = (int)Math.Round((double)part.StartMs / SpectrumStep);
            var mismatches = 0;
            for (var i = 0; i < part.Frames.Length; i++)
            {
                var index = position + i;
                var frame = part.Frames[i];
                if (visited[index])
                {
                    var existing = Frames[index];
                    var different = existing is null || frame is null
                        ? existing != frame
                        : existing.Distance(frame) > 0.3;
                    mismatches = different ? mismatches + 1 : 0;
                    Conflict |= mismatches >= SpectralComparison.FramesPerSecond;
                    continue;
                }

                visited[index] = true;
                Frames[index] = frame;
            }
        }

        available = values.Count(v => v.HasValue);
    }

    public bool Contradicts(RecordingTimeline other, double offsetSeconds, CancellationToken token)
    {
        // При неполном разборе отсутствие окна у одной стороны нельзя принимать за паузу.
        var shift = (int)Math.Round(offsetSeconds * SpectralComparison.FramesPerSecond);
        var end = Math.Min(Frames.Length, other.Frames.Length - shift);
        var i = Math.Max(0, -shift);
        while (i < end)
        {
            token.ThrowIfCancellationRequested();
            if (!visited[i] || !other.visited[i + shift])
            {
                i++;
                continue;
            }

            var start = i++;
            while (i < end && visited[i] && other.visited[i + shift])
                i++;

            if (i - start < 2 * SpectralComparison.FramesPerSecond)
                continue;

            var compared = SpectralComparison.Compare(Frames[start..i], other.Frames[(start + shift)..(i + shift)], 0, token);
            if (compared.OverlapSimilarity > 0 && (compared.StereoDistance > 0.15 || compared.LongestDifferenceMs >= 1000))
                return true;
        }

        return false;
    }

    public (double Score, double Seconds) Align(RecordingTimeline other, CancellationToken token)
    {
        var minimum = Math.Max(MinimumOverlap, 0.7 * Math.Min(available, other.available));
        var best = 0d;
        var offset = 0;
        for (var shift = -SearchSteps; shift <= SearchSteps; shift++)
        {
            token.ThrowIfCancellationRequested();
            var errors = 0;
            var overlap = 0;
            var end = Math.Min(values.Length, other.values.Length - shift);
            for (var i = Math.Max(0, -shift); i < end; i++)
            {
                if (values[i] is not { } a || other.values[i + shift] is not { } b)
                    continue;

                overlap++;
                errors += BitOperations.PopCount(a ^ b);
            }

            if (overlap < minimum)
                continue;

            var score = 1 - errors / (32d * overlap);
            if (score > best || score == best && Math.Abs(shift) < Math.Abs(offset))
            {
                best = score;
                offset = shift;
            }
        }

        return (best, offset * StepMs / 1000);
    }
}
