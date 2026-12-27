using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Catalog;

namespace Musx.Api.Factories;

internal static class SearchPageFactory
{
    public static SearchPage Group(SearchRequest request, Track[] live, CatalogHit[] hits, Track[] related,
        CatalogSnapshot snapshot, bool connected, bool partial)
    {
        var tracks = Merge(live, hits, related, snapshot, request.Provider, connected);
        var pairs = TemporaryPairs(tracks, snapshot);
        var exact = hits.Where(hit => hit.Exact).Select(hit => hit.Track.TrackId).ToHashSet();
        var query = request.Query.Trim();
        var groups = tracks
            .GroupBy(track => snapshot.Group(track.TrackId) ?? pairs.GetValueOrDefault(track.TrackId, track.TrackId))
            .OrderByDescending(group => group.Any(track => track.Sources[0].Available))
            .ThenByDescending(group => group.Max(track => Relevance(track, query, exact)))
            .Take(request.Limit);

        var items = new List<Track>();
        var variants = new Dictionary<string, Track[]>();
        var confirmed = new List<string>();
        foreach (var group in groups)
        {
            // Настройка влияет только на выбор публикации внутри уже отсортированной строки.
            var options = group.OrderByDescending(track => track.Sources[0].Available)
                .ThenByDescending(track => track.Sources[0].Provider == request.PreferredProvider)
                .ThenByDescending(track => track.Sources[0] is { Official: true, Kind: "audio" })
                .ToArray();
            items.Add(options[0]);
            if (options.Length < 2)
                continue;

            var id = options[0].TrackId;
            variants.Add(id, options[1..]);
            if (snapshot.Group(id) is not null)
                confirmed.Add(id);
        }

        // Старые клиенты умеют показывать только одну альтернативу с другой площадки.
        var alternatives = new Dictionary<string, Track>();
        foreach (var (id, options) in variants)
        {
            var other = options.FirstOrDefault(track => TrackFactory.IsYandex(id) != TrackFactory.IsYandex(track.TrackId));
            if (other is not null)
                alternatives.Add(id, other);
        }

        return new SearchPage(items.ToArray(), connected, alternatives.Count == 0 ? null : alternatives,
            variants.Count == 0 ? null : variants, confirmed.Count == 0 ? null : confirmed.ToArray(), partial);
    }

    private static Track[] Merge(Track[] live, CatalogHit[] hits, Track[] related, CatalogSnapshot snapshot,
        string? provider, bool connected)
    {
        var matches = live.Concat(hits.Select(hit => hit.Track))
            .Where(track => !snapshot.Hidden(track.TrackId) && (provider is null || track.Sources[0].Provider == provider))
            .DistinctBy(track => track.TrackId).ToArray();
        var groups = matches.Select(track => snapshot.Group(track.TrackId)).OfType<string>().ToHashSet();
        var stored = related.Concat(hits.Select(hit => hit.Track))
            .DistinctBy(track => track.TrackId).ToDictionary(track => track.TrackId);
        var members = related.Where(track => !snapshot.Hidden(track.TrackId) && (provider is null || track.Sources[0].Provider == provider)
            && snapshot.Group(track.TrackId) is { } group && groups.Contains(group));

        return matches.Concat(members).DistinctBy(track => track.TrackId)
            .Select(track => Card(track, stored.GetValueOrDefault(track.TrackId), connected)).ToArray();
    }

    private static Track Card(Track track, Track? stored, bool connected)
    {
        var source = track.Sources[0];
        var known = stored?.Sources[0];
        var current = source with
        {
            Available = source.Available && (connected || !TrackFactory.IsYandex(track.TrackId)),
            Channel = source.Channel ?? known?.Channel,
            Official = source.Official || known?.Official == true,
            IntroMs = source.IntroMs > 0 ? source.IntroMs : known?.IntroMs ?? 0,
            Kind = known?.Kind == "video" ? known.Kind : source.Kind
        };

        var artist = stored != null && track.Artist == source.Channel
            && string.Equals(source.Channel, known?.Channel, StringComparison.OrdinalIgnoreCase)
            ? stored.Artist : track.Artist;

        return track with { Artist = artist, Sources = [current], CoverUrl = track.CoverUrl ?? stored?.CoverUrl };
    }

    private static int Relevance(Track track, string query, HashSet<string> exact)
    {
        if (exact.Contains(track.TrackId) || track.Title.Equals(query, StringComparison.OrdinalIgnoreCase)
            || track.Artist.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 2;

        return track.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || track.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static Dictionary<string, string> TemporaryPairs(Track[] tracks, CatalogSnapshot snapshot)
    {
        if (!snapshot.Available)
            return [];

        // Временные пары не расширяют подтверждённую группу и не связывают две публикации через третью.
        var candidates = tracks.Where(track => snapshot.Group(track.TrackId) is null).Select(TrackFactory.Candidate).ToArray();
        var matches = candidates.ToDictionary(track => track.TrackId, track => candidates
            .Where(other => TrackFactory.IsYandex(track.TrackId) != TrackFactory.IsYandex(other.TrackId)
                && track.SameRecording(other) && snapshot.Same(track.TrackId, other.TrackId) is null)
            .Select(other => other.TrackId).Take(2).ToArray());
        var pairs = new Dictionary<string, string>();

        foreach (var (id, alternatives) in matches)
        {
            if (alternatives is [var other] && matches[other].Length == 1 && !pairs.ContainsKey(id))
                pairs[other] = id;
        }

        return pairs;
    }
}
