namespace Musx.Core.Playback;

// Метаданные позволяют сопоставить публикации для подбора, но не заменяют их ID при воспроизведении.
public sealed record Recording(string Artist, string Title, long DurationMs)
{
    public const int DurationToleranceMs = 2_000;
    private static readonly string[] AudioSuffixes = [" (OFFICIAL AUDIO)", " [OFFICIAL AUDIO]", " (AUDIO)", " [AUDIO]"];

    public static Recording? Identify(string artist, string title, long durationMs, string kind)
    {
        if (kind != TrackKinds.Music || durationMs <= 0)
            return null;

        var name = WaveCandidate.NormalizeArtist(Normalize(artist));
        if (name is "" or "YOUTUBE" or "ЯНДЕКС МУЗЫКА")
            return null;

        var song = Normalize(title);
        if (song.StartsWith(name + " - ", StringComparison.Ordinal)
            || song.StartsWith(name + " – ", StringComparison.Ordinal)
            || song.StartsWith(name + " — ", StringComparison.Ordinal))
            song = song[(name.Length + 3)..];

        // Не убираем уточнения версии (live, remix, кавер и т. д.).
        var suffix = AudioSuffixes.FirstOrDefault(value => song.EndsWith(value, StringComparison.Ordinal));
        if (suffix is not null)
            song = song[..^suffix.Length];

        // Две одинаковые пометки о ремастере не определяют издание. Их связывает только проверенная пара.
        if (song.Length == 0 || song.Contains("REMASTER", StringComparison.Ordinal)
            || song.Contains("РЕМАСТЕР", StringComparison.Ordinal))
            return null;

        return new Recording(name, song, durationMs);
    }

    public bool Matches(Recording? other) => other is not null && Artist == other.Artist && Title == other.Title
        && Math.Abs(DurationMs - other.DurationMs) <= DurationToleranceMs;

    private static string Normalize(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
