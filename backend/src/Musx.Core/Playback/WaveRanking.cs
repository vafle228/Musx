namespace Musx.Core.Playback;

public sealed record WaveRanking(double Weight, IEnumerable<WaveCandidate> Tracks);
