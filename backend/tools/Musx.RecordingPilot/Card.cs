using Musx.Core.Playback;

namespace Musx.RecordingPilot;

internal sealed record Card(string Artist, string Title, long DurationMs, string Kind = TrackKinds.Music,
    string? Alias = null, string? PreviousTitle = null, string? ExternalId = null)
{
    public bool Matches(Card other) => Recording.Identify(Artist, Title, DurationMs, Kind)
        ?.Matches(Recording.Identify(other.Artist, other.Title, other.DurationMs, other.Kind)) == true;

    public bool IsCandidate(Card other)
    {
        if (ExternalId is { Length: > 0 } && ExternalId == other.ExternalId)
            return true;

        if (Math.Abs(DurationMs - other.DurationMs) > Recording.DurationToleranceMs)
            return false;

        var artist = NormalizeArtist(Artist);
        var peer = NormalizeArtist(other.Artist);
        if (artist == "" || peer == "" || (artist != peer && artist != other.Alias?.ToUpperInvariant()
            && peer != Alias?.ToUpperInvariant()))
            return false;

        var title = ShortTitle();
        var second = other.ShortTitle();
        return title != "" && second != "" && (title == second || title == other.PreviousTitle?.ToUpperInvariant()
            || second == PreviousTitle?.ToUpperInvariant());
    }

    private static string NormalizeArtist(string name) =>
        WaveCandidate.NormalizeArtist(name.Trim().ToUpperInvariant());

    private string ShortTitle()
    {
        var title = Title.Trim().ToUpperInvariant();
        var name = NormalizeArtist(Artist);
        foreach (var suffix in new[] { $" – {name}", $" - {name}", " [4K UPGRADE]", " (OFFICIAL MUSIC VIDEO)" })
        {
            if (title.EndsWith(suffix, StringComparison.Ordinal))
                title = title[..^suffix.Length];
        }

        return title;
    }

    public static (Card A, Card B) Create(Example example, long durationA, long durationB)
    {
        var a = new Card($"Artist {example.Seed}", $"Test {example.Seed}", durationA, example.Kind);
        var b = a with { DurationMs = durationB };
        return example.Metadata switch
        {
            "same" => (a, b),
            "video" => (a, b with { Title = $"{b.Title} (Official Music Video) [4K UPGRADE] – {b.Artist}" }),
            "anonymous" => (a, b with { Artist = "", Title = "Трек из того самого эдита" }),
            "alias" => (a, b with { Artist = $"Исполнитель {example.Seed}", Alias = a.Artist }),
            "previous" => (a, b with { Title = "Новое название", PreviousTitle = a.Title }),
            "id" => (a with { ExternalId = a.Title }, b with { ExternalId = a.Title, Title = "Другое издание" }),
            "remix" => (a with { Title = a.Title + " (Remix)" }, b with { Title = b.Title + " (Remix)" }),
            _ => throw new InvalidDataException($"Неизвестная карточка {example.Metadata}.")
        };
    }
}
