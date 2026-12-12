namespace Musx.Api.Models.Responses;

public sealed record Session(string AccessToken, DateTimeOffset ExpiresAt, Profile Profile)
{
    public override string ToString() => nameof(Session);
}
