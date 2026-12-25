namespace Musx.Infrastructure.Providers.Models;

public sealed record ReleasePosition(
    string Id, string Title, string Kind, string? Cover, DateOnly? Date, int Disc, int Position);
