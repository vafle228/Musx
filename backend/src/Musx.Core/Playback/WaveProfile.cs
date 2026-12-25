using Musx.Core.Catalog;
using Musx.Core.Entities;

namespace Musx.Core.Playback;

public sealed class WaveProfile
{
    private const int ArtistGap = 7;
    private const int RecordingGap = 50;
    private const double TasteHalfWeightAfter = 10;
    private const double ImportedArtistWeight = 0.15;

    private readonly WaveRecordings recordings;
    private readonly WaveSession session;
    private readonly string[] categories;
    private readonly WaveCandidate[] lastTracks;
    private readonly string mode;
    private readonly DateTimeOffset now;
    private readonly Random random;
    private readonly int protectedFrom;
    private readonly int lastQualifyingPlay;
    private readonly Dictionary<string, double> artists = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownArtists = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WaveTaste> tasteTracks = [];
    private readonly ILookup<(string Artist, string Title), WaveTaste> tasteRecordings;
    private readonly Dictionary<string, double> tasteArtists = new(StringComparer.OrdinalIgnoreCase);
    private readonly double tasteWeight;

    public DateTimeOffset? LastSoundAt => session.LastSoundAt;
    public double CurrentWeight => session.Weight;
    public CatalogSnapshot Catalog { get; }

    public WaveProfile(
        IEnumerable<Listening> history,
        IEnumerable<WaveFeedback> feedback,
        IEnumerable<string> likes,
        IEnumerable<WaveCandidate> skips,
        DateTimeOffset now,
        IEnumerable<WaveCandidate>? known = null,
        IEnumerable<WaveTaste>? taste = null,
        string mode = WaveModes.Balanced,
        DateTimeOffset? modeSince = null,
        DateTimeOffset? moodSince = null,
        Random? random = null,
        IEnumerable<WaveImport>? imports = null,
        IReadOnlyList<WaveCandidate>? hints = null,
        CatalogSnapshot? catalog = null)
    {
        this.mode = mode;
        this.now = now;
        this.random = random ?? Random.Shared;
        Catalog = catalog ?? CatalogSnapshot.Empty;
        var local = WavePlay.Read(history, now);
        session = new WaveSession(local, now, moodSince);
        categories = local.Where(play => WaveCategories.IsValid(play.Category) && (modeSince is null || play.StartedAt >= modeSince))
            .Select(play => play.Category!).TakeLast(WaveMix.Window).ToArray();
        lastTracks = local.TakeLast(ArtistGap).Select(play => play.Track).ToArray();

        var external = (imports ?? []).Where(row => row.StartedAt is null || row.StartedAt <= now)
            .DistinctBy(row => row.EventId).Select(WavePlay.FromImport);
        var plays = imports is null ? local : local.Concat(external).OrderBy(play => play.StartedAt).ToArray();
        var skipped = skips.ToArray();
        var originals = plays.Where(play => play.CatalogRecording is not null)
            .Select(play => play.Track with { Recording = play.CatalogRecording });
        recordings = new WaveRecordings((known ?? []).Concat(plays.Select(play => play.Track))
            .Concat(originals).Concat(skipped).Concat(hints ?? []), Catalog);
        var heard = new HashSet<WaveTrack>();
        var listens = 0;
        foreach (var (position, play) in plays.Index())
        {
            var track = recordings.GetOrAdd(play.Track.TrackId);
            track.Listen(play, position, now);
            heard.Add(track);
            var artist = play.Track.ArtistKey;
            if (play.Candidate || play.Familiar)
                listens++;

            if (track.Category != WaveCategories.New)
                knownArtists.Add(artist);

            var weight = play.EarlySkip ? -2 : play.Weight(now);
            artists[artist] = artists.GetValueOrDefault(artist) + weight;
        }

        // Последние засчитанные включения разных записей образуют общую границу.
        // Ранний пропуск сдвигает отсчёт самой записи, но не эту границу.
        var positions = heard.Select(track => track.LastQualifyingPlay).Where(index => index >= 0)
            .OrderDescending().Take(RecordingGap).ToArray();
        protectedFrom = positions.Length == RecordingGap ? positions[^1] : 0;
        lastQualifyingPlay = positions.FirstOrDefault(-1);

        foreach (var id in likes)
        {
            var track = recordings.GetOrAdd(id);
            track.Liked = true;
            knownArtists.Add(track.Artist);
        }

        foreach (var skip in skipped)
        {
            recordings.GetOrAdd(skip.TrackId).Excluded = true;
            artists[skip.ArtistKey] = Math.Min(0, artists.GetValueOrDefault(skip.ArtistKey)) - 2;
        }

        foreach (var reaction in feedback)
        {
            recordings.GetOrAdd(reaction.TrackId).Excluded = true;
            artists[WaveCandidate.NormalizeArtist(reaction.Artist)] = -4;
        }

        // Вкус меняет подбор похожих песен. Только лайки и история делают саму запись знакомой.
        tasteWeight = 1 / (1 + listens / TasteHalfWeightAfter);
        foreach (var signal in taste ?? [])
        {
            var track = signal.Track;
            if (signal.Positive && (!Allows(track) || artists.GetValueOrDefault(track.ArtistKey) < 0))
                continue;

            tasteArtists[track.ArtistKey] = tasteArtists.GetValueOrDefault(track.ArtistKey)
                + (signal.Positive ? 0.75 : -1);
            if (!signal.ArtistOnly)
                tasteTracks[Catalog.Group(track.TrackId) ?? track.TrackId] = signal;
        }

        // Один слабый ориентир на исполнителя, независимо от размера альбома и числа плейлистов.
        // Явные оценки слушателя имеют приоритет.
        foreach (var hint in hints ?? [])
        {
            var artist = hint.ArtistKey;
            if (artist.Length > 0 && Allows(hint) && artists.GetValueOrDefault(artist) >= 0)
                tasteArtists.TryAdd(artist, ImportedArtistWeight);
        }

        // Сравниваем длительности только для одноимённых записей одного артиста.
        tasteRecordings = tasteTracks.Values.Where(signal => signal.Track.Recording is not null)
            .ToLookup(signal => (signal.Track.Recording!.Artist, signal.Track.Recording.Title));
    }

