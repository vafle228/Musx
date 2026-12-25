namespace Musx.Infrastructure.Providers.Models;

public sealed record AudioStream(
    string Title,
    string Artist,
    TimeSpan Duration,
    Uri Url,
    long SizeBytes,
    string UserAgent,
    DateTimeOffset ExpiresAt,
    string ContentType = "audio/mp4",
    string? CoverUrl = null,
    string? Availability = null,
    string? Channel = null);
