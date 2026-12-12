namespace Musx.Api.Models.Responses;

public sealed record Source(
    string SourceId,
    long DurationMs,
    string Provider = "youtube",
    string Kind = "audio",
    int IntroMs = 0,
    bool Available = true,
    bool Downloadable = false);
