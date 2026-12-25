using System.ComponentModel;
using System.Text;
using CliWrap;
using Musx.Infrastructure.Providers.YouTube.Exceptions;

namespace Musx.Infrastructure.Providers.YouTube;

internal static class YtDlp
{
    private static readonly string[] CommonArguments =
    [
        "--ignore-config",
        "--no-plugin-dirs",
        "--encoding", "utf-8",
        "--socket-timeout", "10",
        "--extractor-retries", "1"
    ];

    public static async Task<string> ReadAsync(
        string executable,
        string[] arguments,
        string target,
        CancellationToken cancellationToken,
        int? outputLimit = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // stderr может содержать запрос и подписанные ссылки. Сохраняем только признак отказа.
        var unavailable = false;
        var closed = false;
        var output = new StringBuilder();
        var command = Cli.Wrap(executable)
            .WithArguments(CommonArguments.Concat(arguments).Append("--").Append(target))
            .WithStandardOutputPipe(outputLimit is int limit
                ? PipeTarget.Create((stream, token) => ReadLimitedAsync(stream, output, limit, token))
                : PipeTarget.ToStringBuilder(output, Encoding.UTF8))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
            {
                unavailable |= YouTubeAudioParser.IsAudioUnavailable(line);
                closed |= YouTubeAudioParser.IsClosed(line);
            }, Encoding.UTF8))
            .WithValidation(CommandResultValidation.None);

        try
        {
            var result = await command.ExecuteAsync(cancellationToken);
            if (result.ExitCode != 0 && closed)
                throw new YouTubeException(YouTubeErrorCode.AudioUnavailable) { Closed = true };
            if (result.ExitCode != 0)
                throw new YouTubeException(unavailable ? YouTubeErrorCode.AudioUnavailable : YouTubeErrorCode.ProviderUnavailable);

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

    private static async Task ReadLimitedAsync(Stream stream, StringBuilder output, int limit, CancellationToken cancellationToken)
    {
        // Один лишний байт позволяет отличить полный ответ от обрезанного JSON.
        var bytes = new byte[limit + 1];
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        if (count > limit)
        {
            await stream.CopyToAsync(Stream.Null, cancellationToken);
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse);
        }

        output.Append(Encoding.UTF8.GetString(bytes, 0, count));
    }
}
