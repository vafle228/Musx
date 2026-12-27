namespace Musx.Api.IntegrationTests.Fakes;

internal sealed record RelayPacket(
    HttpMethod Method, Uri Address, string? Authorization, string[] Headers,
    string? ContentType, string[] ContentHeaders, DateTimeOffset? Expires, byte[] Body);
