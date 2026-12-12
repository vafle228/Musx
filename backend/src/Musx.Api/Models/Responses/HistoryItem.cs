namespace Musx.Api.Models.Responses;

public sealed record HistoryItem(
    Guid PlayId,
    Track Track,
    string SourceId,
    DateTimeOffset StartedAt,
    long PositionMs,
    long ListenedMs);
