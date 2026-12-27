namespace Musx.Api.Models.Responses;

public sealed record ReviewCard(string TrackId, string Title, string Artist, long DurationMs, string? Version);
