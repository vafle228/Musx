using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

public sealed record MoveRequest([property: JsonRequired] string? BeforeEntryId);
