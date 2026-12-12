namespace Musx.Api.Models.Requests;

public sealed record EnqueueRequest(string TrackId, string Placement, string? SourceId = null);
