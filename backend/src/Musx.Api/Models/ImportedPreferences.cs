using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Models;

public sealed record ImportedPreferences(
    Track[] Hints,
    Track[] HistoryTracks,
    WaveImport[] History,
    IReadOnlySet<string>? LikeIds = null)
{
    public static readonly ImportedPreferences Empty = new([], [], []);
}
