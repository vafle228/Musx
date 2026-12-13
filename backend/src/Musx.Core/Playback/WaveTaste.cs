namespace Musx.Core.Playback;

public sealed record WaveTaste(WaveCandidate Track, bool Positive, bool ArtistOnly = false);
