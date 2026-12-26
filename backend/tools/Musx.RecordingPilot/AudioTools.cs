using System.Diagnostics;
using System.Text.Json;

namespace Musx.RecordingPilot;

internal static class AudioTools
{
    private static readonly string Fpcalc = Environment.GetEnvironmentVariable("MUSX_PILOT_FPCALC") ?? "fpcalc";
    private static readonly string Ffmpeg = Environment.GetEnvironmentVariable("MUSX_PILOT_FFMPEG") ?? "ffmpeg";
    private static readonly string Pcm = $"-f f32le -ar {Signal.Rate} -ac 2";
    private const string Quiet = "-hide_banner -loglevel error";
    private const int TimeoutSeconds = 45;

    public static async Task<uint[]> FingerprintAsync(Signal signal, CancellationToken cancellationToken)
    {
        // Без -length 0 fpcalc обрезает длинные сеты на 120-й секунде.
        var output = await PipeAsync(Fpcalc, $"-format f32le -rate {Signal.Rate} -channels 2 -length 0 -algorithm 2 -raw -json -",
            signal.Interleave(), cancellationToken);
        return ParseFingerprint(output);
    }

    internal static uint[] ParseFingerprint(byte[] output)
    {
        const string message = "fpcalc не вернул корректный непустой аудиоотпечаток.";
        try
        {
            using var json = JsonDocument.Parse(output);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("fingerprint", out var value)
                || value.Deserialize<uint[]>() is not { Length: > 0 } fingerprint)
                throw new InvalidDataException(message);

            return fingerprint;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(message, ex);
        }
    }

    public static async Task<Signal> TranscodeAsync(Signal source, CancellationToken cancellationToken)
    {
        var mp3 = await PipeAsync(Ffmpeg, $"{Quiet} {Pcm} -i pipe:0 -codec:a libmp3lame -b:a 48k -f mp3 pipe:1",
            source.Interleave(), cancellationToken);
        var decoded = await PipeAsync(Ffmpeg, $"{Quiet} -f mp3 -i pipe:0 {Pcm} pipe:1", mp3, cancellationToken);
        return Signal.FromStereo(decoded);
    }

    public static async Task ExportAsync(string path, Signal source, CancellationToken cancellationToken)
    {
        var wav = await PipeAsync(Ffmpeg, $"{Quiet} {Pcm} -i pipe:0 -f wav pipe:1", source.Interleave(), cancellationToken);
        await File.WriteAllBytesAsync(path, wav, cancellationToken);
    }

    private static async Task<byte[]> PipeAsync(string file, string arguments, byte[] input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Не удалось запустить аудиоутилиту.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        var token = timeout.Token;
        // На Windows отмена записи в уже заполненный канал может потребовать завершения читателя.
        using var registration = token.Register(() => Stop(process));
        using var output = new MemoryStream();
        try
        {
            await Task.WhenAll(
                process.StandardOutput.BaseStream.CopyToAsync(output, token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, token),
                WriteInputAsync(process, input, token),
                process.WaitForExitAsync(token));

            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || output.Length == 0)
                throw new InvalidDataException($"{Path.GetFileName(file)} завершился с кодом {process.ExitCode}.");

            return output.ToArray();
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is IOException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException("Обработка звука прервана.", ex, cancellationToken);

            throw new TimeoutException($"{Path.GetFileName(file)} не завершился за {TimeoutSeconds} с.", ex);
        }
        finally
        {
            Stop(process);
        }
    }

    private static async Task WriteInputAsync(Process process, byte[] input, CancellationToken cancellationToken)
    {
        await using var stdin = process.StandardInput;
        await stdin.BaseStream.WriteAsync(input, cancellationToken);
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
            // Процесс мог завершиться между HasExited и Kill.
        }
    }
}
