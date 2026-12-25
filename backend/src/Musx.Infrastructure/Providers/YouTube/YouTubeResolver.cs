using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;

namespace Musx.Infrastructure.Providers.YouTube;

public sealed class YouTubeResolver : IYouTubeResolver
{
    private const string WatchUrl = "https://www.youtube.com/watch?v=";
    private const string AudioFormat = "bestaudio[ext=m4a][protocol=https][filesize>0]";
    private const string MetadataTemplate = "%(.{id,title,artist,uploader,availability,duration,filesize,url,http_headers})j";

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
    private readonly Func<string, DateTimeOffset, Task>? close;

    public YouTubeResolver(string executable, TimeProvider clock,
        Func<string, DateTimeOffset, Task>? close = null)
    {
        this.executable = executable;
        this.clock = clock;
        this.close = close;
    }

    public static bool IsValidId(string? videoId) =>
        videoId is { Length: 11 } && videoId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public async Task<AudioStream> ResolveAsync(string videoId, CancellationToken cancellationToken)
    {
        if (!IsValidId(videoId))
            throw new YouTubeException(YouTubeErrorCode.InvalidVideoId);

        var observedAt = clock.GetUtcNow();
        AudioStream audio;
        try
        {
            var json = await YtDlp.ReadAsync(executable, Arguments, WatchUrl + videoId, cancellationToken);
            audio = YouTubeAudioParser.Parse(videoId, json, clock.GetUtcNow());
        }
        catch (YouTubeException exception) when (exception.Closed && close != null)
        {
            await close(videoId, observedAt);
            throw;
        }

        if (audio.Availability is "private" or "unlisted" && close != null)
            await close(videoId, observedAt);

        return audio;
    }
}
