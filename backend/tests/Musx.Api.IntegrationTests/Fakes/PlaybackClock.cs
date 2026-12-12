namespace Musx.Api.IntegrationTests.Fakes;

public sealed class PlaybackClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}
