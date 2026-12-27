using Musx.Core.Recognition;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record AnalysisCard(string TrackId, Guid Revision, string Kind, string? Version,
    string Title, string Artist, long Duration, string[] Previous, string[] Aliases, string? ExternalId,
    long Generation = 1, bool ContentChanged = false)
{
    public RecordingProfile Profile(AudioFingerprint[] fragments) =>
        new(Title, Artist, (int)Math.Min(Duration, int.MaxValue), fragments, ExternalId, Aliases, Previous, Version);
}
