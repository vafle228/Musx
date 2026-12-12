using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public sealed class YouTubeResolver : IYouTubeResolver
{
    private const string WatchUrl = "https://www.youtube.com/watch?v=";
    private const string AudioFormat = "bestaudio[ext=m4a][protocol=https][filesize>0]";
    private const string MetadataTemplate = "%(.{id,title,artist,uploader,duration,filesize,url,http_headers})j";

    private static readonly string[] Arguments =
    [
        "--no-playlist",
        "--js-runtimes", "node",
        "--extractor-args", "youtube:skip=hls",
        "--format", AudioFormat,
        "--print", MetadataTemplate
    ];

    private readonly string executable;
    private readonly TimeProvider clock;

    public YouTubeResolver(string executable, TimeProvider clock)
    {
        this.executable = executable;
        this.clock = clock;
    }

    public static bool IsValidId(string? videoId) =>
        videoId is { Length: 11 } && videoId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public async Task<YouTubeAudio> ResolveAsync(string videoId, CancellationToken cancellationToken)
    {
        if (!IsValidId(videoId))
            throw new YouTubeException(YouTubeErrorCode.InvalidVideoId);

        var json = await YtDlp.ReadAsync(executable, Arguments, WatchUrl + videoId,
            YouTubeErrorCode.AudioUnavailable, cancellationToken);

        return YouTubeAudioParser.Parse(videoId, json, clock.GetUtcNow());
    }
}
