using System.Text.Json.Serialization;

namespace Musx.Api.Models.Responses;

public sealed record Feedback(
    Guid FeedbackId,
    PlaybackQueue Queue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Replacement? Replacement);
