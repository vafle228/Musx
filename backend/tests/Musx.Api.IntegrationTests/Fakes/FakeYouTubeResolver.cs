using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.YouTube.Interfaces;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakeYouTubeResolver : IYouTubeResolver
{
    private readonly TimeProvider clock;
    private readonly FakeCdnHandler cdn;

    public FakeYouTubeResolver(TimeProvider clock, FakeCdnHandler cdn)
    {
        this.clock = clock;
        this.cdn = cdn;
    }

    public int RequestCount { get; private set; }
    public string? VideoId { get; private set; }
    public Exception? Failure { get; set; }
    public Exception? FirstFailure { get; set; }

    public Task<AudioStream> ResolveAsync(string videoId, CancellationToken cancellationToken)
    {
        RequestCount++;
        VideoId = videoId;
        if (RequestCount == 1 && FirstFailure is not null)
            throw FirstFailure;

        if (Failure is not null)
            throw Failure;

        var audio = new AudioStream(
            "Song",
            "Artist",
            TimeSpan.FromMinutes(cdn.LongMix ? 90 : 3),
            new Uri("https://example.googlevideo.com/audio"),
            cdn.SizeBytes,
            "Test",
            clock.GetUtcNow().AddHours(2));

        return Task.FromResult(audio);
    }
}
