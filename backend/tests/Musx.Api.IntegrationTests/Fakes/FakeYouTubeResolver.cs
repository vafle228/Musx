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
    public Dictionary<string, string> Titles { get; } = [];
    public Dictionary<string, TimeSpan> Durations { get; } = [];
    public string? Channel { get; set; }
    public Exception? Failure { get; set; }
    public Exception? FirstFailure { get; set; }
    public TaskCompletionSource<CancellationToken>? Pending { get; set; }

    public async Task<AudioStream> ResolveAsync(string videoId, CancellationToken cancellationToken)
    {
        RequestCount++;
        VideoId = videoId;
        if (RequestCount == 1 && FirstFailure is not null)
            throw FirstFailure;

        if (Failure is not null)
            throw Failure;

        if (Pending is not null)
        {
            Pending.SetResult(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        return new AudioStream(
            Titles.GetValueOrDefault(videoId, "Song"),
            "Artist",
            Durations.GetValueOrDefault(videoId, TimeSpan.FromMinutes(cdn.LongMix ? 90 : 3)),
            new Uri("https://example.googlevideo.com/audio"),
            cdn.SizeBytes,
            "Test",
            clock.GetUtcNow().AddHours(2), Channel: Channel);
    }
}
