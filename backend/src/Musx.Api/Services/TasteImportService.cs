using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Api.Services;

public sealed class TasteImportService
{
    internal const string Provider = "yandex";

    private readonly AppDbContext database;
    private readonly CollectionService collection;
    private readonly YandexConnections connections;
    private readonly PartitionedRateLimiter<Guid> limiter;
    private readonly ImportWriter writer;

    public TasteImportService(AppDbContext database, CollectionService collection, YandexConnections connections,
        PartitionedRateLimiter<Guid> limiter, ImportWriter writer)
    {
        this.database = database;
        this.collection = collection;
        this.connections = connections;
        this.limiter = limiter;
        this.writer = writer;
    }

    public async Task<TasteImportStatus> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        new(await Imports(userId).AnyAsync(row => row.Collection != null || row.History != null, cancellationToken));

    public async Task<TasteImportResult> ImportAsync(
        Guid userId, TasteImportRequest request, CancellationToken cancellationToken)
    {
        var selected = request.Selected().ToArray();
        if (selected.Length == 0)
            throw new ApiException(ApiErrors.InvalidRequest);

        var owner = new PlaybackOwner(userId);
        var session = connections.Require(owner);
        using var lease = limiter.AttemptAcquire(userId);
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.RateLimited);

        // Запросы к площадке не удерживают блокировку коллекции. Удаление на другом
        // устройстве меняет ревизию и не даст запоздавшему ответу восстановить импорт.
        var revision = await Imports(userId).Select(row => row.Revision).SingleOrDefaultAsync(cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Disconnected);
        try
        {
            var pages = await ReadAsync(session, selected, linked.Token);

            await using var transaction = await database.Database.BeginTransactionAsync(linked.Token);
            await collection.LockAsync(userId, linked.Token);
            var row = await GetOrCreateAsync(userId, linked.Token);
            if (row.Revision != revision)
                throw new ApiException(ApiErrors.TasteChanged);

            var results = await writer.ApplyAsync(row, pages, linked.Token);
            row.Revision++;
            await database.SaveChangesAsync(linked.Token);
            if (connections.Find(owner) != session)
                throw new ApiException(ApiErrors.YandexNotConnected);

            await transaction.CommitAsync(linked.Token);

            return new TasteImportResult(row.Collection is not null || row.History is not null, results);
        }
        catch (OperationCanceledException exception) when (session.Disconnected.IsCancellationRequested
                                                         && !cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.YandexNotConnected, exception);
        }
    }

    public async Task<TasteImportStatus> DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await collection.LockAsync(userId, cancellationToken);
        var row = await GetOrCreateAsync(userId, cancellationToken);

        await database.CollectionTracks.Where(item => item.UserId == userId && item.ImportedFrom == Provider)
            .ExecuteDeleteAsync(cancellationToken);
        await database.Playlists.Where(item => item.UserId == userId && item.ImportedFrom == Provider)
            .ExecuteDeleteAsync(cancellationToken);
        await database.SavedAlbums.Where(item => item.UserId == userId
            && item.AlbumKey.StartsWith(CollectionFactory.YandexAlbumPrefix)).ExecuteDeleteAsync(cancellationToken);

        row.Collection = null;
        row.History = null;
        row.Revision++;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new TasteImportStatus(false);
    }

    public async Task<ImportedPreferences> GetPreferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var data = await Imports(userId).Select(row => new { row.History, HasLibrary = row.Collection != null })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null || !data.HasLibrary && data.History is null)
            return ImportedPreferences.Empty;

        var history = ImportedListening.ReadHistory(data.History);
        var plays = history.Select(pair => pair.Value.ToWaveImport(pair.Key)).ToArray();
        var tracks = history.Values.Select(item => item.Track).DistinctBy(track => track.TrackId).ToArray();
        if (!data.HasLibrary)
            return new ImportedPreferences([], tracks, plays);

        var rows = await database.CollectionTracks.AsNoTracking()
            .Where(item => item.UserId == userId && item.ImportedFrom == Provider && item.PlaylistId != null)
            .OrderBy(item => item.Sequence).ToArrayAsync(cancellationToken);
        var albums = await database.SavedAlbums.AsNoTracking()
            .Where(item => item.UserId == userId && item.AlbumKey.StartsWith(CollectionFactory.YandexAlbumPrefix))
            .OrderBy(item => item.Sequence).ToArrayAsync(cancellationToken);
        var hints = rows.Select(item => CollectionFactory.ToTrack(item))
            .Concat(albums.SelectMany(item => CollectionFactory.ReadAlbum(item).Tracks))
            .DistinctBy(track => track.TrackId).ToArray();

        return new ImportedPreferences(hints, tracks, plays);
    }

    private IQueryable<TasteImport> Imports(Guid userId) =>
        database.TasteImports.Where(row => row.UserId == userId && row.Source == Provider);

    private async Task<TasteImport> GetOrCreateAsync(Guid userId, CancellationToken cancellationToken) =>
        await Imports(userId).SingleOrDefaultAsync(cancellationToken)
        ?? database.TasteImports.Add(new TasteImport { UserId = userId, Source = Provider }).Entity;

    private static async Task<Dictionary<string, YandexImportPage?>> ReadAsync(
        YandexSession session, string[] selected, CancellationToken cancellationToken)
    {
        // После ограничения со стороны площадки оставшиеся разделы считаем недоступными.
        var pages = selected.ToDictionary(category => category, _ => (YandexImportPage?)null);
        foreach (var category in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var page = await session.RequestAsync(client => client.ImportAsync(category, cancellationToken));
                pages[category] = page;
                if (page.RateLimited)
                    break;
            }
            catch (YandexMusicException exception) when (!exception.Unauthorized)
            {
                if (exception.RateLimited)
                    break;
            }
        }

        return pages;
    }
}
