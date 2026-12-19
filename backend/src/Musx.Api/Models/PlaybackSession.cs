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
    public Track[] Skipped { get; init; } = [];
    public Track[] Scrolled { get; init; } = [];
    public Track[] Pool { get; init; } = [];
    public WaveRotation Rotation { get; init; } = new([]);
    public WaveDiscovery? Discovery { get; init; }
    public WaveFeedback[] GuestFeedback { get; init; } = [];
    public Track[] Omitted { get; init; } = [];
    public string? MoodId { get; init; }

    public PlaybackSession Omit(Track track) =>
        this with { Omitted = Omitted.Append(track).TakeLast(RecentLimit).ToArray() };
}
