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
    public YandexTrack[] SearchResults { get; set; } = [Track("42"), Track("57")];
    public int SearchCount { get; private set; }
    public Dictionary<string, YandexImportPage> ImportPages { get; } = [];
    public List<string> ImportRequests { get; } = [];
    public string? RateLimitedCategory { get; set; }
    public TaskCompletionSource? ImportStarted { get; set; }
    public TaskCompletionSource? ResumeImport { get; set; }

    public async Task<YandexImportPage> ImportAsync(string category, CancellationToken cancellationToken)
    {
        ImportRequests.Add(category);
        ImportStarted?.TrySetResult();
        if (ResumeImport is not null)
            await ResumeImport.Task.WaitAsync(cancellationToken);

        if (Unauthorized)
            throw new YandexMusicException(unauthorized: true);
        if (category == RateLimitedCategory)
            throw new YandexMusicException(rateLimited: true);

        return ImportPages.GetValueOrDefault(category)
            ?? throw new YandexMusicException(innerException: new IOException("secret"));
    }

    public void UseFocusPlaylist()
    {
        // Первые две записи одноимённые, но от разных исполнителей.
        (string Title, string Artist)[] songs =
        [
            ("Север", "Полюс"), ("Север", "Атлас"), ("Острова", "Радар"), ("Мосты", "Берег"),
            ("Туман", "Девять миль"), ("Белая ночь", "Лес"), ("Горизонт", "Маяк"), ("Мимо", "Порт"),
            ("Письма", "Лето"), ("Волны", "Март"), ("Апрель", "Дождь"), ("Первый снег", "Море"),
            ("Полет", "Юг"), ("Ветер", "Мира"), ("Медленно", "Рассвет"), ("Окна", "Крыши"),
            ("Тише", "Огонь"), ("Поезда", "Иней"), ("Облака", "Тени"), ("В пути", "Аллея")
        ];
        SearchResults = songs.Select((song, i) => new YandexTrack(
            (101 + i).ToString(), song.Title, song.Artist, TimeSpan.FromSeconds(191 + i), null)).ToArray();
    }

    public Task<YandexTrack[]> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        Query = query;
        SearchCount++;
        if (Unauthorized)
            throw new YandexMusicException(unauthorized: true);

        if (Offline)
            throw new YandexMusicException(innerException: new IOException("secret"));

        return Task.FromResult(SearchResults.Take(limit).ToArray());
    }

    public string? SeedId { get; private set; }

    public Task<YandexTrack[]> SimilarAsync(string id, int limit, CancellationToken cancellationToken)
    {
        SeedId = id;

        return Task.FromResult(new[] { Track("57") });
    }

    public Task<YandexTrack> GetAsync(string id, CancellationToken cancellationToken) => Task.FromResult(Find(id));

    public Task<AudioStream> ResolveAsync(string id, CancellationToken cancellationToken)
    {
        if (Preview)
            throw new YandexMusicException(unavailable: true);

        var track = Find(id);

        return Task.FromResult(new AudioStream(track.Title, track.Artist, track.Duration,
            new Uri("https://s1.strm.yandex.net/song?signature=secret"), FakeCdnHandler.SongSize,
            "MusX", DateTimeOffset.UtcNow.AddHours(1), "audio/mpeg", track.CoverUrl));
    }

    private YandexTrack Find(string id) => SearchResults.FirstOrDefault(track => track.Id == id) ?? Track(id);

    private static YandexTrack Track(string id) =>
        new(id, "Запись " + id, "Исполнитель " + id, TimeSpan.FromMinutes(21), "https://avatars.yandex.net/cover");
}
