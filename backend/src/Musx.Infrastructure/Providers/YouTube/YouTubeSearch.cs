using System.Globalization;
using System.Text.RegularExpressions;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public sealed class YouTubeSearch : IYouTubeSearch
{
    private const string MetadataTemplate = "%(.{id,title,channel,duration,description,live_status,availability})j";
    private const int AlbumOutputLimit = 256 * 1024;
    private static readonly Regex AlbumId = new(
        @"\A(?:PL|OLAK5uy_)[a-zA-Z0-9_-]{16,64}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly string[] Arguments =
    [
        "--flat-playlist",
        "--extractor-args", "youtubetab:skip=webpage",
        "--print", MetadataTemplate
    ];

    private readonly string executable;

    public YouTubeSearch(string executable)
    {
        this.executable = executable;
    }

    public static bool IsAlbumId(string id) => AlbumId.IsMatch(id);

    public async Task<YouTubeAlbum> GetAlbumAsync(string playlistId, CancellationToken cancellationToken)
    {
        if (!IsAlbumId(playlistId))
            throw new YouTubeException(YouTubeErrorCode.InvalidLink);

        // Запрашиваем одну дополнительную позицию, чтобы не сохранить усечённый альбом без предупреждения.
        string[] arguments =
        [
            "--flat-playlist", "--skip-download",
            "--playlist-end", (YouTubeAlbumParser.MaxTracks + 1).ToString(CultureInfo.InvariantCulture),
            "--print", "%(.{id,title,channel,uploader,duration,live_status,availability})j",
            "--print", $"playlist:{YouTubeAlbumParser.Header}%(.{{id,title,availability,playlist_count}})j"
        ];
        var target = $"https://www.youtube.com/playlist?list={playlistId}";
        var output = await YtDlp.ReadAsync(executable, arguments, target, cancellationToken, AlbumOutputLimit);

        return YouTubeAlbumParser.Parse(playlistId, output);
    }

    public async Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(
        string query, int limit, CancellationToken cancellationToken)
    {
        // Фиксированный префикс оставляет весь пользовательский ввод внутри поисковой строки.
        var target = $"ytsearch{limit}:{query}";
        var output = await YtDlp.ReadAsync(executable, Arguments, target, cancellationToken);

        return YouTubeSearchParser.Parse(query, output);
    }

    public async Task<IReadOnlyList<YouTubeSearchResult>> RadioAsync(
        string videoId, int limit, CancellationToken cancellationToken)
    {
        if (!YouTubeResolver.IsValidId(videoId))
            throw new YouTubeException(YouTubeErrorCode.InvalidVideoId);

        // У радио YouTube нет фиксированного конца. Ограничиваем чтение до запуска yt-dlp.
        var target = $"https://www.youtube.com/watch?v={videoId}&list=RD{videoId}";
        string[] arguments = ["--flat-playlist", "--playlist-end", limit.ToString(CultureInfo.InvariantCulture),
            "--print", MetadataTemplate];
        var output = await YtDlp.ReadAsync(executable, arguments, target, cancellationToken);

        return YouTubeSearchParser.Parse("", output, videoId);
    }
}
