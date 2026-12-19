using Musx.Api.Models.Responses;
using WaveFeedback = Musx.Core.Entities.WaveFeedback;

namespace Musx.Api.Models;

internal sealed record PlaybackSession
{
    public const int RecentLimit = 30;
    public static readonly PlaybackSession Empty = new();

    public PlaybackQueue Queue { get; init; } = new(0, null, null, []);
    public Guid? YandexConnectionId { get; init; }
    public Guid? YandexHostId { get; init; }
    public Track[] Recent { get; init; } = [];
    public RecentPlay[] Plays { get; init; } = [];
    public string? SkippedEntryId { get; init; }
    public DateTimeOffset? ModeSince { get; init; }
    public DateTimeOffset? MoodSince { get; init; }
    public DateTimeOffset? RefreshedAt { get; init; }
    public Track[] Scrolled { get; init; } = [];
    public Track[] Pool { get; init; } = [];
    public WaveRotation Rotation { get; init; } = new([]);
    public WaveDiscovery? Discovery { get; init; }
    public WaveFeedback[] GuestFeedback { get; init; } = [];
    public Track[] Omitted { get; init; } = [];
    public string? MoodId { get; init; }

    public PlaybackSession Omit(Track track) =>
        Omitted.Any(item => item.TrackId == track.TrackId) ? this : this with { Omitted = [.. Omitted, track] };
}
