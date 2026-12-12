using System.Text.Json.Serialization;

namespace Musx.Api.Models.Responses;

public sealed record HistoryPage(
    HistoryItem[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NextCursor = null);
