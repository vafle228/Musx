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
        YouTubeErrorCode failure,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // stderr может содержать запрос и подписанные ссылки. Читаем его параллельно с выводом, без записи в журнал.
        var output = new StringBuilder();
        var command = Cli.Wrap(executable)
            .WithArguments(CommonArguments.Concat(arguments).Append("--").Append(target))
            .WithStandardOutputPipe(PipeTarget.ToStringBuilder(output, Encoding.UTF8))
            .WithStandardErrorPipe(PipeTarget.ToStream(Stream.Null))
            .WithValidation(CommandResultValidation.None);

        try
        {
            var result = await command.ExecuteAsync(cancellationToken);
            if (result.ExitCode != 0)
                throw new YouTubeException(failure);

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
