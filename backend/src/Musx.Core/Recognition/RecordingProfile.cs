namespace Musx.Core.Recognition;

public sealed record RecordingProfile(
    string Title,
    string Artist,
    int DurationMs,
    IReadOnlyList<AudioFingerprint> Fragments,
    string? ExternalId = null,
    string[]? Aliases = null,
    string[]? PreviousTitles = null,
    string? Version = null)
{
    // Проверенные интервалы полуоткрытые. Пробел даже между двумя одинаковыми началами и концами не закрываем.
    public int CoveredMs
    {
        get
        {
            var covered = 0;
            var end = 0;
            foreach (var fragment in Fragments.OrderBy(f => f.StartMs))
            {
                var next = Math.Min(fragment.EndMs, DurationMs);
                covered += Math.Max(0, next - Math.Max(end, fragment.StartMs));
                end = Math.Max(end, next);
            }

            return covered;
        }
    }
}
