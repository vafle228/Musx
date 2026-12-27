using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Musx.Api.Models;
using Musx.Infrastructure.Persistence.Recognition;
using Musx.Infrastructure.Recognition;

namespace Musx.Api.Services;

public sealed class FragmentRelay : BackgroundService
{
    public const string ClientName = "Recognition";

    // Из 64 МиБ 32 оставляем очереди (включая ожидание карточек), остальные — сборщикам и отправке.
    private const int MaxQueued = RecognitionSettings.BufferBytes / 2;
    private const int MaxDeferred = MaxQueued / 2;
    private const int MaxItems = 4096;
    private const int MaxReaders = 4;
    private readonly Channel<PlaybackFragment> fragments = Channel.CreateBounded<PlaybackFragment>(MaxItems);
    private readonly Dictionary<(string Id, DateTimeOffset At), FragmentReader> readers = [];
    private readonly Dictionary<(string Id, DateTimeOffset At), List<PlaybackFragment>> deferred = [];
    private readonly IServiceScopeFactory scopes;
    private readonly IHttpClientFactory clients;
    private readonly RecognitionSettings settings;
    private readonly TimeProvider clock;
    private readonly ILogger<FragmentRelay> logger;
    private long queued;
    private int deferredBytes;
    private int deferredCount;
    private long lost;

    public FragmentRelay(IServiceScopeFactory scopes, IHttpClientFactory clients, IOptions<RecognitionSettings> options,
        TimeProvider clock, ILogger<FragmentRelay> logger)
    {
        this.scopes = scopes;
        this.clients = clients;
        settings = options.Value;
        this.clock = clock;
        this.logger = logger;
    }

    public long Lost => Interlocked.Read(ref lost);

    internal Action<long, ReadOnlyMemory<byte>>? Observe(MediaTicket access)
    {
        if (access is not Reservation { ObservedAt: var observed, Preparation.Track: var track } ||
            observed == default || !settings.Allows(track.TrackId) || track.Availability is not (null or "public"))
            return null;

        var size = access.Prepared.Audio.SizeBytes;
        var format = access.Prepared.Audio.ContentType;
        var id = track.TrackId;

        return (offset, bytes) => Offer(id, observed, size, format, offset, bytes);
    }

    internal void Offer(string id, DateTimeOffset observed, long size, string format, long offset, ReadOnlyMemory<byte> bytes)
    {
        if (offset >= size || bytes.IsEmpty || !settings.Allows(id))
            return;

        var length = (int)Math.Min(bytes.Length, size - offset);
        if (Interlocked.Add(ref queued, length) <= MaxQueued &&
            fragments.Writer.TryWrite(new PlaybackFragment(id, observed, size, format, offset,
                bytes[..length].ToArray(), clock.GetUtcNow())))
            return;

        Interlocked.Add(ref queued, -length);
        Interlocked.Increment(ref lost);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Youtube && !settings.Yandex)
            return;

        var nextCheck = clock.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (clock.GetUtcNow() >= nextCheck)
                {
                    nextCheck = clock.GetUtcNow().AddSeconds(1);
                    await CleanAsync(stoppingToken);
                    await RetryDeferredAsync(stoppingToken);
                }

