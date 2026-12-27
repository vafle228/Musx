using Musx.Core.Catalog;
using Musx.Core.Playback;

namespace Musx.Core.Recognition;

internal sealed class RecordingCard
{
    private static readonly string[] Suffixes =
        [" 4K UPGRADE", " OFFICIAL MUSIC VIDEO", " OFFICIAL VIDEO", " OFFICIAL AUDIO", " MUSIC VIDEO", " AUDIO"];

    private readonly HashSet<string> artists;
    private readonly HashSet<string> titles;
    private readonly string? externalId;
    private readonly int duration;
    private readonly string[] versions;
    private readonly string edition;

    public bool Slowed => versions.Contains("slowed");
    public bool Faster => versions.Contains("sped");
    public bool Spatial => versions.Contains("spatial");
    public bool Mashup => versions.Contains("mashup");
    public bool Remix => versions.Contains("remix");

    public RecordingCard(RecordingProfile profile)
    {
        externalId = profile.ExternalId;
        duration = profile.DurationMs;
        artists = (profile.Aliases ?? []).Append(profile.Artist)
            .Select(name => Normalize(WaveCandidate.NormalizeArtist(name.Trim())))
            .Where(name => name is not ("" or "YOUTUBE" or "ЯНДЕКС МУЗЫКА")).ToHashSet();
        titles = (profile.PreviousTitles ?? []).Append(profile.Title)
            .Select(ShortTitle).Where(title => title.Length > 0).ToHashSet();

        edition = RecordingVersion.Edition(profile.Title, profile.Version);
        versions = RecordingVersion.Markers(profile.Title + " " + profile.Version);
    }

    public bool IsCandidate(RecordingCard other) =>
        !string.IsNullOrWhiteSpace(externalId) && externalId.Equals(other.externalId, StringComparison.OrdinalIgnoreCase)
        || SameDuration(other) && artists.Overlaps(other.artists) && titles.Overlaps(other.titles);

    public bool SameDuration(RecordingCard other) => duration > 0 && other.duration > 0
        && Math.Abs((long)duration - other.duration) <= Recording.DurationToleranceMs;

    public bool SameVersion(RecordingCard other) =>
        versions.SequenceEqual(other.versions) && CompatibleEdition(other);

    public bool CanBeSourceOf(RecordingCard other) =>
        Remix == other.Remix && artists.Overlaps(other.artists) && CompatibleEdition(other)
        && versions.All(other.versions.Contains);

    private bool CompatibleEdition(RecordingCard other) =>
        edition == other.edition || edition == "" || other.edition == "";

    private string ShortTitle(string title)
    {
        var value = Normalize(title);
        foreach (var name in artists)
        {
            if (value.StartsWith(name + " ", StringComparison.Ordinal))
                value = value[(name.Length + 1)..];
            if (value.EndsWith(" " + name, StringComparison.Ordinal))
                value = value[..^(name.Length + 1)];
        }

        foreach (var suffix in Suffixes)
        {
            if (value.EndsWith(suffix, StringComparison.Ordinal))
                value = value[..^suffix.Length];
        }

        return value;
    }

    private static string Normalize(string value)
    {
        var chars = value.ToUpperInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
