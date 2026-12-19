namespace Musx.Core.Playback;

internal sealed class WaveRecordings
{
    private const int DurationBucketMs = Recording.DurationToleranceMs + 1;

    private readonly Dictionary<string, WaveTrack> tracks = [];
    private readonly Dictionary<(string Artist, string Title, long Bucket), (Recording Recording, string Id)> songs = [];

    public WaveRecordings(IEnumerable<WaveCandidate> candidates)
    {
        // Название или канал при подготовке могут отличаться от выдачи. Один ID
        // связывает обе карточки и найденные по ним копии ещё до подсчёта истории.
        var aliases = new Dictionary<string, string>();
        var cards = candidates.DistinctBy(item => (item.TrackId, item.Recording))
            .OrderBy(item => item.Recording?.DurationMs);
        foreach (var card in cards)
        {
            GetOrAdd(card.TrackId, card.ArtistKey);
            if (card.Recording is not { } recording)
                continue;

            // Сравниваем с самой короткой версией в группе. Промежуточная
            // длительность 182 с не объединяет записи длиной 180 и 184 с.
            if (Match(recording) is not { } match)
            {
                songs.Add((recording.Artist, recording.Title, recording.DurationMs / DurationBucketMs),
                    (recording, card.TrackId));
                continue;
            }

            var id = Resolve(aliases, card.TrackId);
            var original = Resolve(aliases, match);
            if (id != original)
                aliases[id] = original;
        }

        foreach (var id in aliases.Keys)
            tracks[id] = tracks[Resolve(aliases, id)];
    }

    public WaveTrack? Find(string id) => tracks.GetValueOrDefault(id);

    public WaveTrack? Find(WaveCandidate candidate) => Find(candidate.TrackId)
        ?? (candidate.Recording is { } recording && Match(recording) is { } id ? tracks[id] : null);

    public WaveTrack GetOrAdd(string id, string artist = "")
    {
        if (!tracks.TryGetValue(id, out var track))
            tracks[id] = track = new WaveTrack(artist);

        return track;
    }

    private static string Resolve(Dictionary<string, string> aliases, string id)
    {
        var original = id;
        while (aliases.TryGetValue(original, out var next))
            original = next;

        if (id != original)
            aliases[id] = original;

        return original;
    }

    private string? Match(Recording recording)
    {
        // Соседние диапазоны пересекают допуск в две секунды.
        var bucket = recording.DurationMs / DurationBucketMs;
        for (var offset = -1; offset <= 1; offset++)
        {
            if (songs.TryGetValue((recording.Artist, recording.Title, bucket + offset), out var song)
                && recording.Matches(song.Recording))
                return song.Id;
        }

        return null;
    }
}
