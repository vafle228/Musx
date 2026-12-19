namespace Musx.Api.Models.Responses;

public sealed record Source(
    string SourceId,
    long DurationMs,
    string Provider = Source.YouTubeProvider,
    string Kind = "audio",
    int IntroMs = 0,
    bool Available = true)
{
    private const string YouTubeProvider = "youtube";
    private const string YandexProvider = "yandex";

    public bool Downloadable => Available && Provider is YouTubeProvider or YandexProvider;
}