    public bool Allows(WaveCandidate track) => !Catalog.Hidden(track.TrackId) && recordings.Find(track)?.Excluded != true;

    public bool HasPlayed(WaveCandidate candidate) => recordings.Find(candidate)?.LastPlay >= 0;

    public bool Protected(WaveCandidate track) => recordings.Find(track)?.LastPlay >= protectedFrom;

    public bool Confirmed(WaveCandidate track) => recordings.Find(track)?.Confirmed == true;

    public string Category(WaveCandidate track) => recordings.Find(track)?.Category ?? WaveCategories.New;

    public double Preference(string trackId) => recordings.Find(trackId)?.Preference ?? 0;

    public double DirectionWeight(WaveCandidate seed) =>
        1 + Math.Clamp(artists.GetValueOrDefault(seed.ArtistKey) / TasteHalfWeightAfter, 0, 1);

    public bool? TrackTaste(WaveCandidate track)
    {
        if (!tasteTracks.TryGetValue(Catalog.Group(track.TrackId) ?? track.TrackId, out var song)
            && track.Recording is { } recording)
            song = tasteRecordings[(recording.Artist, recording.Title)]
                .FirstOrDefault(signal => track.SameRecording(signal.Track, Catalog));

        return song?.Positive;
    }

    public double TasteScore(WaveCandidate track)
    {
        if (tasteArtists.Count == 0 || TrackTaste(track).HasValue)
            return 0;

        return tasteWeight * Math.Clamp(tasteArtists.GetValueOrDefault(track.ArtistKey), -1, 0.75);
    }

    public IEnumerable<WaveCandidate> Unused(IEnumerable<WaveCandidate> candidates, IEnumerable<WaveCandidate> used)
    {
        var entries = used.ToArray();
        var blocked = new WaveRecordings(entries, Catalog);
        var original = new HashSet<WaveTrack>();
        foreach (var track in entries)
        {
            if (recordings.Find(track) is { } known)
                original.Add(known);
        }

        return candidates.Where(track => blocked.Find(track) is null
            && (recordings.Find(track) is not { } known || !original.Contains(known)));
    }

