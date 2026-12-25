using System.Text.Json;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Providers.Yandex;
using Musx.Infrastructure.Providers.YouTube.Models;
using Track = Musx.Api.Models.Responses.Track;

namespace Musx.Api.Factories;

internal static class CollectionFactory
{
    internal const string YandexAlbumPrefix = "ya_";

    internal static bool IsYandexAlbum(string key) =>
        key.StartsWith(YandexAlbumPrefix, StringComparison.Ordinal)
        && YandexMusicProvider.IsValidId(key[YandexAlbumPrefix.Length..]);

    public static CollectionSnapshot Create(
        IEnumerable<CollectionTrack> rows, IEnumerable<Playlist> playlists, SavedAlbum[] albums)
    {
        var tracks = rows.ToLookup(row => row.PlaylistId);
        var likes = tracks[null].Reverse().Select(row => ToTrack(row, true)).ToArray();
        var liked = likes.Select(track => track.TrackId).ToHashSet();

        var lists = playlists.Select(list => new PlaylistDetails(list.Id, list.Name,
            tracks[list.Id].Select(row => ToTrack(row, liked.Contains(row.TrackId))).ToArray())).ToArray();

        var imports = albums.Where(album => album.Metadata is not null)
            .Select(album => ReadAlbum(album, liked)).ToArray();

        return new CollectionSnapshot(likes, lists, albums.Select(album => album.AlbumKey).ToArray(),
            imports.Where(album => !IsYandexAlbum(album.Id)).ToArray(),
            imports.Where(album => IsYandexAlbum(album.Id)).ToArray());
    }

    public static AlbumDetails ReadAlbum(SavedAlbum album, HashSet<string>? liked = null)
    {
        if (IsYandexAlbum(album.AlbumKey))
        {
            var details = JsonSerializer.Deserialize<AlbumDetails>(album.Metadata!)!;
            return liked is null ? details : details with
            {
                Tracks = details.Tracks.Select(track => track with { Liked = liked.Contains(track.TrackId) }).ToArray()
            };
        }

        var metadata = JsonSerializer.Deserialize<YouTubeAlbum>(album.Metadata!)!;
        // Личный снимок альбома и сохранённый из него лайк имеют один набор полей.
        var tracks = metadata.Tracks.Select(item => TrackFactory.Create(
                item.VideoId, item.Title, item.Artist, item.Duration, item.Kind)
            with { Liked = liked?.Contains(item.VideoId) == true }).ToArray();

        return new AlbumDetails(album.AlbumKey, metadata.Name, tracks);
    }

    public static Track ToTrack(CollectionTrack row, bool liked = false) =>
        TrackFactory.Create(row.TrackId, row.Title, row.Artist, TimeSpan.FromMilliseconds(row.DurationMs), row.Kind)
            with { Liked = liked, CoverUrl = row.CoverUrl };

    public static CollectionTrack CreateRow(Guid userId, Guid? playlistId, Track track) =>
        new()
        {
            UserId = userId,
            PlaylistId = playlistId,
            TrackId = track.TrackId,
            Title = track.Title,
            CoverUrl = track.CoverUrl,
            Artist = track.Artist,
            Kind = track.Kind,
            DurationMs = track.Sources[0].DurationMs
        };
}
