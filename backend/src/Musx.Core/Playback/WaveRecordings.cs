using Musx.Core.Catalog;

namespace Musx.Core.Playback;

internal sealed class WaveRecordings
{
    private const int DurationBucketMs = Recording.DurationToleranceMs + 1;

    private readonly CatalogSnapshot catalog;
    private readonly WaveRecordings? profile;
    private readonly Dictionary<string, WaveTrack> tracks = [];
    private readonly Dictionary<string, string> aliases = [];
    private readonly Dictionary<string, HashSet<string>> merged = [];
    private readonly Dictionary<(string Artist, string Title, long Bucket), List<(Recording Recording, string Id)>> songs = [];

    public WaveRecordings(IEnumerable<WaveCandidate> candidates, CatalogSnapshot catalog, WaveRecordings? profile = null)
    {
        this.catalog = catalog;
        this.profile = profile;
        // Название или канал при подготовке могут отличаться от выдачи. Один ID
        // связывает обе карточки и найденные по ним копии ещё до подсчёта истории.
        var cards = candidates.DistinctBy(item => (item.TrackId, item.Recording))
            .OrderBy(item => item.Recording?.DurationMs);
        foreach (var card in cards)
        {
            GetOrAdd(card.TrackId, card.ArtistKey);
            if (!catalog.Available || card.Recording is not { } recording)
                continue;

            // Сравниваем с самой короткой версией в группе. Промежуточная
            // длительность 182 с не объединяет записи длиной 180 и 184 с.
            var id = Resolve(Key(card.TrackId));
            if (Match(id, recording) is not { } original)
            {
                var key = (recording.Artist, recording.Title, recording.DurationMs / DurationBucketMs);
                if (!songs.TryGetValue(key, out var bucket))
                    songs[key] = bucket = [];
                bucket.Add((recording, id));
                continue;
            }

            if (id != original)
                Join(id, original);
        }
    }

    public WaveTrack? Find(string id) => tracks.GetValueOrDefault(Resolve(Key(id)));

    public WaveTrack? Find(WaveCandidate candidate)
    {
        var key = Resolve(Key(candidate.TrackId));
        if (tracks.TryGetValue(key, out var known))
            return known;
        if (candidate.Recording is not { } recording || Match(key, recording) is not { } id)
            return null;

        // Радио приходит после расчёта профиля. Следующие кандидаты должны учитывать
        // уже найденные в этой выдаче совпадения и запреты на их объединение.
        Join(key, id);

        return tracks[id];
    }

    public WaveTrack GetOrAdd(string id, string artist = "")
    {
        id = Resolve(Key(id));
        if (!tracks.TryGetValue(id, out var track))
            tracks[id] = track = new WaveTrack(artist);

        return track;
    }

    private string Key(string id)
    {
        var key = catalog.Group(id) ?? id;

        return profile?.Resolve(key) ?? key;
    }

    private void Join(string id, string original)
    {
        aliases[id] = original;
        if (!catalog.HasRules)
            return;

        if (!merged.TryGetValue(original, out var members))
            merged[original] = members = [original];
        if (merged.Remove(id, out var joined))
            members.UnionWith(joined);
        else
            members.Add(id);
    }

    private string Resolve(string id)
    {
        var original = id;
        while (aliases.TryGetValue(original, out var next))
            original = next;

        if (id != original)
            aliases[id] = original;

        return original;
    }

    private string? Match(string id, Recording recording)
    {
        // Соседние диапазоны пересекают допуск в две секунды.
        var bucket = recording.DurationMs / DurationBucketMs;
        for (var offset = -1; offset <= 1; offset++)
        {
            if (!songs.TryGetValue((recording.Artist, recording.Title, bucket + offset), out var options))
                continue;

            foreach (var song in options)
            {
                if (!recording.Matches(song.Recording))
                    continue;

                var original = Resolve(song.Id);
                if (id == original || !catalog.HasRules || CanCombine(id, original))
                    return original;
            }
        }

        return null;
    }

    private bool CanCombine(string left, string right)
    {
        // Если A и C явно разделены, похожая карточка B не должна объединить их через A ~ B ~ C.
        if (merged.TryGetValue(left, out var group))
            return group.All(id => Allows(id, right));

        return Allows(left, right);
    }

    private bool Allows(string id, string right) =>
        merged.TryGetValue(right, out var group)
            ? group.All(other => AllowsPair(id, other))
            : AllowsPair(id, right);

    // В очереди и в радио может остаться только один представитель уже собранной группы.
    private bool AllowsPair(string left, string right) =>
        profile?.CanCombine(left, right) ?? catalog.Same(left, right) != false;
}
