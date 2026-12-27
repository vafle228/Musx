using System.Diagnostics;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Recognition.Fixtures;

internal static class EncodedProbe
{
    public static string Ffmpeg => Utility("MUSX_PILOT_FFMPEG");
    public static string Fpcalc => Utility("MUSX_PILOT_FPCALC");

    public static async Task<byte[]> CreateAsync(string format, int seconds)
    {
        // При удвоении коэффициента в производной фазы даже за 180 с остаёмся ниже 5,5 кГц.
        var slope = seconds >= 80 ? 8 : 30;
        var signal = $"aevalsrc=sin(2*PI*(300+{slope}*t)*t)*(0.3+0.2*sin(5*t)):s=44100";
        var encoder = format == "mp3"
            ? "-c:a libmp3lame -b:a 128k -f mp3"
            : "-c:a aac -movflags empty_moov+frag_keyframe+default_base_moof -frag_duration 5000000 -f mp4";
        var arguments = $"-hide_banner -loglevel error -f lavfi -i {signal} -t {seconds} -ac 2 {encoder} pipe:1";
        using var process = Process.Start(new ProcessStartInfo(Ffmpeg, arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true
        })!;
        using var result = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var registration = timeout.Token.Register(() => process.Kill());
        await process.StandardOutput.BaseStream.CopyToAsync(result, timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0)
            throw new InvalidDataException("Не удалось закодировать тестовый сигнал.");

        return result.ToArray();
    }

    private static string Utility(string name)
    {
        var path = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(path))
            Assert.Ignore($"Для проверки аудиоутилит задайте {name}.");

        return path;
    }
}
