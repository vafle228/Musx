namespace Musx.Api.Models.Responses;

public sealed record Media(
    string Url,
    DateTimeOffset ExpiresAt,
    long SizeBytes,
    string ContentType = "audio/mp4",
    string Quality = "high");
