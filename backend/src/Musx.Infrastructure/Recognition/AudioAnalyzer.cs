using System.Runtime.InteropServices;
using System.Text.Json;
using Musx.Core.Recognition;
using Musx.Infrastructure.Recognition.Exceptions;
using static Musx.Core.Recognition.AudioFingerprint;

namespace Musx.Infrastructure.Recognition;

public sealed class AudioAnalyzer
{
    public const int MaxAudioBytes = 16 * 1024 * 1024;
    private const int MaxJsonBytes = 32 * 1024;
    private const int StereoFrameSize = sizeof(float) * 2;
    private const int MaxPcmBytes = MaximumSeconds * SampleRate * StereoFrameSize;
    private readonly string ffmpeg;
    private readonly string fpcalc;

    public AudioAnalyzer(string ffmpeg = "ffmpeg", string fpcalc = "fpcalc")
    {
        this.ffmpeg = ffmpeg;
        this.fpcalc = fpcalc;
    }

    public async Task<AudioFingerprint> AnalyzeAsync(ReadOnlyMemory<byte> audio, string format, int startMs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (audio.Length is <= 0 or > MaxAudioBytes || startMs is < 0 or > int.MaxValue - MaximumSeconds * 1000)
            throw new InvalidDataException(AudioAnalysisErrorMessages.InvalidBounds);

        var demuxer = format switch
        {
            "mp3" or "audio/mpeg" => "mp3",
            "mp4" or "audio/mp4" => "mov",
            _ => throw new InvalidDataException(AudioAnalysisErrorMessages.UnsupportedFormat)
        };

        // Только заданный контейнер из stdin, без обращения к файлам и сетевым протоколам из метаданных.
        var decode = "-nostdin -hide_banner -loglevel error -xerror -err_detect explode -max_alloc 33554432 " +
            $"-threads 1 -protocol_whitelist pipe -codec_whitelist mp3,mp3float,aac -f {demuxer} -i pipe:0 " +
            $"-map 0:a:0 -vn -sn -dn -ac 2 -ar {SampleRate} -f f32le pipe:1";
        var pcm = await AudioProcess.RunAsync(ffmpeg, decode, audio, MaxPcmBytes, cancellationToken);
        if (pcm.Length % StereoFrameSize != 0 || pcm.Length < MinimumSeconds * SampleRate * StereoFrameSize)
            throw new InvalidDataException(AudioAnalysisErrorMessages.InsufficientAudio);

        var arguments = $"-format f32le -rate {SampleRate} -channels 2 -length 0 -algorithm 2 -raw -json -";
        var json = await AudioProcess.RunAsync(fpcalc, arguments, pcm, MaxJsonBytes, cancellationToken);
        var chromaprint = Parse(json);

        var samples = MemoryMarshal.Cast<byte, float>(pcm.AsSpan());
        var left = new float[samples.Length / 2];
        var right = new float[left.Length];
        for (var i = 0; i < left.Length; i++)
        {
            left[i] = samples[2 * i];
            right[i] = samples[2 * i + 1];
        }

        return Extract(startMs, left, right, chromaprint, cancellationToken);
    }

    private static uint[] Parse(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("fingerprint", out var value)
                || value.Deserialize<uint[]>() is not { Length: > 0 } values)
                throw new InvalidDataException(AudioAnalysisErrorMessages.InvalidChromaprint);

            return values;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(AudioAnalysisErrorMessages.InvalidChromaprint, exception);
        }
    }
}
