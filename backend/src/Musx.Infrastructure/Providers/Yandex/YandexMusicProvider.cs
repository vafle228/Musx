using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
using Musx.Infrastructure.Providers.Yandex.Models;
using YandexMusic;
using YandexMusic.Authentication;
using YandexMusic.Endpoints;
using YandexMusic.Models.Tracks;
using YandexMusicException = Musx.Infrastructure.Providers.Yandex.Exceptions.YandexMusicException;

namespace Musx.Infrastructure.Providers.Yandex;

public sealed class YandexMusicProvider : IYandexMusic
{
    private const string UserAgent = "MusX/1.0";
    private const string Codec = "mp3";
    private const string Transport = "raw";
    private const string Quality = "nq";
    private static readonly Uri ApiOrigin = new("https://api.music.yandex.net");
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(4);

    private readonly HttpClient client;
    private readonly string token;
    private readonly TimeProvider clock;

    public YandexMusicProvider(HttpClient client, string token, TimeProvider clock)
    {
        if (client.BaseAddress is not null && client.BaseAddress != ApiOrigin
            || client.DefaultRequestHeaders.Authorization is not null
            || string.IsNullOrWhiteSpace(token) || token.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new YandexMusicException();

        this.client = client;
        this.token = token;
        this.clock = clock;
    }

    public static bool IsValidId([NotNullWhen(true)] string? id) =>
        id is { Length: > 0 and <= 15 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    public Task<YandexImportPage> ImportAsync(string category, CancellationToken cancellationToken) =>
        RequestAsync(music => new YandexImportReader(music).ReadAsync(category, cancellationToken), cancellationToken);

    public async Task<YandexTrack[]> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
            return [];

        var result = await RequestAsync(
            music => music.Search.SearchAsync(query, SearchType.Track, cancellationToken: cancellationToken),
            cancellationToken) ?? throw new YandexMusicException();

        return SelectMusic(result.Tracks?.Results, limit);
    }

    public async Task<YandexTrack[]> SimilarAsync(string id, int limit, CancellationToken cancellationToken)
    {
        if (!IsValidId(id))
            throw new YandexMusicException(unavailable: true);

        var result = await RequestAsync(music => music.Tracks.GetSimilarAsync(id, cancellationToken), cancellationToken);

        return SelectMusic(result?.Tracks, limit);
    }

    private static YandexTrack[] SelectMusic(IEnumerable<Track>? tracks, int limit) =>
        (tracks ?? []).Where(track => track is not null && string.IsNullOrEmpty(track.UgcArtistName))
            .Select(YandexTrackMapper.Map)
            .OfType<YandexTrack>()
            .DistinctBy(track => track.Id)
            .Take(limit)
            .ToArray();

    public async Task<YandexTrack> GetAsync(string id, CancellationToken cancellationToken)
    {
        if (!IsValidId(id))
            throw new YandexMusicException(unavailable: true);

        var track = await RequestAsync(music => music.Tracks.GetAsync(id, cancellationToken), cancellationToken,
            trackRequest: true);
        if (track is null)
            throw new YandexMusicException(unavailable: true);

        if (track.Id != id)
            throw new YandexMusicException();

        if (!track.Available || track.Type is TrackType.PodcastEpisode or TrackType.AudioBook)
            throw new YandexMusicException(unavailable: true);

        return YandexTrackMapper.Map(track) ?? throw new YandexMusicException();
    }

    public async Task<AudioStream> ResolveAsync(string id, CancellationToken cancellationToken)
    {
        var track = await GetAsync(id, cancellationToken);

        // GetDirectLinkAsync из SDK может выбрать превью, даже когда сам трек отмечен доступным.
        var info = await RequestAsync(
            music => music.Tracks.GetFileInfoAsync(id, Quality, [Codec], Transport, cancellationToken),
            cancellationToken, trackRequest: true);
        var url = StreamUrl(id, info?.DownloadInfo);
        var size = await ProbeSizeAsync(url, cancellationToken);

        // В ответе get-file-info нет срока жизни ссылки. Ограничиваем её одним сеансом воспроизведения.
        return new AudioStream(track.Title, track.Artist, track.Duration, url, size, UserAgent,
            clock.GetUtcNow() + LinkLifetime, "audio/mpeg", track.CoverUrl);
    }

    private async Task<T> RequestAsync<T>(
        Func<YandexMusicClient, Task<T>> request, CancellationToken cancellationToken, bool trackRequest = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var music = new YandexMusicClient(client, new AuthSession());
        music.Authentication.SignInWithToken(token);

        try
        {
            return await request(music);
        }
        catch (Exception exception) when (IsRequestFailure(exception, cancellationToken))
        {
            var status = (exception as YandexMusicApiException)?.StatusCode;

            throw new YandexMusicException(
                unavailable: trackRequest && status == HttpStatusCode.NotFound,
                unauthorized: status == HttpStatusCode.Unauthorized,
                innerException: exception,
                rateLimited: status == HttpStatusCode.TooManyRequests);
        }
    }

    internal static bool IsRequestFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is YandexMusic.YandexMusicException or HttpRequestException or IOException or OperationCanceledException;

    private static Uri StreamUrl(string id, TrackFileDownloadInfo? file)
    {
        if (file is null || file.TrackId != id)
            throw new YandexMusicException();

        if (file.Quality == "preview")
            throw new YandexMusicException(unavailable: true);

        if (file.Quality is not (Quality or "hq" or "lossless")
            || file.Transport != Transport || file.Codec != Codec || !string.IsNullOrEmpty(file.Key))
            throw new YandexMusicException();

        var value = string.IsNullOrWhiteSpace(file.Url) ? file.Urls?.FirstOrDefault() : file.Url;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0
            || !url.IdnHost.EndsWith(".strm.yandex.net", StringComparison.OrdinalIgnoreCase)
               && !url.IdnHost.EndsWith(".storage.yandex.net", StringComparison.OrdinalIgnoreCase))
            throw new YandexMusicException();

        return url;
    }

    private async Task<long> ProbeSizeAsync(Uri url, CancellationToken cancellationToken)
    {
        // На CDN обращаемся без OAuth. Размер берём у выбранного файла, а не из карточки трека.
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        request.Headers.UserAgent.ParseAdd(UserAgent);

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var headers = response.Content.Headers;
            if (response.StatusCode != HttpStatusCode.PartialContent || headers.ContentLength != 1
                || headers.ContentRange is not { Unit: "bytes", From: 0, To: 0, Length: > 1 } range)
                throw new YandexMusicException();

            return range.Length.Value;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                                          && exception is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new YandexMusicException(innerException: exception);
        }
    }
}
