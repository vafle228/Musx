namespace Musx.Infrastructure.Providers.Models;

public sealed record PublicationDetails(string? Version, Performer[] Artists, ReleasePosition[] Positions);
