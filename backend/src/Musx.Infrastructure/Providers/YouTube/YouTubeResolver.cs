using System.ComponentModel;
using System.Text;
using CliWrap;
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
        "--ignore-config",
        "--no-plugin-dirs",
        "--no-playlist",
        "--js-runtimes", "node",
        "--encoding", "utf-8",
        "--socket-timeout", "10",
        "--extractor-retries", "1",
        "--extractor-args", "youtube:skip=hls",
        "--format", AudioFormat,
        "--print", MetadataTemplate,
        "--"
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

        cancellationToken.ThrowIfCancellationRequested();

        var json = await ReadMetadataAsync(videoId, cancellationToken);

        return YouTubeAudioParser.Parse(videoId, json, clock.GetUtcNow());
    }

    private async Task<string> ReadMetadataAsync(string videoId, CancellationToken cancellationToken)
    {
        // stderr может содержать подписанные ссылки. Читаем его параллельно с выводом, без записи в журнал.
        var output = new StringBuilder();
        var command = Cli.Wrap(executable)
            .WithArguments(Arguments.Append(WatchUrl + videoId))
            .WithStandardOutputPipe(PipeTarget.ToStringBuilder(output, Encoding.UTF8))
            .WithStandardErrorPipe(PipeTarget.ToStream(Stream.Null))
            .WithValidation(CommandResultValidation.None);

        try
        {
            var result = await command.ExecuteAsync(cancellationToken);
            if (result.ExitCode != 0)
                throw new YouTubeException(YouTubeErrorCode.AudioUnavailable);

            return output.ToString();
        }
        catch (Win32Exception exception)
        {
            throw new YouTubeException(YouTubeErrorCode.StartFailed, exception);
        }
        catch (IOException exception)
        {
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse, exception);
        }
    }
}
