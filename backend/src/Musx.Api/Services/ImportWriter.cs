using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.Yandex.Models;
using Track = Musx.Api.Models.Responses.Track;

namespace Musx.Api.Services;

public sealed class ImportWriter
{
    private readonly AppDbContext database;

    public ImportWriter(AppDbContext database)
    {
        this.database = database;
    }

    internal async Task<ImportCategoryResult[]> ApplyAsync(
        TasteImport row, Dictionary<string, YandexImportPage?> pages, CancellationToken cancellationToken)
    {
        var index = row.Collection is null ? new ImportedCollection()
            : JsonSerializer.Deserialize<ImportedCollection>(row.Collection)!;
        var results = new List<ImportCategoryResult>();
        foreach (var (category, page) in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page is null)
            {
                results.Add(new ImportCategoryResult(category, 0, 0, 0, true));
                continue;
            }

            var items = page.Items.DistinctBy(item => item.Id).ToArray();
            var added = category switch
            {
                ImportCategory.Likes => await AddLikesAsync(row, index, items, cancellationToken),
                ImportCategory.Playlists => await AddPlaylistsAsync(row, index, items, cancellationToken),
                ImportCategory.Albums => await AddAlbumsAsync(row, index, items, cancellationToken),
                ImportCategory.History => AddHistory(row, items),
                _ => throw new ArgumentOutOfRangeException(nameof(pages))
            };

            results.Add(new ImportCategoryResult(category, added, items.Length - added, page.Unavailable, false));
        }

        if (index.Likes.Count + index.Playlists.Count + index.Albums.Count > 0)
            row.Collection = JsonSerializer.Serialize(index);

        return results.ToArray();
    }

    private async Task<int> AddLikesAsync(
        TasteImport row, ImportedCollection index, YandexImportItem[] items, CancellationToken cancellationToken)
    {
        var current = await database.CollectionTracks.Where(item => item.UserId == row.UserId && item.PlaylistId == null)
            .Select(item => item.TrackId).ToHashSetAsync(cancellationToken);

        var added = 0;
        // В коллекции новые лайки показываются первыми. Сохраняем порядок списка Яндекса.
        foreach (var item in items.Reverse())
        {
            var track = TrackFactory.Create(item.Tracks.Single());
            if (!index.Likes.Add(track.TrackId) || !current.Add(track.TrackId))
                continue;

            AddTrack(row, null, track);
            added++;
        }

        return added;
    }

    private async Task<int> AddPlaylistsAsync(
        TasteImport row, ImportedCollection index, YandexImportItem[] items, CancellationToken cancellationToken)
    {
        var current = await database.Playlists.Where(list => list.UserId == row.UserId)
            .Select(list => list.Id).ToHashSetAsync(cancellationToken);
        var members = await database.CollectionTracks
            .Where(track => track.UserId == row.UserId && track.PlaylistId != null)
            .Select(track => new { Id = track.PlaylistId!.Value, track.TrackId }).ToListAsync(cancellationToken);
        var existing = members.Select(track => (track.Id, track.TrackId)).ToHashSet();

        var added = 0;
        foreach (var item in items)
        {
            if (!index.Playlists.TryGetValue(item.Id, out var playlist))
            {
                playlist = new ImportedPlaylist(Guid.NewGuid(), []);
                database.Playlists.Add(new Playlist
                {
                    UserId = row.UserId, Id = playlist.Id, Name = PlaylistTitle(item.Name), ImportedFrom = row.Source
                });
                index.Playlists.Add(item.Id, playlist);
                added++;
            }
            else if (!current.Contains(playlist.Id))
                continue;

            foreach (var track in item.Tracks.Select(TrackFactory.Create))
            {
                if (playlist.TrackIds.Add(track.TrackId) && existing.Add((playlist.Id, track.TrackId)))
                    AddTrack(row, playlist.Id, track);
            }
        }

        return added;
    }

    private async Task<int> AddAlbumsAsync(
        TasteImport row, ImportedCollection index, YandexImportItem[] items, CancellationToken cancellationToken)
    {
        var current = await database.SavedAlbums
            .Where(album => album.UserId == row.UserId && album.AlbumKey.StartsWith(CollectionFactory.YandexAlbumPrefix))
            .ToDictionaryAsync(album => album.AlbumKey, cancellationToken);

        var added = 0;
        foreach (var item in items)
        {
            var key = CollectionFactory.YandexAlbumPrefix + item.Id;
            var tracks = item.Tracks.Select(TrackFactory.Create).DistinctBy(track => track.TrackId).ToArray();
            if (!current.TryGetValue(key, out var album))
            {
                if (!index.Albums.Add(key))
                    continue;

                album = new SavedAlbum { UserId = row.UserId, AlbumKey = key };
                database.SavedAlbums.Add(album);
                added++;
            }
            else
                tracks = MergeAlbumTracks(CollectionFactory.ReadAlbum(album).Tracks, tracks);

            var details = new AlbumDetails(key, item.Name, tracks);
            album.Metadata = JsonSerializer.Serialize(details);
        }

        return added;
    }

    private static Track[] MergeAlbumTracks(Track[] previous, Track[] tracks)
    {
        // Пропущенные треки оставляем перед следующей общей песней.
        // Остальные берём в порядке Яндекса вместе с обновлёнными метаданными.
        var positions = tracks.Index().ToDictionary(pair => pair.Item.TrackId, pair => pair.Index);
        var merged = new List<Track>();
        var next = 0;
        foreach (var saved in previous)
        {
            if (!positions.TryGetValue(saved.TrackId, out var position))
            {
                merged.Add(saved);
                continue;
            }

            while (next <= position)
                merged.Add(tracks[next++]);
        }

        return [.. merged, .. tracks.Skip(next)];
    }

    private static int AddHistory(TasteImport row, YandexImportItem[] items)
    {
        var history = ImportedListening.ReadHistory(row.History);
        var previous = history.Count;
        foreach (var item in items)
        {
            var track = TrackFactory.Create(item.Tracks.Single());
            history.TryAdd(item.Id, new ImportedListening(track, item.StartedAt, item.ListenedMs));
        }

        if (history.Count != previous)
            row.History = JsonSerializer.Serialize(history);

        return history.Count - previous;
    }

    private void AddTrack(TasteImport row, Guid? playlistId, Track track)
    {
        var data = CollectionFactory.CreateRow(row.UserId, playlistId, track);
        data.ImportedFrom = row.Source;
        database.CollectionTracks.Add(data);
    }

    private static string PlaylistTitle(string title)
    {
        if (title.Length <= Playlist.NameLimit)
            return title;

        var length = char.IsHighSurrogate(title[Playlist.NameLimit - 1]) ? Playlist.NameLimit - 1 : Playlist.NameLimit;
        return title[..length];
    }
}
