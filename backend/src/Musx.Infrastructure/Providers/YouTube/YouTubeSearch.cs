using System.Globalization;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public sealed class YouTubeSearch : IYouTubeSearch
{
    private const string MetadataTemplate = "%(.{id,title,channel,duration,description,live_status})j";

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

        return YouTubeSearchParser.Parse("", output);
    }
}
