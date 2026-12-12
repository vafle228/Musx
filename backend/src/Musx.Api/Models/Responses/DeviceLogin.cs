namespace Musx.Api.Models.Responses;

public sealed record DeviceLogin(
    Guid ConnectionId, string UserCode, Uri VerificationUrl, int IntervalSeconds, int ExpiresInSeconds);
