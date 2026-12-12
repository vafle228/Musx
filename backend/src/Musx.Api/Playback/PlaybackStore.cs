using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;

namespace Musx.Api.Playback;

public record Target(string Type, string TrackId);
public record PrepareRequest(Target Target, string? SourceId = null);
public record Activation(string PreparationId);
public record Source(string SourceId, long DurationMs, string Provider = "youtube", string Kind = "audio",
    int IntroMs = 0, bool Available = true, bool Downloadable = false);
public record Track(string TrackId, string Title, string Artist, string DefaultSourceId, Source[] Sources,
    string Kind = "uncertain", bool Liked = false);
public record Media(string Url, DateTimeOffset ExpiresAt, long SizeBytes, string ContentType = "audio/mp4", string Quality = "high");
public record Preparation(string PreparationId, Track Track, string SourceId, string SelectionMode,
    DateTimeOffset ExpiresAt, Media Media, string Status = "ready");
public record Entry(string EntryId, Track Track, string SourceId, string SelectionMode, string Origin = "manual");
public record PlaybackQueue(long Revision, Entry? Current, Entry? Previous, Entry[] Upcoming, bool WaveActive = false);

// До MX-004 вкладка хранит случайный идентификатор сеанса. На сервере подтверждаем только
// текущую запись. Ручная очередь и рекомендации пока остаются в клиенте.
internal sealed class PlaybackStore(IMemoryCache cache, TimeProvider clock)
{
    private sealed record Reservation(string Owner, Preparation Preparation, string Ticket, PreparedAudio Audio)
    {
        public bool Active { get; set; }
    }

    private static readonly PlaybackQueue Empty = new(0, null, null, []);
    private readonly Lock gate = new();

    public PlaybackQueue GetQueue(string owner) => cache.Get<PlaybackQueue>(owner) ?? Empty;

    public Preparation Create(string owner, string baseUrl, string videoId, string selection, PreparedAudio prepared)
    {
        var audio = prepared.Audio;
        var id = Guid.NewGuid().ToString("N");
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var source = new Source("yt_" + videoId, (long)audio.Duration.TotalMilliseconds);
        var track = new Track(videoId, audio.Title, audio.Artist, source.SourceId, [source]);
        var now = clock.GetUtcNow();
        DateTimeOffset Limit(DateTimeOffset date) => date < audio.ExpiresAt ? date : audio.ExpiresAt;
        var media = new Media($"{baseUrl}/media/{id}?ticket={ticket}", Limit(now.AddHours(4)), prepared.SizeBytes);
        var ready = new Preparation(id, track, source.SourceId, selection,
            Limit(now.AddMinutes(5)), media);
        cache.Set(id, new Reservation(owner, ready, ticket, prepared), ready.ExpiresAt.AddMinutes(1));
        return ready;
    }

    public IResult Change(string owner, string id, long? revision)
    {
        lock (gate)
        {
            if (cache.Get(id) is not Reservation item || item.Owner != owner)
                return PlaybackApi.Error(404, "not_found", "Подготовка не найдена.");
            if (item.Active)
                return PlaybackApi.Error(409, "already_active", "Переход уже подтверждён.");
            var ready = item.Preparation;
            if (clock.GetUtcNow() >= ready.ExpiresAt)
                return PlaybackApi.Error(410, "expired", "Срок подготовки истёк.");
            if (revision is null)
            {
                cache.Remove(id);
                return Results.NoContent();
            }
            var queue = GetQueue(owner);
            if (queue.Revision != revision)
                return PlaybackApi.Error(409, "queue_changed", "Очередь изменилась. Повторите выбор.");
            var entry = new Entry(id, ready.Track, ready.SourceId, ready.SelectionMode);
            var next = new PlaybackQueue(queue.Revision + 1, entry, queue.Current, []);
            item.Active = true;
            cache.Set(id, item, ready.Media.ExpiresAt);
            cache.Set(owner, next, TimeSpan.FromDays(1));
            return Results.Ok(next);
        }
    }

    public PreparedAudio? Open(string id, string? ticket)
    {
        lock (gate)
        {
            if (cache.Get(id) is not Reservation item || item.Ticket != ticket) return null;
            var expires = item.Active ? item.Preparation.Media.ExpiresAt : item.Preparation.ExpiresAt;
            return clock.GetUtcNow() < expires ? item.Audio : null;
        }
    }
}
