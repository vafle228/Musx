namespace Musx.Core.Exceptions;

public sealed class PlaybackException : Exception
{
    public PlaybackErrorCode Code { get; }

    public PlaybackException(PlaybackErrorCode code, Exception? innerException = null)
        : base(PlaybackErrorMessages.Get(code), innerException)
    {
        Code = code;
    }
}
