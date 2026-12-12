namespace Musx.Api.Models.Responses;

public sealed record SearchPage(Track[] Items, bool YandexConnected = false);
