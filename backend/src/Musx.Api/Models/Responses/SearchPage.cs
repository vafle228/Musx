namespace Musx.Api.Models.Responses;

public sealed record SearchPage(
    Track[] Items,
    bool YandexConnected = false,
    Dictionary<string, Track>? Alternatives = null,
    Dictionary<string, Track[]>? Variants = null,
    string[]? Confirmed = null,
    bool Partial = false);
