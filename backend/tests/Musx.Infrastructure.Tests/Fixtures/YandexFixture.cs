using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Musx.Infrastructure.Tests.Fixtures;

internal static class YandexFixture
{
    public const string Token = "listener-token";
    public const string Id = "33221455";
    public const string Url = "https://s1.strm.yandex.net/music-v2/song";
    public const string Cover = "avatars.yandex.net/get-music-content/11/22/%%";
    public const string CoverUrl = "https://avatars.yandex.net/get-music-content/11/22/400x400";

    public static object Track(object id, bool available = true, string type = "music", string cover = Cover,
        string title = "Север", string version = "Live", string artist = "Первый") =>
        new
        {
            id, available, type, title, version,
            durationMs = 212345,
            fileSize = 100,
            artists = new[] { new { name = artist }, new { name = "Второй" } },
            coverUri = cover
        };

    public static HttpResponseMessage Tracks(params object[] tracks) => Result(tracks);

    public static HttpResponseMessage Search(params object[] tracks) => Result(new { tracks = new { results = tracks } });

    public static HttpResponseMessage Similar(params object[] similarTracks) => Result(new { similarTracks });

    public static HttpResponseMessage FileInfo(string url = Url, string id = Id, string quality = "nq",
        string codec = "mp3", string transport = "raw", string? key = null) =>
        Result(new { downloadInfo = new { trackId = id, quality, codec, transport, key, url } });

    public static HttpResponseMessage Probe(HttpStatusCode status = HttpStatusCode.PartialContent,
        string contentRange = "bytes 0-0/4200000", int length = 1)
    {
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(new byte[length]) };
        response.Content.Headers.ContentRange = ContentRangeHeaderValue.Parse(contentRange);

        return response;
    }

    public static HttpResponseMessage Account() => Result(new { account = new { uid = 42 } });

    public static HttpResponseMessage Likes(params string[] ids) =>
        Result(new { library = new { uid = 42, tracks = ids.Select(id => new { id }) } });

    public static object HistoryDay(string date, params string[] ids) =>
        new
        {
            date,
            items = new[]
            {
                new { tracks = ids.Select(id => new { type = "track", data = new { item_id = new { track_id = id } } }) }
            }
        };

    public static HttpResponseMessage Result(object result) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { result }) };
}
