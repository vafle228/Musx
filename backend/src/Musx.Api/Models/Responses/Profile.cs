namespace Musx.Api.Models.Responses;

public sealed record Profile(Guid UserId, string Name, string Email);
