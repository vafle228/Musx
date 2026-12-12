namespace Musx.Api.Settings;

public sealed class PlaybackSettings
{
    public const string SectionName = "Playback";

    public string? PublicBaseUrl { get; init; }
}
