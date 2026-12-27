namespace Musx.Api.Models.Requests;

public sealed record RecordingAction(string Action, string? TrackId = null, string? Algorithm = null,
    string? Scenario = null, string? Mode = null, string[]? Allowed = null, Guid? Id = null, string? Reason = null);
