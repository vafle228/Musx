namespace Musx.Infrastructure.Providers.YouTube.Models;

public sealed record YouTubeAudio(
    string Title,
    string Artist,
    TimeSpan Duration,
    Uri Url,
    long SizeBytes,
    string UserAgent,
    DateTimeOffset ExpiresAt);
