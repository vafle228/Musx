using System.Data.Common;
using System.Threading.Channels;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Catalog;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Api.Services;

public sealed class MusicCatalog : BackgroundService, IMusicCatalog
{
    private const int BatchSize = 128;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);

    private readonly Channel<Observation> pending = Channel.CreateBounded<Observation>(new BoundedChannelOptions(4096)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly IServiceScopeFactory scopes;
    private readonly ILogger<MusicCatalog> logger;

    public MusicCatalog(IServiceScopeFactory scopes, ILogger<MusicCatalog> logger)
    {
        this.scopes = scopes;
        this.logger = logger;
    }

    public async Task<CatalogSnapshot> SnapshotAsync(CancellationToken cancellationToken) =>
        await ReadAsync((store, token) => store.SnapshotAsync(token), cancellationToken) ?? CatalogSnapshot.Unavailable;

    public async Task<Track[]> PublicationsAsync(IEnumerable<string> trackIds, CancellationToken cancellationToken)
    {
        var ids = trackIds.Distinct().ToArray();
        if (ids.Length == 0)
            return [];

        var cards = await ReadAsync((store, token) => store.PublicationsAsync(ids, token), cancellationToken);

        return cards?.Select(ToTrack).ToArray() ?? [];
    }

    public async Task<CatalogHit[]?> SearchAsync(
        string query, int limit, string? provider, bool yandexConnected, CancellationToken cancellationToken)
    {
        var cards = await ReadAsync(
            (store, token) => store.SearchAsync(query, limit, provider, token, yandexConnected), cancellationToken);

        return cards?.Select(card => new CatalogHit(ToTrack(card), card.Exact)).ToArray();
    }

    public static bool Changed(Track previous, Track current) =>
        CatalogStore.Changed(ToCard(previous), ToCard(current));

    public void ObservePublic(IEnumerable<Track> tracks, DateTimeOffset observedAt)
    {
        foreach (var track in tracks)
        {
            if (track.Kind is TrackKinds.Music or TrackKinds.Mix && Valid(track))
                pending.Writer.TryWrite(new Observation(ToCard(track), observedAt, true, track.Details));
        }
    }

    public void ObservePlayback(Track track, DateTimeOffset observedAt)
    {
        if (!Valid(track) || track.Availability is not (null or "public"))
            return;

        var card = ToCard(track);
        if (track.Availability == "public" && card.Kind == TrackKinds.Uncertain)
        {
            var kind = YouTubeMusicFilter.Classify("", card.Title, card.Channel ?? card.Artist, "",
                TimeSpan.FromMilliseconds(card.DurationMs));
            if (kind is not (TrackKinds.Music or TrackKinds.Mix))
                return;

            card = card with { Kind = kind };
        }

        pending.Writer.TryWrite(new Observation(card, observedAt, track.Availability == "public"));
    }

    public Task CloseAsync(string id, DateTimeOffset observedAt) => CloseManyAsync([id], observedAt);

    public async Task CloseManyAsync(string[] ids, DateTimeOffset observedAt)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        // После ответа площадки отмена предзагрузки уже не должна откатить закрытие доступа.
        await store.CloseManyAsync(ids, observedAt, CancellationToken.None);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<Observation>(BatchSize);
        while (await pending.Reader.WaitToReadAsync(stoppingToken))
        {
            batch.Clear();
            while (batch.Count < BatchSize && pending.Reader.TryRead(out var item))
                batch.Add(item);

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<CatalogStore>();
                await store.ObserveAsync(batch, stoppingToken);
            }
            catch (Exception exception) when (exception is DbException or TimeoutException)
            {
                logger.LogWarning("Не удалось сохранить карточки каталога ({Type})", exception.GetType().Name);
            }
        }
    }

    private async Task<T?> ReadAsync<T>(
        Func<CatalogStore, CancellationToken, Task<T>> read, CancellationToken cancellationToken) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<CatalogStore>();

            return await read(store, timeout.Token);
        }
        catch (Exception exception) when (exception is DbException or TimeoutException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning("Каталог временно недоступен ({Type})", exception.GetType().Name);

            return null;
        }
    }

    private static bool Valid(Track track) =>
        TrackFactory.IsValidId(track.TrackId) && track.Sources is [{ DurationMs: > 0 }, ..]
        && !track.Title.Contains('\0') && !track.Artist.Contains('\0');

    private static Publication ToCard(Track track)
    {
        var source = track.Sources[0];

        return new Publication(track.TrackId, track.Title, track.Artist, track.Kind, source.DurationMs, track.CoverUrl,
            source.Channel, source.Kind, source.IntroMs, source.Official, Version: track.Details?.Version);
    }

    private static Track ToTrack(Publication card)
    {
        var track = TrackFactory.Create(card.TrackId, card.Title, card.Artist,
            TimeSpan.FromMilliseconds(card.DurationMs), card.Kind, card.Channel);
        var source = track.Sources[0] with { Kind = card.Format, IntroMs = card.IntroMs, Official = card.Official };

        return track with
        {
            Sources = [source],
            CoverUrl = card.Cover,
            Details = card.Version == null ? null : new(card.Version, [], [])
        };
    }
}
