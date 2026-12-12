namespace Musx.Infrastructure.Providers.Models;

public sealed record PreparedAudio(AudioStream Audio, byte[] SeekIndex)
{
    public long SizeBytes => Audio.SizeBytes + SeekIndex.Length;
}
