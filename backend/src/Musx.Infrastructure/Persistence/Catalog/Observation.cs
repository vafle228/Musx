using Musx.Infrastructure.Providers.Models;

namespace Musx.Infrastructure.Persistence.Catalog;

public sealed record Observation(
    Publication Card, DateTimeOffset ObservedAt, bool Public, PublicationDetails? Details = null);
