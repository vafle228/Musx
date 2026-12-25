namespace Musx.Infrastructure.Providers.YouTube.Exceptions;

public sealed class YouTubeException : Exception
{
    public YouTubeException(YouTubeErrorCode code, Exception? innerException = null)
        : base(YouTubeErrorMessages.Get(code), innerException)
    {
        Code = code;
    }

    public YouTubeErrorCode Code { get; }
    public bool Closed { get; init; }
}
