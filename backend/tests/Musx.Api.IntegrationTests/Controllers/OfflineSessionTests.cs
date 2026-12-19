using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class OfflineSessionTests : AccountFixture
{
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task RecordPlayback_KeepsOneSession_WhenOfflineSoundBridgesThePause(bool late, bool resume)
    {
        var account = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        await PrepareDownloadAsync();
        var id = Guid.NewGuid();
        var online = new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 0, 0, playing.PreparationId);
        await SendAsync(id, online);
        Clock.Now = Clock.Now.AddMinutes(91);
        var offline = new PlaySample(0, VideoId, playing.SourceId, Clock.Now.AddMinutes(-1), 60_000, 60_000, Offline: true);

        if (!late)
            await SendAsync(Guid.NewGuid(), offline);
        Clock.Now = Clock.Now.AddMinutes(44);
        if (resume)
            await SendAsync(id, online with { Sample = 1, PositionMs = 1000, ListenedMs = 1000 });
        else
            await SendAsync(Guid.NewGuid(), online with { StartedAt = Clock.Now });
        if (late)
            await SendAsync(Guid.NewGuid(), offline);

        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        queue!.WaveRefreshDue.Should().BeFalse();
        (await LastBreakAsync(account)).Should().BeNull();
    }

    [Test]
    public async Task RecordPlayback_MovesBreakWithinOnePlay_WhenLateDownloadLeavesTwoHoursOfSilence()
    {
        var account = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        await PrepareDownloadAsync();
        var id = Guid.NewGuid();
        var online = new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 0, 0, playing.PreparationId);
        await SendAsync(id, online);
        Clock.Now = Clock.Now.AddHours(3);
        await SendAsync(id, online with { Sample = 1, PositionMs = 1000, ListenedMs = 1000 });
        var offline = new PlaySample(0, VideoId, playing.SourceId, online.StartedAt.AddMinutes(30), 60_000, 60_000, Offline: true);

        await SendAsync(Guid.NewGuid(), offline);

        (await LastBreakAsync(account)).Should().BeCloseTo(offline.StartedAt.AddMinutes(121), TimeSpan.FromMicroseconds(1));
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.WaveRefreshDue.Should().BeTrue();
    }

    [Test]
    public async Task RecordPlayback_KeepsOneSession_WhenAnOfflineMixSpansTheTimeout()
    {
        var account = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        Cdn.LongMix = true;
        await PrepareDownloadAsync();
        await SendAsync(Guid.NewGuid(), new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 0, 0, playing.PreparationId));
        var start = Clock.Now.AddMinutes(90);
        Clock.Now = start.AddHours(1);

        await SendAsync(Guid.NewGuid(), new PlaySample(0, VideoId, playing.SourceId, start, 3_600_000, 3_600_000, Offline: true));

        (await LastBreakAsync(account)).Should().BeNull();
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.WaveRefreshDue.Should().BeFalse();
    }

    [Test]
    public async Task RecordPlayback_RemovesBreak_WhenLateProgressExtendsAnOfflineMix()
    {
        var account = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        Cdn.LongMix = true;
        await PrepareDownloadAsync();
        var id = Guid.NewGuid();
        var offline = new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 0, 0, Offline: true);
        await SendAsync(id, offline);
        Clock.Now = Clock.Now.AddMinutes(150);
        await SendAsync(Guid.NewGuid(), new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 0, 0, playing.PreparationId));
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.WaveRefreshDue.Should().BeTrue();

        await SendAsync(id, offline with { Sample = 1, PositionMs = 3_600_000, ListenedMs = 3_600_000 });

        (await LastBreakAsync(account)).Should().BeNull();
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.WaveRefreshDue.Should().BeFalse();
    }

    private async Task SendAsync(Guid id, PlaySample report)
    {
        using var response = await Client.PutAsJsonAsync($"/history/{id}", report);
        response.EnsureSuccessStatusCode();
    }

    private async Task<DateTimeOffset?> LastBreakAsync(Session account)
    {
        await using var host = CreateApplication();
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await database.Listenings.Where(row => row.UserId == account.Profile.UserId)
            .MaxAsync(row => row.SessionStartedAt);
    }
}
