using Musx.Core.Entities;

namespace Musx.Core.Playback;

public sealed class WaveProfile
{
    private const double FamiliarShare = 0.4;
    private const int ArtistGap = 8;
    private const int InterestThresholdMs = 30_000;
    private const int MixWindowMs = 600_000;

    private readonly Dictionary<string, double> tracks = [];
    private readonly Dictionary<string, double> artists = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excluded = [];
    private readonly List<Recording> rejected = [];
    private readonly List<(Recording Recording, double Score)> favorites = [];
    private readonly Dictionary<string, Recording> recordings = [];

    public WaveProfile(
        IEnumerable<Listening> history,
        IEnumerable<WaveFeedback> feedback,
        IEnumerable<string> likes,
        IEnumerable<WaveCandidate> skips,
        DateTimeOffset now,
        IEnumerable<WaveCandidate>? known = null)
    {
        foreach (var row in history)
        {
            var weight = Interest(row, now);
            if (weight <= 0)
                continue;

            tracks[row.TrackId] = tracks.GetValueOrDefault(row.TrackId) + weight;
            var artist = WaveCandidate.NormalizeArtist(row.Artist);
            artists[artist] = artists.GetValueOrDefault(artist) + weight;
        }

        foreach (var id in likes.Distinct())
            tracks[id] = tracks.GetValueOrDefault(id) + 3;

        foreach (var skip in skips)
        {
            excluded.Add(skip.TrackId);
            if (skip.Recording is not null)
                rejected.Add(skip.Recording);

            artists[skip.ArtistKey] = Math.Min(0, artists.GetValueOrDefault(skip.ArtistKey)) - 2;
        }

        foreach (var reaction in feedback)
        {
            excluded.Add(reaction.TrackId);
            artists[WaveCandidate.NormalizeArtist(reaction.Artist)] = -4;
        }

        foreach (var track in known ?? [])
        {
            if (track.Recording is null)
                continue;

            recordings[track.TrackId] = track.Recording;
            if (excluded.Contains(track.TrackId))
                rejected.Add(track.Recording);
            else if (tracks.TryGetValue(track.TrackId, out var score))
                favorites.Add((track.Recording, score));
        }
    }

    public bool Allows(WaveCandidate track) => !excluded.Contains(track.TrackId)
        && (track.Recording is null || !rejected.Any(track.Recording.Matches));

    public double Preference(string trackId) => tracks.GetValueOrDefault(trackId);

    public IEnumerable<WaveCandidate> Unused(IEnumerable<WaveCandidate> candidates, IEnumerable<WaveCandidate> used)
    {
        var ids = new HashSet<string>();
        var played = new HashSet<Recording>();
        foreach (var track in used)
        {
            ids.Add(track.TrackId);
            if (track.Recording is not null)
                played.Add(track.Recording);
            if (recordings.TryGetValue(track.TrackId, out var original))
                played.Add(original);
        }

        return candidates.Where(track => !ids.Contains(track.TrackId)
            && (track.Recording is null || !played.Any(track.Recording.Matches)));
    }

    private double Preference(WaveCandidate track)
    {
        var score = Preference(track.TrackId);
        if (track.Recording is null)
            return score;

        // Лайк и история с другой площадки делают песню знакомой без двойного бонуса.
        foreach (var favorite in favorites)
            if (favorite.Score > score && track.Recording.Matches(favorite.Recording))
                score = favorite.Score;

        return score;
    }

    public string[] Pick(
        IEnumerable<WaveRanking> sources,
        IReadOnlyList<WaveCandidate> recent,
        IReadOnlyList<WaveCandidate> upcoming,
        int count,
        IReadOnlyList<WaveCandidate>? omitted = null)
    {
        var sequence = recent.Concat(upcoming).ToList();
        var ranked = Unused(Rank(sources), sequence.Concat(omitted ?? [])).ToList();

        // Прослушанное открытие уже стало знакомым. Балансируем только рекомендации впереди.
        var pending = upcoming.Count(track => !track.Manual);
        var familiar = upcoming.Count(track => !track.Manual && Preference(track) > 0);
        var result = new List<string>();
        while (result.Count < count && ranked.Count > 0)
        {
            var avoid = sequence.TakeLast(ArtistGap - 1).Select(track => track.ArtistKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh = ranked.Where(track => !avoid.Contains(track.ArtistKey));
            var wantFamiliar = familiar + 1 <= FamiliarShare * (pending + result.Count + 1) + 0.5;
            var next = fresh.FirstOrDefault(track => (Preference(track) > 0) == wantFamiliar)
                ?? fresh.FirstOrDefault()
                ?? ranked.FirstOrDefault(track => !string.Equals(
                    track.ArtistKey, sequence.LastOrDefault()?.ArtistKey, StringComparison.OrdinalIgnoreCase));
            if (next is null)
                break;

            if (Preference(next) > 0)
                familiar++;

            ranked.RemoveAll(next.SameRecording);
            sequence.Add(next);
            result.Add(next.TrackId);
        }

        return result.ToArray();
    }

    private IEnumerable<WaveCandidate> Rank(IEnumerable<WaveRanking> sources)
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
                if (!Allows(track))
                    continue;

                tracksById.TryAdd(track.TrackId, track);
                scores[track.TrackId] = scores.GetValueOrDefault(track.TrackId) + source.Weight / Math.Log2(position + 2);
            }
        }

        return tracksById.Values.OrderByDescending(track => scores[track.TrackId]
            + Math.Log(1 + Preference(track))
            + 0.3 * Math.Clamp(artists.GetValueOrDefault(track.ArtistKey), -4, 3));
    }

    private static double Interest(Listening row, DateTimeOffset now)
    {
        if (row.StartedAt > now || row.DurationMs <= 0)
            return 0;

        // Для длинного сета достаточно десяти минут реального звука. Перемотка баллов не даёт.
        var window = row.Kind == TrackKinds.Mix ? Math.Min(row.DurationMs, MixWindowMs) : row.DurationMs;
        if (row.ListenedMs < Math.Min(InterestThresholdMs, window))
            return 0;

        var fraction = Math.Min(1, (double)row.ListenedMs / window);
        var decay = Math.Pow(0.5, (now - row.StartedAt).TotalDays / 30);

        return 2 * fraction / (1 + 3 * (1 - fraction)) * decay;
    }
}
