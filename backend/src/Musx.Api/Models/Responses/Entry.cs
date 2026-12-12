namespace Musx.Api.Models.Responses;

public sealed record Entry(
    string EntryId,
    Track Track,
    string SourceId,
    string SelectionMode,
    string Origin = "manual");
