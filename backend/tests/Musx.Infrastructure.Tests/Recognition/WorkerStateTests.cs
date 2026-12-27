using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Musx.Infrastructure.Persistence.Recognition;
using Musx.Infrastructure.Tests.Recognition.Fakes;
using Musx.Worker;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Recognition;

public sealed class WorkerStateTests
{
    [Test]
    public void Sample_PausesAndRecovers_AtConfiguredLoad()
    {
        var clock = new WorkerClock();
        var state = new WorkerState(clock, Options.Create(new RecognitionSettings { LoadLimit = 0.7 }));

        state.Pulse();
        state.Sample(0.75);
        var paused = state.Paused;
        var healthy = state.Healthy;
        clock.Now = clock.Now.AddSeconds(16);
        state.Sample(0.65);

        paused.Should().BeTrue();
        healthy.Should().BeTrue();
        state.Healthy.Should().BeFalse();
        state.Paused.Should().BeFalse();
    }

    [Test]
    public async Task Purge_DropsUndecodedAudio_OnCloseOrTimeout()
    {
        var clock = new WorkerClock();
        var inbox = new FragmentInbox(clock);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        using var a = new MemoryStream([1, 2]);
        using var b = new MemoryStream([3, 4]);
        var expires = clock.Now + RecognitionSettings.Lifetime;
        await inbox.AcceptAsync(first, "audio/mp4", 0, 2, a, expires, default);
        await inbox.AcceptAsync(second, "audio/mp4", 0, 2, b, expires, default);

        inbox.Purge([first]);
        var closed = inbox.Next(first);
        var open = inbox.Next(second);
        clock.Now += RecognitionSettings.Lifetime;
        inbox.Purge([]);

        closed.Should().BeNull();
        open.Should().NotBeNull();
        inbox.Revisions().Should().BeEmpty();
        inbox.TakeLosses().Should().Be(2);
    }

    [Test]
    public async Task AcceptAsync_PreservesOriginalDeadline_AfterWaitingInApi()
    {
        var clock = new WorkerClock();
        var inbox = new FragmentInbox(clock);
        var id = Guid.NewGuid();
        var expires = clock.Now + RecognitionSettings.Lifetime;
        using var source = new MemoryStream([1, 2]);
        clock.Now = expires.AddSeconds(-1);

        var accepted = await inbox.AcceptAsync(id, "audio/mp4", 0, 2, source, expires, default);
        var pending = inbox.Next(id);
        clock.Now = expires;
        var repeated = await inbox.AcceptAsync(id, "audio/mp4", 0, 2, source, expires, default);

        accepted.Should().BeTrue();
        pending!.ExpiresAt.Should().Be(expires);
        repeated.Should().BeFalse();
        inbox.Next(id).Should().BeNull();
    }

    [Test]
    public async Task AcceptAsync_ReturnsMemory_OnBrokenUpload()
    {
        var inbox = new FragmentInbox(TimeProvider.System);
        var id = Guid.NewGuid();
        using var source = new MemoryStream([1]);

        var expires = DateTimeOffset.UtcNow + RecognitionSettings.Lifetime;
        Func<Task> accept = () => inbox.AcceptAsync(id, "audio/mpeg", 0, 1024, source, expires, default);
        await accept.Should().ThrowAsync<EndOfStreamException>();
        inbox.Next(id).Should().BeNull();
    }
}
