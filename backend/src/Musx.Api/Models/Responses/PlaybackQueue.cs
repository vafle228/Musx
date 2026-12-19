namespace Musx.Api.Models.Responses;

public sealed record PlaybackQueue(
    long Revision,
    Entry? Current,
    Entry? Previous,
    Entry[] Upcoming,
    bool WaveActive = false,
    long PositionMs = 0,
    string? CurrentPreparationId = null,
    bool CurrentMediaExpired = false);
