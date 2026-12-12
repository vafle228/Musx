namespace Musx.Api.Settings;

internal sealed class YouTubeSettings
{
    public const string SectionName = "YouTube";

    public string Executable { get; init; } = "yt-dlp";
}
