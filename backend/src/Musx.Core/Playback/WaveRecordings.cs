namespace Musx.Core.Playback;

internal sealed class WaveRecordings
{
    private const int DurationBucketMs = Recording.DurationToleranceMs + 1;

    private readonly Dictionary<string, WaveTrack> tracks = [];
    private readonly Dictionary<(string Artist, string Title, long Bucket), (Recording Recording, WaveTrack Track)> songs = [];

    public WaveTrack? Find(string id) => tracks.GetValueOrDefault(id);

    public WaveTrack? Find(WaveCandidate candidate) => Find(candidate.TrackId) ?? Match(candidate.Recording);

    public WaveTrack Add(WaveCandidate candidate)
    {
        var track = Find(candidate) ?? new WaveTrack(candidate.ArtistKey);
        tracks[candidate.TrackId] = track;
        if (candidate.Recording is { } recording && Match(recording) is null)
            songs.Add((recording.Artist, recording.Title, recording.DurationMs / DurationBucketMs), (recording, track));

        return track;
    }

    public WaveTrack Add(string id)
    {
        if (!tracks.TryGetValue(id, out var track))
            tracks[id] = track = new WaveTrack("");

        return track;
    }

    private WaveTrack? Match(Recording? recording)
    {
        if (recording is null)
            return null;

        // Соседние диапазоны пересекают допуск в две секунды. Проверяем совпадение
        // с исходной записью, чтобы цепочка копий не расширяла допуск.
        var bucket = recording.DurationMs / DurationBucketMs;
        for (var offset = -1; offset <= 1; offset++)
        {
            if (songs.TryGetValue((recording.Artist, recording.Title, bucket + offset), out var song)
                && recording.Matches(song.Recording))
                return song.Track;
        }

        return null;
    }
}
