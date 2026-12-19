using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Models;

internal sealed record WavePreferences(
    WaveProfile Profile,
    Track[] Favorites,
    WaveSeed[] Directions,
    WaveCandidate[] Unreported);
