namespace Musx.Core.Exceptions;

public sealed class PlaybackException : Exception
{
    public PlaybackErrorCode Code { get; }

    public PlaybackException(PlaybackErrorCode code)
        : base(PlaybackErrorMessages.Get(code))
    {
        Code = code;
    }
}
