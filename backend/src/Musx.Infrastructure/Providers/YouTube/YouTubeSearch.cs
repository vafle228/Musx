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
    private readonly TimeProvider clock;
    private readonly Func<string[], DateTimeOffset, Task>? close;

    public YouTubeSearch(string executable, TimeProvider? clock = null, Func<string[], DateTimeOffset, Task>? close = null)
    {
        this.executable = executable;
        this.clock = clock ?? TimeProvider.System;
        this.close = close;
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

        return await ReadAsync(arguments, target, (output, closed) => YouTubeAlbumParser.Parse(playlistId, output, closed),
            cancellationToken, AlbumOutputLimit);
    }

    public async Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(
        string query, int limit, CancellationToken cancellationToken)
    {
        // Фиксированный префикс оставляет весь пользовательский ввод внутри поисковой строки.
        var target = $"ytsearch{limit}:{query}";

        return await ReadAsync(Arguments, target, (output, closed) => YouTubeSearchParser.Parse(query, output, closed: closed),
            cancellationToken);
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

        return await ReadAsync(arguments, target, (output, closed) => YouTubeSearchParser.Parse("", output, videoId, closed),
            cancellationToken);
    }

    private async Task<T> ReadAsync<T>(string[] arguments, string target, Func<string, ISet<string>, T> parse,
        CancellationToken cancellationToken, int? outputLimit = null)
    {
        var observedAt = clock.GetUtcNow();
        var output = await YtDlp.ReadAsync(executable, arguments, target, cancellationToken, outputLimit);
        var closed = new HashSet<string>();
        try
        {
            return parse(output, closed);
        }
        finally
        {
            // Даже если весь альбом оказался недоступен, статус отдельных публикаций уже известен.
            if (closed.Count > 0 && close != null)
                await close(closed.ToArray(), observedAt);
        }
    }
}
