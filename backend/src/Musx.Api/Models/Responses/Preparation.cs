namespace Musx.Api.Models.Responses;

public sealed record Preparation(
    string PreparationId,
    Track Track,
    string SourceId,
    string SelectionMode,
    DateTimeOffset ExpiresAt,
    Media Media,
    string Status = "ready");
