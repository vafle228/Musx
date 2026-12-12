namespace Musx.Api.IntegrationTests.Fakes;

public sealed class PlaybackClock : TimeProvider, Microsoft.Extensions.Internal.ISystemClock
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UtcNow => Now;

    public override DateTimeOffset GetUtcNow() => Now;
}
