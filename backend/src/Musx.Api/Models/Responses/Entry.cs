namespace Musx.Api.Models.Responses;

public sealed record Entry(
    string EntryId,
    Track Track,
    string SourceId,
    string SelectionMode,
    string Origin = "manual",
    bool Pinned = false,
    bool Explicit = false,
    string? Category = null);