                if (!fragments.Reader.TryRead(out var item))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50), clock, stoppingToken);
                    continue;
                }

                var retained = false;
                try
                {
                    retained = await ForwardAsync(item, stoppingToken);
                }
                finally
                {
                    if (!retained)
                        Interlocked.Add(ref queued, -item.Bytes.Length);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                Interlocked.Increment(ref lost);
                logger.LogWarning("Пропущен фрагмент для анализа ({Type})", exception.GetType().Name);
            }
        }
    }

    private async Task<bool> ForwardAsync(PlaybackFragment item, CancellationToken token, Guid? verified = null)
    {
        var key = (item.TrackId, item.ObservedAt);
        if (Expired(item.Created))
        {
            readers.Remove(key);
            Interlocked.Increment(ref lost);
            return false;
        }

        if (!readers.TryGetValue(key, out var state))
        {
            // Карточка попадает в каталог асинхронно. До подтверждения её ревизии удерживаем
            // префикс и следующие байты в исходном порядке, не задерживая другие публикации.
            if (deferred.ContainsKey(key))
                return Defer(item);

            if ((verified ?? await ResolveAsync(item.TrackId, item.ObservedAt, token)) is not { } revision)
                return Defer(item);

            if (readers.Count == MaxReaders)
            {
                var oldest = readers.MinBy(pair => pair.Value.LastWrite);
                readers.Remove(oldest.Key);
                if (oldest.Value.Reader.BufferedBytes > 0)
                    Interlocked.Increment(ref lost);
            }

            state = new FragmentReader(new AudioChunker(item.Format, item.Size), revision, item.Format, item.Created, item.Created);
        }

        // Запрос конца файла после префикса не завершает поток. Браузер может вернуться к середине.
        var chunks = state.Reader.Append(item.Offset, item.Bytes);
        readers[key] = state with { LastWrite = item.Created, Created = chunks.Count > 0 ? item.Created : state.Created };

        foreach (var chunk in chunks)
            await SendAsync(key.TrackId, key.ObservedAt, item.Format, state, chunk, token);

        return false;
    }

    private bool Defer(PlaybackFragment item)
    {
        var key = (item.TrackId, item.ObservedAt);
        deferred.TryGetValue(key, out var items);
        if (deferredBytes + item.Bytes.Length > MaxDeferred || deferredCount == MaxItems
            || items == null && (item.Offset != 0 || deferred.Count == MaxReaders))
        {
            Interlocked.Increment(ref lost);
            return false;
        }

        if (items == null)
        {
            items = [];
            deferred.Add(key, items);
        }

        items.Add(item);
        deferredBytes += item.Bytes.Length;
        deferredCount++;
        return true;
    }

    private async Task RetryDeferredAsync(CancellationToken token)
    {
        foreach (var key in deferred.Keys.ToArray())
        {
            var items = deferred[key];
            var expired = Expired(items[0].Created);
            var revision = expired ? null : await ResolveAsync(key.Id, key.At, token);
            if (!expired && revision == null)
                continue;

            deferred.Remove(key);
            try
            {
                if (expired)
                {
                    Interlocked.Add(ref lost, items.Count);
                    continue;
                }

                foreach (var item in items)
                    await ForwardAsync(item, token, revision);
            }
            finally
            {
                var bytes = items.Sum(item => item.Bytes.Length);
                deferredBytes -= bytes;
                deferredCount -= items.Count;
                Interlocked.Add(ref queued, -bytes);
            }
        }
    }

    private async Task CleanAsync(CancellationToken token)
    {
        foreach (var (key, state) in readers.ToArray())
        {
            if (Expired(state.Created) || await ResolveAsync(key.Id, key.At, token) != state.Revision)
            {
                readers.Remove(key);
                if (state.Reader.BufferedBytes > 0)
                    Interlocked.Increment(ref lost);
                continue;
            }

            if (clock.GetUtcNow() - state.LastWrite >= TimeSpan.FromSeconds(3))
            {
                foreach (var chunk in state.Reader.Flush())
                {
                    readers[key] = state with { Created = state.LastWrite };
                    await SendAsync(key.Id, key.At, state.Format, state, chunk, token);
                }
            }
        }
    }

    private bool Expired(DateTimeOffset created) => clock.GetUtcNow() - created >= RecognitionSettings.Lifetime;

    private async Task<Guid?> ResolveAsync(string id, DateTimeOffset observed, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<AnalysisQueue>();

        return await queue.RevisionAsync(id, observed, token);
    }

    private async Task SendAsync(string id, DateTimeOffset observed, string format, FragmentReader state,
        AudioChunk chunk, CancellationToken token)
    {
        if (Expired(state.Created) || await ResolveAsync(id, observed, token) != state.Revision)
        {
            Interlocked.Increment(ref lost);
            return;
        }

        using var client = clients.CreateClient(ClientName);
        client.Timeout = TimeSpan.FromSeconds(3);
        var path = $"fragments/{state.Revision}/{chunk.StartMs}?trackId={Uri.EscapeDataString(id)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.Endpoint!, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Secret);
        request.Content = new ByteArrayContent(chunk.Audio);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(format);
        request.Content.Headers.Expires = state.Created + RecognitionSettings.Lifetime;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            Interlocked.Increment(ref lost);
    }
}
