using Musx.Core.Exceptions;

namespace Musx.Core.Playback;

public sealed record PreparationState
{
    private static readonly TimeSpan ConfirmationWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MediaLifetime = TimeSpan.FromHours(4);

    public DateTimeOffset ExpiresAt { get; }
    public DateTimeOffset MediaExpiresAt { get; }
    public bool Active { get; private init; }

    public PreparationState(DateTimeOffset now, DateTimeOffset sourceExpiresAt)
    {
        ExpiresAt = Earlier(now + ConfirmationWindow, sourceExpiresAt);
        MediaExpiresAt = Earlier(now + MediaLifetime, sourceExpiresAt);
    }

    public bool CanPlay(DateTimeOffset now) => now < (Active ? MediaExpiresAt : ExpiresAt);

    public void EnsurePending(DateTimeOffset now)
    {
        if (Active)
            throw new PlaybackException(PlaybackErrorCode.AlreadyActive);

        if (now >= ExpiresAt)
            throw new PlaybackException(PlaybackErrorCode.PreparationExpired);
    }

    public PreparationState Activate(DateTimeOffset now, long expectedRevision, long currentRevision)
    {
        EnsurePending(now);

        if (expectedRevision != currentRevision)
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        return this with { Active = true };
    }

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) =>
        left < right ? left : right;
}
