using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakeYandexMusic : IYandexMusic
{
    public bool Preview { get; set; }
    public bool Unauthorized { get; set; }
    public bool Offline { get; set; }
    public string? Query { get; private set; }

    public Task<YandexTrack[]> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        Query = query;
        if (Unauthorized)
            throw new YandexMusicException(unauthorized: true);

        if (Offline)
            throw new YandexMusicException(innerException: new IOException("secret"));

        return Task.FromResult(new[] { Track("42"), Track("57") }.Take(limit).ToArray());
    }

    public string? SeedId { get; private set; }

    public Task<YandexTrack[]> SimilarAsync(string id, int limit, CancellationToken cancellationToken)
    {
        SeedId = id;

        return Task.FromResult(new[] { Track("57") });
    }

    public Task<YandexTrack> GetAsync(string id, CancellationToken cancellationToken) => Task.FromResult(Track(id));

    public Task<AudioStream> ResolveAsync(string id, CancellationToken cancellationToken)
    {
        if (Preview)
            throw new YandexMusicException(unavailable: true);

        var track = Track(id);

        return Task.FromResult(new AudioStream(track.Title, track.Artist, track.Duration,
            new Uri("https://s1.strm.yandex.net/song?signature=secret"), FakeCdnHandler.SongSize,
            "MusX", DateTimeOffset.UtcNow.AddHours(1), "audio/mpeg", track.CoverUrl));
    }

    private static YandexTrack Track(string id) =>
        new(id, "Запись " + id, "Исполнитель " + id, TimeSpan.FromMinutes(21), "https://avatars.yandex.net/cover");
}
