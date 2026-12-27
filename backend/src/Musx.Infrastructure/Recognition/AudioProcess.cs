using System.ComponentModel;
using System.Diagnostics;
using Musx.Infrastructure.Recognition.Exceptions;

namespace Musx.Infrastructure.Recognition;

internal static class AudioProcess
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(30);

    public static async Task<byte[]> RunAsync(string executable, string arguments, ReadOnlyMemory<byte> input,
        int outputLimit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Start(executable, arguments);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeLimit);
        var token = timeout.Token;

        // При заполненном канале в Windows отмена записи требует остановить также читающий процесс.
        using var registration = token.Register(() => Stop(process));
        try
        {
            var result = ReadAsync(process, outputLimit, token);
            await Task.WhenAll(result, process.StandardError.BaseStream.CopyToAsync(Stream.Null, token),
                WriteAsync(process, input, token), process.WaitForExitAsync(token));
            token.ThrowIfCancellationRequested();

            var bytes = await result;
            if (process.ExitCode != 0 || bytes.Length == 0)
                throw new InvalidDataException(AudioAnalysisErrorMessages.AnalysisFailed);

            return bytes;
        }
        catch (Exception exception) when (token.IsCancellationRequested &&
            exception is OperationCanceledException or IOException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException(AudioAnalysisErrorMessages.AnalysisTimedOut, exception);
        }
        catch (IOException exception) when (process.HasExited && process.ExitCode != 0)
        {
            throw new InvalidDataException(AudioAnalysisErrorMessages.FragmentUnreadable, exception);
        }
        finally
        {
            Stop(process);
        }
    }

    private static Process Start(string executable, string arguments)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }) ?? throw new IOException(AudioAnalysisErrorMessages.StartFailed);
        }
        catch (Win32Exception exception)
        {
            throw new IOException(AudioAnalysisErrorMessages.ToolUnavailable, exception);
        }
    }

    private static async Task WriteAsync(Process process, ReadOnlyMemory<byte> input, CancellationToken token)
    {
        await using var stdin = process.StandardInput.BaseStream;
        await stdin.WriteAsync(input, token);
    }

    private static async Task<byte[]> ReadAsync(Process process, int limit, CancellationToken token)
    {
        var buffer = new byte[Math.Min(64 * 1024, limit)];
        using var result = new MemoryStream();
        while (true)
        {
            var read = await process.StandardOutput.BaseStream.ReadAsync(buffer, token);
            if (read == 0)
                return result.ToArray();

            if (result.Length + read > limit)
            {
                Stop(process);
                throw new InvalidDataException(AudioAnalysisErrorMessages.OutputTooLarge);
            }

            result.Write(buffer, 0, read);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException)
        {
            // Утилита могла завершиться между проверкой и Kill.
        }
    }
}
