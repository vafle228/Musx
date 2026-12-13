using Musx.Api.Models.Responses;

namespace Musx.Api.Factories;

internal static class SearchPageFactory
{
    public static SearchPage Group(Track[] tracks, int limit)
    {
        var candidates = tracks.Select(TrackFactory.Candidate).ToArray();
        var matches = candidates.ToDictionary(track => track.TrackId, track => candidates
            .Where(other => TrackFactory.IsYandex(track.TrackId) != TrackFactory.IsYandex(other.TrackId)
                && track.SameRecording(other))
            .Select(other => other.TrackId).ToArray());
        var rows = new List<Track>();
        var alternatives = new Dictionary<string, Track>();
        var paired = new HashSet<string>();

        foreach (var track in tracks)
        {
            if (rows.Count == limit)
                break;

            if (paired.Contains(track.TrackId))
                continue;

            rows.Add(track);
            // При нескольких возможных соответствиях показываем все версии самостоятельно.
            if (matches[track.TrackId] is not [var id] || matches[id].Length != 1)
                continue;

            alternatives.Add(track.TrackId, tracks.First(other => other.TrackId == id));
            paired.Add(id);
        }

        return new SearchPage(rows.ToArray(), true, alternatives.Count == 0 ? null : alternatives);
    }
}
