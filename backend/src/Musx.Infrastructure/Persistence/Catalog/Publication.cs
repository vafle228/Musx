namespace Musx.Infrastructure.Persistence.Catalog;

public sealed record Publication(
    string TrackId, string Title, string Artist, string Kind, long DurationMs, string? Cover,
    string? Channel, string Format, int IntroMs, bool Official, bool Exact = false, string? Version = null);
