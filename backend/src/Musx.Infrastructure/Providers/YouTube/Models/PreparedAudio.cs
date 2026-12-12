namespace Musx.Infrastructure.Providers.YouTube.Models;

public sealed record PreparedAudio(YouTubeAudio Audio, byte[] SeekIndex)
{
    public long SizeBytes => Audio.SizeBytes + SeekIndex.Length;
}
