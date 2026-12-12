using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

public sealed record ConfirmConnection([property: JsonRequired] Guid ConnectionId);
