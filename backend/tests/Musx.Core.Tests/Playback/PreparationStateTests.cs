using AwesomeAssertions;
using Musx.Core.Exceptions;
using Musx.Core.Playback;
using NUnit.Framework;

namespace Musx.Core.Tests.Playback;

public sealed class PreparationStateTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [TestCase(2, 2, 2)]
    [TestCase(60, 5, 60)]
    [TestCase(300, 5, 240)]
    public void Create_LimitsBothLifetimes_BySourceExpiry(int sourceMinutes, int pendingMinutes, int activeMinutes)
    {
        // Arrange
        var expiry = Now.AddMinutes(sourceMinutes);

        // Act
        var state = new PreparationState(Now, expiry);

        // Assert
        state.ExpiresAt.Should().Be(Now.AddMinutes(pendingMinutes));
        state.MediaExpiresAt.Should().Be(Now.AddMinutes(activeMinutes));
    }

    [Test]
    public void Activate_ExtendsPlayback_WithoutChangingPendingSnapshot()
    {
        // Arrange
        var pending = new PreparationState(Now, Now.AddHours(2));

        // Act
        var active = pending.Activate(Now, expectedRevision: 1, currentRevision: 1);

        // Assert
        pending.CanPlay(pending.ExpiresAt).Should().BeFalse();
        active.CanPlay(pending.ExpiresAt).Should().BeTrue();
        active.CanPlay(active.MediaExpiresAt).Should().BeFalse();
    }

    [Test]
    public void Activate_RejectsStaleRevision_WithoutConsumingPreparation()
    {
        // Arrange
        var pending = new PreparationState(Now, Now.AddHours(2));

        // Act
        var activate = () => pending.Activate(Now, expectedRevision: 1, currentRevision: 2);

        // Assert
        activate.Should().Throw<PlaybackException>().Which.Code.Should().Be(PlaybackErrorCode.QueueChanged);
        pending.Active.Should().BeFalse();
    }
}
