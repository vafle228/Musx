using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Models;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class WaveRepeatTests : PlaybackFixture
{
    private const string Original = "YTtrack0001";
    private const string Copy = "YTtrack0002";

    [SetUp]
    public void SetRadio()
    {
        Search.Results = Enumerable.Range(0, 24).Select(i => new YouTubeSearchResult(
            $"freshId{i:0000}", $"Track {i}", $"Band {i}", TimeSpan.FromMinutes(3), TrackKinds.Music)).ToArray();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangeMode_ProtectsLikedCopy_WhenResolvedAudioHasDifferentMetadata(bool originalInRadio)
    {
        Search.Results =
        [
            new(Original, "Sun", "Mira", TimeSpan.FromMinutes(3), TrackKinds.Music),
            new(Copy, "Sun", "Mira", TimeSpan.FromMinutes(3), TrackKinds.Music),
            .. Search.Results
        ];
        using var search = await Client.PostAsJsonAsync("/search", new { query = "Mira" });
        search.EnsureSuccessStatusCode();
        if (!originalInRadio)
            Search.Results = Search.Results.Skip(1).ToArray();

        var queue = await PlayAsync(new Target("wave", Original), 0);
        await ReportAsync(queue, 61_000);

        var after = await ChangeModeAsync(queue, Copy);

        queue.Current!.Track.Title.Should().NotBe("Sun");
        after.Upcoming.Should().HaveCount(5).And.NotContain(item => item.Track.TrackId == Copy);
    }

    [TestCase(0)]
    [TestCase(60)]
    [TestCase(-7200)]
    public async Task ChangeMode_RestartsGapForManualPlay_WhenClientClockIsOffset(int clockOffsetSeconds)
    {
        var queue = await PlayOthersAsync(50);
        queue = await PlayAsync(new Target("track", VideoId), queue.Revision);
        Clock.Now = Clock.Now.AddSeconds(20);
        var sample = Sample(queue, 20_000) with { StartedAt = Clock.Now.AddSeconds(clockOffsetSeconds - 20) };
        using var saved = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", sample);
        saved.EnsureSuccessStatusCode();
        queue = await PlayAsync(new Target("track", "anotherId01"), queue.Revision);

        var after = await ChangeModeAsync(queue, VideoId);

        after.Upcoming.Should().HaveCount(5).And.NotContain(item => item.Track.TrackId == VideoId);
    }

    [TestCase(0)]
    [TestCase(3000)]
    public async Task ChangeMode_DoesNotCountSkippedSong_WhenOldAudioContinuesDuringBuffering(int extraMs)
    {
        var queue = await PlayOthersAsync(49);
        queue = await PlayAsync(new Target("track", "aboutSkip01"), queue.Revision);
        Clock.Now = Clock.Now.AddSeconds(29);
        var path = $"/queue/plays/{Guid.NewGuid()}";
        var initial = Sample(queue, 29_000);
        using var saved = await Client.PutAsJsonAsync(path, initial);
        saved.EnsureSuccessStatusCode();

        var target = new Target("entry", EntryId: queue.Upcoming[0].EntryId);
        var next = await PlayAsync(target, queue.Revision, queue.Current!.EntryId);
        Clock.Now = Clock.Now.AddMilliseconds(extraMs);
        var late = initial with { Sample = 1, PositionMs = 29_000 + extraMs, ListenedMs = 29_000 + extraMs };
        using var updated = await Client.PutAsJsonAsync(path, late);
        updated.EnsureSuccessStatusCode();
        var after = await ChangeModeAsync(next, VideoId);

        after.Upcoming.Should().HaveCount(5).And.NotContain(item => item.Track.TrackId == VideoId);
    }

    [TestCase(29)]
    [TestCase(30)]
    [TestCase(51)]
    public async Task ChangeMode_ProtectsTrackBeforeAndAfterDelayedReport_WhenManyPositionsChanged(int delay)
    {
        Resolver.Titles[VideoId] = "First";
        var queue = await PlayAsync(new Target("wave", VideoId), 0);
        Clock.Now = Clock.Now.AddSeconds(40);
        var late = Sample(queue, 40_000);
        for (var i = 0; i < delay; i++)
        {
            var id = $"movedId{i:0000}";
            Resolver.Titles[id] = id;
            queue = await PlayAsync(new Target("track", id), queue.Revision);
            await ReportAsync(queue, 2500);
        }

        var pending = await ChangeModeAsync(queue, VideoId);
        using var response = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", late);
        response.EnsureSuccessStatusCode();
        var after = await ChangeModeAsync(pending, VideoId, WaveModes.Balanced);

        pending.Upcoming.Should().HaveCount(5).And.NotContain(item => item.Track.TrackId == VideoId);
        after.Upcoming.Should().HaveCount(5).And.NotContain(item => item.Track.TrackId == VideoId);
    }

    [TestCase(28, 0, HttpStatusCode.NoContent)]
    [TestCase(29, 0, HttpStatusCode.NoContent)]
    [TestCase(31, 5, HttpStatusCode.NoContent)]
    [TestCase(31, 25, HttpStatusCode.NotFound)]
    public async Task RecordGuestPlayback_RespectsReportLifetime_AfterResumingSameEntry(
        int changes, int hours, HttpStatusCode expected)
    {
        var first = await PlayAsync(new Target("wave", VideoId), 0);
        var delayed = Sample(first, 0);
        Clock.Now = Clock.Now.AddMinutes(1);
        var queue = await PlayAsync(new Target("current"), first.Revision);
        queue.Current!.EntryId.Should().Be(first.Current!.EntryId);
        queue.CurrentPreparationId.Should().NotBe(first.CurrentPreparationId);
        await ReportAsync(queue, 5000);
        Clock.Now = Clock.Now.AddHours(hours);

        await AdvanceWithoutReportsAsync(queue, changes);

        using var late = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", delayed);

        late.StatusCode.Should().Be(expected);
    }

    [Test]
    public async Task RecordGuestPlayback_AcceptsRepeatOnActiveTicket_AfterThirtyChanges()
    {
        var first = await PlayAsync(new Target("wave", VideoId), 0);
        await ReportAsync(first, 180_000);
        var repeat = Sample(first, 0);
        await AdvanceWithoutReportsAsync(first, 30);

        using var late = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", repeat);

        late.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task AdvanceWithoutReportsAsync(PlaybackQueue queue, int count)
    {
        for (var i = 0; i < count; i++)
            queue = await PlayAsync(new Target("track", $"otherId{i:0000}"), queue.Revision);
    }

    private async Task<PlaybackQueue> PlayOthersAsync(int count)
    {
        Resolver.Titles[VideoId] = "First";
        var queue = await PlayAsync(new Target("wave", VideoId), 0);
        await ReportAsync(queue, 60_000);
        for (var i = 0; i < count; i++)
        {
            var id = $"otherId{i:0000}";
            Resolver.Titles[id] = id;
            queue = await PlayAsync(new Target("track", id), queue.Revision);
            await ReportAsync(queue, 60_000);
        }

        return queue;
    }

    private async Task<PlaybackQueue> PlayAsync(Target target, long revision, string? skippedEntryId = null)
    {
        var request = new PrepareRequest(target, SkippedEntryId: skippedEntryId,
            AdvanceCount: skippedEntryId is null ? null : 1);
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();
        var ready = (await response.Content.ReadFromJsonAsync<Preparation>())!;
        using var active = await ActivateAsync(ready, revision);
        active.EnsureSuccessStatusCode();

        return (await active.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }

    private PlaySample Sample(PlaybackQueue queue, int ms) => new(0, queue.Current!.Track.TrackId,
        queue.Current.SourceId, Clock.Now.AddMilliseconds(-ms), ms, ms, queue.CurrentPreparationId);

    private async Task ReportAsync(PlaybackQueue queue, int ms)
    {
        Clock.Now = Clock.Now.AddMilliseconds(ms);
        using var response = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", Sample(queue, ms));
        response.EnsureSuccessStatusCode();
    }

    private async Task<PlaybackQueue> ChangeModeAsync(PlaybackQueue queue, string like, string mode = WaveModes.Familiar)
    {
        var request = new SettingsPatch(new RecommendationSettings(mode), [like]);
        using var response = await Client.PatchAsJsonAsync($"/settings?revision={queue.Revision}", request);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<WaveSettings>())!.Queue;
    }
}
