using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public sealed class YouTubeSearch : IYouTubeSearch
{
    private static readonly string[] Arguments =
    [
        "--flat-playlist",
        "--extractor-args", "youtubetab:skip=webpage",
        "--print", "%(.{id,title,channel,duration,description,live_status})j"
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
        var output = await YtDlp.ReadAsync(executable, Arguments, target,
            YouTubeErrorCode.SearchUnavailable, cancellationToken);

        return YouTubeSearchParser.Parse(query, output);
    }
}