    public string[] Pick(
        IEnumerable<WaveRanking> sources,
        IReadOnlyList<WaveCandidate> recent,
        IReadOnlyList<WaveCandidate?> upcoming,
        int count,
        IReadOnlyList<WaveCandidate>? omitted = null,
        bool relax = false)
    {
        if (count <= 0)
            return [];

        var mix = new WaveMix(mode, categories);
        var sequence = lastTracks.Concat(recent).ToList();
        var used = recent.Concat(upcoming.OfType<WaveCandidate>()).Concat(omitted ?? []);
        var ranked = Rank(sources, used, relax);
        var result = new List<string>();
        for (var position = 0; result.Count < count && ranked.Count > 0; position++)
        {
            // Все занятые позиции уже исключены из выдачи. В историю добавляем их по порядку.
            if (position < upcoming.Count && upcoming[position] is { } entry)
            {
                sequence.Add(entry);
                if (!entry.Manual)
                    mix.Add(Category(entry));
                continue;
            }

            var choices = Spaced(ranked, sequence, upcoming, position + 1);
            var category = mix.Next(choices.Select(Category).ToHashSet());
            var next = choices.First(track => Category(track) == category);
            mix.Add(category);
            ranked.RemoveAll(track => next.SameRecording(track, Catalog));
            sequence.Add(next);
            result.Add(next.TrackId);
        }

        return result.ToArray();
    }

    private WaveCandidate[] Spaced(List<WaveCandidate> ranked, List<WaveCandidate> sequence,
        IReadOnlyList<WaveCandidate?> upcoming, int nextPosition)
    {
        var options = ranked.Where(track => !Protected(track)).ToArray();
        if (options.Length == 0)
            return [ranked.MinBy(track => recordings.Find(track)!.LastPlay)!];

        var gaps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (index, track) in sequence.TakeLast(ArtistGap).Reverse().Index())
            gaps.TryAdd(track.ArtistKey, index);

        // У свободного места могут быть соседи с обеих сторон. Берём ближайшую песню артиста.
        for (var gap = 0; gap < ArtistGap && nextPosition + gap < upcoming.Count; gap++)
        {
            if (upcoming[nextPosition + gap] is { } track)
                gaps[track.ArtistKey] = Math.Min(gap, gaps.GetValueOrDefault(track.ArtistKey, ArtistGap));
        }

        var largest = options.Max(track => gaps.GetValueOrDefault(track.ArtistKey, ArtistGap));

        return options.Where(track => gaps.GetValueOrDefault(track.ArtistKey, ArtistGap) == largest).ToArray();
    }

    private List<WaveCandidate> Rank(IEnumerable<WaveRanking> sources, IEnumerable<WaveCandidate> used, bool relax)
    {
        var scores = new Dictionary<string, double>();
        var tracksById = new Dictionary<string, WaveCandidate>();
        foreach (var source in sources)
        {
            // Несколько источников могут подтвердить один трек. Дубликат внутри выдачи голоса не добавляет.
            var tracks = source.Tracks.Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix)
                .DistinctBy(track => track.TrackId);
            foreach (var (position, track) in tracks.Index())
            {
                if (!Allows(track) || Protected(track) && (!relax || recordings.Find(track)!.LastPlay >= lastQualifyingPlay))
                    continue;

                tracksById.TryAdd(track.TrackId, track);
                scores[track.TrackId] = scores.GetValueOrDefault(track.TrackId) + source.Weight / Math.Log2(position + 2);
            }
        }

        // Копии одной записи участвуют в жеребьёвке один раз. Экспоненциальные ключи
        // задают случайный порядок без возвращения с вероятностями, пропорциональными весам.
        var pool = new WaveRecordings(tracksById.Values.Where(track => recordings.Find(track) is null), Catalog);

        return Unused(tracksById.Values, used)
            .OrderByDescending(track => scores[track.TrackId])
            .DistinctBy(track => recordings.Find(track) ?? pool.Find(track))
            .OrderBy(track => -Math.Log(1 - random.NextDouble()) / Weight(track, scores[track.TrackId]))
            .ToList();
    }

    private double Weight(WaveCandidate candidate, double source)
    {
        var track = recordings.Find(candidate);
        var artist = candidate.ArtistKey;
        var longTerm = 0.3 * Math.Clamp(artists.GetValueOrDefault(artist), -4, 3) + TasteScore(candidate);
        var preference = Math.Log(1 + (track?.Preference ?? 0));
        var current = session.Score(artist);
        var age = track?.LastHeardAt is { } last ? Math.Clamp((now - last).TotalDays / 30, 0, 1) : 0;
        var discovery = mode == WaveModes.Discovery && !knownArtists.Contains(artist) ? 1.5 : 1;
        var interest = track?.Confirmed == true ? 1.25 : 1;

        return source * discovery * interest * (1 + age)
            * (1 + preference * (1 - CurrentWeight))
            * Math.Exp((1 - CurrentWeight) * longTerm + CurrentWeight * current);
    }
}
