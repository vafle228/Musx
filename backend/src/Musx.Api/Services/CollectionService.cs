using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.YouTube;
using Track = Musx.Api.Models.Responses.Track;

namespace Musx.Api.Services;

public sealed class CollectionService
{
    private const string AlbumPrefix = "yt_";

    private readonly AppDbContext database;
    private readonly PlaybackStore playback;
    private readonly WaveCatalog catalog;
    private readonly SearchService search;

    public CollectionService(AppDbContext database, PlaybackStore playback, WaveCatalog catalog, SearchService search)
    {
        this.database = database;
        this.playback = playback;
        this.catalog = catalog;
        this.search = search;
    }

    internal async Task<(Track[] Tracks, Track[] Imported)> GetLikesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await database.CollectionTracks.AsNoTracking()
            .Where(row => row.UserId == userId && row.PlaylistId == null)
            .OrderByDescending(row => row.Sequence).ToArrayAsync(cancellationToken);

        var tracks = new Track[rows.Length];
        var imported = new List<Track>();
        foreach (var (index, row) in rows.Index())
        {
            tracks[index] = CollectionFactory.ToTrack(row, true);
            if (row.ImportedFrom is not null)
                imported.Add(tracks[index]);
        }

        return (tracks, imported.ToArray());
    }

    public async Task<Track[]> GetPlaylistAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var rows = await database.Playlists.AsNoTracking()
            .Where(list => list.UserId == userId && list.Id == id)
            .Select(list => database.CollectionTracks
                .Where(row => row.UserId == list.UserId && row.PlaylistId == list.Id)
                .OrderBy(row => row.Sequence).ToArray())
            .SingleOrDefaultAsync(cancellationToken) ?? throw new ApiException(ApiErrors.MissingPlaylist);

        return rows.Select(row => CollectionFactory.ToTrack(row)).ToArray();
    }

    public async Task<Track[]> GetAlbumAsync(Guid userId, string key, CancellationToken cancellationToken)
    {
        var album = await database.SavedAlbums.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId && row.AlbumKey == key && row.Metadata != null, cancellationToken)
            ?? throw new ApiException(ApiErrors.MissingPlaylist);

        return CollectionFactory.ReadAlbum(album).Tracks;
    }

    public Task<CollectionSnapshot> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        SnapshotAsync(userId, cancellationToken);

    public Task<CollectionSnapshot> CreatePlaylistAsync(Guid userId, PlaylistName request, CancellationToken cancellationToken)
    {
        var list = new Playlist { UserId = userId, Id = Guid.NewGuid(), Name = ReadName(request) };

        return SnapshotAsync(userId, cancellationToken, () =>
        {
            database.Playlists.Add(list);
            return Task.CompletedTask;
        });
    }

    public Task<CollectionSnapshot> RenamePlaylistAsync(
        Guid userId, Guid id, PlaylistName request, CancellationToken cancellationToken)
    {
        var name = ReadName(request);

        return SnapshotAsync(userId, cancellationToken, async () =>
        {
            var list = await RequirePlaylistAsync(userId, id, cancellationToken);
            list.Name = name;
            list.ImportedFrom = null;
        });
    }

    public Task<CollectionSnapshot> DeletePlaylistAsync(Guid userId, Guid id, CancellationToken cancellationToken) =>
        SnapshotAsync(userId, cancellationToken, async () =>
        {
            var list = await RequirePlaylistAsync(userId, id, cancellationToken);
            database.Playlists.Remove(list);
        });

    public async Task<CollectionSnapshot> AddTrackAsync(
        Guid userId, Guid? playlistId, string trackId, CancellationToken cancellationToken)
    {
        EntryFactory.ValidateTrack(trackId, null);
        if (playlistId.HasValue && !await database.Playlists.AnyAsync(
                list => list.UserId == userId && list.Id == playlistId, cancellationToken))
            throw new ApiException(ApiErrors.MissingPlaylist);

        // Получение метаданных может потребовать запроса к площадке. Не держим блокировку на это время.
        var track = await ResolveTrackAsync(userId, trackId, cancellationToken);

        return await SnapshotAsync(userId, cancellationToken, async () =>
        {
            var list = playlistId.HasValue
                ? await RequirePlaylistAsync(userId, playlistId.Value, cancellationToken)
                : null;

            var existing = await database.CollectionTracks.SingleOrDefaultAsync(row =>
                row.UserId == userId && row.PlaylistId == playlistId && row.TrackId == trackId, cancellationToken);
            // Другое устройство могло поставить лайк или добавить трек, ещё не увидев импорт.
            // Явный выбор сохраняется и после удаления данных площадки.
            if (list is not null)
                list.ImportedFrom = null;

            if (existing is null)
                database.CollectionTracks.Add(CollectionFactory.CreateRow(userId, playlistId, track));
            else
                existing.ImportedFrom = null;
        });
    }

    public Task<CollectionSnapshot> RemoveTrackAsync(
        Guid userId, Guid? playlistId, string trackId, CancellationToken cancellationToken)
    {
        EntryFactory.ValidateTrack(trackId, null);

        return SnapshotAsync(userId, cancellationToken, async () =>
        {
            if (playlistId.HasValue)
                await RequirePlaylistAsync(userId, playlistId.Value, cancellationToken);

            await database.CollectionTracks
                .Where(row => row.UserId == userId && row.PlaylistId == playlistId && row.TrackId == trackId)
                .ExecuteDeleteAsync(cancellationToken);
        });
    }

    public async Task<CollectionSnapshot> SaveAlbumAsync(Guid userId, string album, CancellationToken cancellationToken)
    {
        ValidateAlbum(album);
        string? metadata = null;
        if (album.StartsWith(AlbumPrefix, StringComparison.Ordinal))
        {
            if (await database.SavedAlbums.AnyAsync(row => row.UserId == userId && row.AlbumKey == album, cancellationToken))
                return await GetAsync(userId, cancellationToken);

            var data = await search.GetAlbumAsync(album[AlbumPrefix.Length..], cancellationToken);
            metadata = JsonSerializer.Serialize(data);
        }

        return await SnapshotAsync(userId, cancellationToken, async () =>
        {
            if (await database.SavedAlbums.FindAsync([userId, album], cancellationToken) is null)
                database.SavedAlbums.Add(new SavedAlbum { UserId = userId, AlbumKey = album, Metadata = metadata });
        });
    }

    public Task<CollectionSnapshot> RemoveAlbumAsync(Guid userId, string album, CancellationToken cancellationToken)
    {
        if (!CollectionFactory.IsYandexAlbum(album))
            ValidateAlbum(album);

        return SnapshotAsync(userId, cancellationToken, () => database.SavedAlbums
            .Where(row => row.UserId == userId && row.AlbumKey == album).ExecuteDeleteAsync(cancellationToken));
    }

    private async Task<CollectionSnapshot> SnapshotAsync(
        Guid userId, CancellationToken cancellationToken, Func<Task>? change = null)
    {
        // Читаем три таблицы в одном снимке. Правки одной коллекции упорядочиваем по строке аккаунта,
        // включая повторные PUT и удаление плейлиста во время добавления песни с другого устройства.
        var isolation = change is null ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted;
        await using var transaction = await database.Database.BeginTransactionAsync(isolation, cancellationToken);
        if (change is not null)
        {
            await LockAsync(userId, cancellationToken);
            await change();
            await database.SaveChangesAsync(cancellationToken);
        }

        var tracks = await database.CollectionTracks.AsNoTracking().Where(row => row.UserId == userId)
            .OrderBy(row => row.Sequence).ToArrayAsync(cancellationToken);
        var playlists = await database.Playlists.AsNoTracking().Where(row => row.UserId == userId)
            .OrderByDescending(row => row.Sequence).ToArrayAsync(cancellationToken);
        var albums = await database.SavedAlbums.AsNoTracking().Where(row => row.UserId == userId)
            .OrderByDescending(row => row.Sequence).ToArrayAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return CollectionFactory.Create(tracks, playlists, albums);
    }

    internal Task LockAsync(Guid userId, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "Accounts" WHERE "UserId" = {userId} FOR NO KEY UPDATE""", cancellationToken);

    private async Task<Track> ResolveTrackAsync(Guid userId, string trackId, CancellationToken cancellationToken)
    {
        // При запуске отдельного видео источник может вернуть звук без типа публикации.
        // Сначала ищем известный тип, чтобы лайк импортированного микса учитывался в волне.
        var activated = playback.GetActivatedTrack(userId, trackId);
        if (activated is { Kind: not TrackKinds.Uncertain })
            return activated;

        // Каталог Яндекса требует подключения. Сохранённые треки доступны в своей коллекции и без него.
        var owner = new PlaybackOwner(userId);
        var track = TrackFactory.IsYandex(trackId) ? null : catalog.Find(owner, trackId);
        if (track is null)
        {
            var queue = await playback.GetQueueAsync(owner, cancellationToken);
            track = queue.Current?.Track.TrackId == trackId ? queue.Current.Track
                : queue.Upcoming.FirstOrDefault(item => item.Track.TrackId == trackId)?.Track;
        }
        if (track is { Kind: not TrackKinds.Uncertain })
            return track;

        var saved = await database.CollectionTracks.AsNoTracking()
            .Where(row => row.UserId == userId && row.TrackId == trackId)
            .OrderBy(row => row.Kind == TrackKinds.Uncertain)
            .FirstOrDefaultAsync(cancellationToken);
        if (saved is { Kind: not TrackKinds.Uncertain })
            return CollectionFactory.ToTrack(saved);

        var needle = TrackFactory.IsYandex(trackId)
            ? JsonSerializer.Serialize(new { Tracks = new[] { new { TrackId = trackId } } })
            : JsonSerializer.Serialize(new { Tracks = new[] { new { VideoId = trackId } } });
        var album = await database.SavedAlbums.AsNoTracking().FirstOrDefaultAsync(row =>
            row.UserId == userId && row.Metadata != null && EF.Functions.JsonContains(row.Metadata, needle), cancellationToken);
        if (album is not null)
            return CollectionFactory.ReadAlbum(album).Tracks.First(item => item.TrackId == trackId);

        if ((activated ?? track) is { } fallback)
            return fallback;
        if (saved is not null)
            return CollectionFactory.ToTrack(saved);

        var previous = await database.Listenings.AsNoTracking().Where(row => row.UserId == userId && row.TrackId == trackId)
            .OrderByDescending(row => row.StartedAt).FirstOrDefaultAsync(cancellationToken);
        if (previous is not null)
            return TrackFactory.Create(trackId, previous.Title, previous.Artist,
                TimeSpan.FromMilliseconds(previous.DurationMs), previous.Kind) with { CoverUrl = previous.CoverUrl };

        return await search.LookupAsync(owner, trackId, cancellationToken);
    }

    private async Task<Playlist> RequirePlaylistAsync(Guid userId, Guid id, CancellationToken cancellationToken) =>
        await database.Playlists.SingleOrDefaultAsync(list => list.UserId == userId && list.Id == id, cancellationToken)
            ?? throw new ApiException(ApiErrors.MissingPlaylist);

    private static string ReadName(PlaylistName request)
    {
        var name = request.Name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            throw new ApiException(ApiErrors.InvalidRequest);

        return name;
    }

    private static void ValidateAlbum(string album)
    {
        if (album.StartsWith(AlbumPrefix, StringComparison.Ordinal) && YouTubeSearch.IsAlbumId(album[AlbumPrefix.Length..]))
            return;

        if (album is not ("Undercurrent" or "Daybreak" or "Resonance" or "Suave" or "Voyage" or "Low Season"))
            throw new ApiException(ApiErrors.InvalidRequest);
    }
}
