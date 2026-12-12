namespace Musx.Api.Models.Requests;

public sealed record PrepareRequest(Target Target, string? SourceId = null);
