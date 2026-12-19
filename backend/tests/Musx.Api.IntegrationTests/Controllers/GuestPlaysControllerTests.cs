using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Core.Playback;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class GuestPlaysControllerTests : PlaybackFixture
{
    [TestCase(new long[] { -1, 999 }, 180_000, true)]
    [TestCase(new long[] { 0, 1001 }, 180_000, true)]
    [TestCase(new long[] { 0, 500, 450, 600 }, 180_000, true)]
    [TestCase(new long[] { 0, 500, 600 }, 180_000, true)]
    [TestCase(new long[] { 600, 500 }, 180_000, true)]
    [TestCase(new long[] { 0, 1000 }, 0, true)]
    [TestCase(new long[] { 0, 1000 }, 180_000, false)]
    public async Task RecordGuestPlayback_RejectsInconsistentCoverage_WhenReportingPlayback(
        long[] ranges, int duration, bool ended)
    {
        var playing = await PrepareAndActivateAsync();
        var sample = new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 1000, 1000, playing.PreparationId,
            ended, PlayedRangesMs: ranges, MediaDurationMs: duration);

        using var response = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", sample);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [TestCase(false, true, WaveCategories.Favorite)]
    [TestCase(true, false, WaveCategories.New)]
    [TestCase(true, null, WaveCategories.Favorite)]
    public async Task RecordGuestPlayback_UsesLikesAtFirstSound_AndKeepsOlderClientsWorking(
        bool planned, bool? likedAtStart, string expected)
    {
        Search.Results = [new(VideoId, "Song", "Artist", TimeSpan.FromMinutes(3), TrackKinds.Music)];
        await using var host = CreateApplication();
        using var client = CreateClientWithSameSession(host);
        var guest = Guid.Parse(client.DefaultRequestHeaders.Authorization!.Parameter!);
        var owner = new PlaybackOwner(guest, Guest: true);
        var request = new PrepareRequest(new Target("wave", MoodId: "focus"), LikedTrackIds: planned ? [VideoId] : []);
        using var prepared = await client.PostAsJsonAsync("/preparations", request);
        prepared.EnsureSuccessStatusCode();
        var ready = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        using var active = await client.PutAsJsonAsync("/queue/current?revision=0", new Activation(ready.PreparationId));
        active.EnsureSuccessStatusCode();
        var sample = new PlaySample(0, VideoId, ready.SourceId, Clock.Now, 0, 0, ready.PreparationId,
            LikedTrackIds: likedAtStart is null ? null : likedAtStart.Value ? [VideoId] : []);
        var path = $"/queue/plays/{Guid.NewGuid()}";

        using var first = await client.PutAsJsonAsync(path, sample);
        first.EnsureSuccessStatusCode();
        using var next = await client.PutAsJsonAsync(path, sample with { Sample = 1, ListenedMs = 20000, LikedTrackIds = [] });

        next.EnsureSuccessStatusCode();
        var cache = host.Services.GetRequiredService<IMemoryCache>();
        cache.Get<Listening[]>((typeof(Listening), owner))!.Should().ContainSingle().Which.Category.Should().Be(expected);
    }

    [Test]
    public async Task RecordGuestPlayback_IsolatesGuests_EvenWhenBothActivatedTheSameTrack()
    {
        var first = await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var sample = new PlaySample(0, VideoId, first.SourceId, Clock.Now, 0, 0, first.PreparationId);
        using var saved = await Client.PutAsJsonAsync($"/queue/plays/{id}", sample);
        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);

        StartNewSession();
        var second = await PrepareAndActivateAsync();
        using var foreign = await Client.PutAsJsonAsync($"/queue/plays/{id}", sample);
        var own = sample with { PreparationId = second.PreparationId, ListenedMs = 5000 };
        using var accepted = await Client.PutAsJsonAsync($"/queue/plays/{id}", own);
        using var history = await Client.PutAsJsonAsync($"/history/{id}", own);

        await AssertProblemAsync(foreign, HttpStatusCode.NotFound, "not_found");
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(history, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Test]
    public async Task RecordGuestPlayback_RejectsInvalidLikes_BeforeRecording()
    {
        var playing = await PrepareAndActivateAsync();
        var path = $"/queue/plays/{Guid.NewGuid()}";
        var sample = new PlaySample(0, VideoId, playing.SourceId, Clock.Now, 0, 0, playing.PreparationId);

        using var badId = await Client.PutAsJsonAsync(path, sample with { LikedTrackIds = ["invalid"] });
        var oversized = sample with { LikedTrackIds = Enumerable.Repeat(VideoId, 1001).ToArray() };
        using var tooMany = await Client.PutAsJsonAsync(path, oversized);
        using var valid = await Client.PutAsJsonAsync(path, sample with { LikedTrackIds = [VideoId], ListenedMs = 1000 });

        await AssertProblemAsync(badId, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(tooMany, HttpStatusCode.BadRequest, "invalid");
        valid.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RecordGuestPlayback_RequiresOnlyOneRefresh_WhenPlaybackResumesAfterSilence(bool progressFirst)
    {
        var playing = await PrepareAndActivateAsync();
        var url = $"/queue/plays/{Guid.NewGuid()}";
        var sample = new PlaySample(1, VideoId, playing.SourceId, Clock.Now, 10000, 10000, playing.PreparationId);
        using var first = await Client.PutAsJsonAsync(url, sample);
        first.EnsureSuccessStatusCode();

        Clock.Now = Clock.Now.AddHours(2);
        using var retry = await Client.PutAsJsonAsync(url, sample);
        using var late = await Client.PutAsJsonAsync(url, sample with { Sample = 0, ListenedMs = 0 });
        using var seek = await Client.PutAsJsonAsync(url, sample with { Sample = 2, PositionMs = 80000 });
        using var conflict = await Client.PutAsJsonAsync(url, sample with { Sample = 2 });
        var silent = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        var next = sample with { Sample = 3, ListenedMs = 12000 };
        if (progressFirst)
        {
            using var resumed = await Client.PutAsJsonAsync(url, next);
            resumed.EnsureSuccessStatusCode();
        }

        using var refresh = await Client.PostAsJsonAsync($"/queue/refresh?revision={silent.Revision}", new RefreshWave());
        Clock.Now = Clock.Now.AddSeconds(1);
        using var progress = await Client.PutAsJsonAsync(url, next);
        var active = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;

        retry.EnsureSuccessStatusCode();
        late.EnsureSuccessStatusCode();
        seek.EnsureSuccessStatusCode();
        refresh.EnsureSuccessStatusCode();
        progress.EnsureSuccessStatusCode();
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "sample_conflict");
        silent.WaveRefreshDue.Should().BeTrue();
        active.Revision.Should().Be(silent.Revision + 1);
        active.WaveRefreshDue.Should().BeFalse();
    }
}
