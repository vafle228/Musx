using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Catalog;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class CatalogWaveTests : PlaybackFixture
{
    private const string CopyId = "copyAudio01";
    private const string CopySource = "yt_" + CopyId;
    private const string OtherId = "otherSong01";

    [SetUp]
    public void SetRadio()
    {
        Search.Results =
        [
            new(VideoId, "Clip", "Artist", TimeSpan.FromSeconds(208), TrackKinds.Music),
            new(OtherId, "Next", "Other", TimeSpan.FromSeconds(194), TrackKinds.Music)
        ];
        Catalog.Snapshot = CatalogSnapshot.Create([(VideoId, CopyId, true)]);
        Catalog.Publications = [Copy(false)];
    }

    [Test]
    public async Task StartWave_TriesConfirmedCopyBeforeNextSong_WhenFirstPublicationFails()
    {
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);

        var prepared = await PrepareTrackAsync(new PrepareRequest(new Target("wave", MoodId: "focus")));
        using var response = await ActivateAsync(prepared, 0);
        var after = (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        Resolver.RequestCount.Should().Be(2);
        prepared.Track.TrackId.Should().Be(CopyId);
        after.Current!.Track.TrackId.Should().Be(CopyId);
        after.Current.SourceId.Should().Be(CopySource);
        after.Upcoming.Should().Contain(item => item.Track.TrackId == OtherId);
        after.Upcoming.Should().NotContain(item => item.Track.TrackId == VideoId || item.Track.TrackId == CopyId);
    }

    [Test]
    public async Task StartWave_PreservesVideoDetails_WhenAudioIdentifiesTheArtistBehindTheChannel()
    {
        const string Channel = "Concert Channel";
        var source = new Source(CopySource, 286_000, Kind: "video", IntroMs: 28_000, Channel: Channel, Official: true);
        Catalog.Publications = [new(CopyId, "Clip", Channel, CopySource, [source], TrackKinds.Music)];
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);
        Resolver.Channel = Channel;
        Resolver.Durations[CopyId] = TimeSpan.FromSeconds(286);

        var prepared = await PrepareTrackAsync(new PrepareRequest(new Target("wave", MoodId: "focus")));
        using var response = await ActivateAsync(prepared, 0);
        response.EnsureSuccessStatusCode();
        var after = (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        prepared.Track.TrackId.Should().Be(CopyId);
        prepared.Track.Artist.Should().Be("Artist");
        prepared.Track.Sources.Should().ContainSingle().Which.Should().Be(source);
        after.Current!.Track.Sources.Should().ContainSingle().Which.Should().Be(source);
    }

    [TestCase("unconfirmed")]
    [TestCase("different")]
    [TestCase("hidden")]
    public async Task StartWave_DoesNotSubstituteCopy_WhenNotConfirmedAndAvailable(string condition)
    {
        Catalog.Snapshot = condition switch
        {
            "unconfirmed" => CatalogSnapshot.Empty,
            "different" => CatalogSnapshot.Create([(VideoId, CopyId, false)]),
            _ => CatalogSnapshot.Create([(VideoId, CopyId, true)], hidden: [CopyId])
        };
        Catalog.Publications = [Copy(true)];

        var prepared = await PrepareTrackAsync(new PrepareRequest(new Target("wave", MoodId: "focus")));

        prepared.Track.TrackId.Should().Be(VideoId);
        Resolver.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task StartWave_IgnoresReplacement_WhenTheResolvedDurationChangedBeforeBackgroundSave()
    {
        Catalog.Publications = [Copy(true)];
        Resolver.Durations[CopyId] = TimeSpan.FromMinutes(10);

        var prepared = await PrepareTrackAsync(new PrepareRequest(new Target("wave", MoodId: "focus")));

        prepared.Track.TrackId.Should().Be(VideoId);
        Catalog.Played.Should().Contain(item => item.TrackId == CopyId && item.Sources[0].DurationMs == 600_000);
    }

    [Test]
    public async Task Prepare_KeepsManualSelection_WhenConfirmedAlternativeIsAvailable()
    {
        Catalog.Publications = [Copy(true)];
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);
        var request = new PrepareRequest(new Target("track", VideoId), "yt_" + VideoId);

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        response.IsSuccessStatusCode.Should().BeFalse();
        Resolver.RequestCount.Should().Be(1);
        Resolver.VideoId.Should().Be(VideoId);
    }

    [TestCase("suspended")]
    [TestCase("hidden")]
    [TestCase("manual")]
    [TestCase("unavailable")]
    [TestCase("active")]
    public async Task Activate_RechecksPreparedReplacement_BeforeChangingTheCurrentEntry(string state)
    {
        var start = await PrepareTrackAsync(new PrepareRequest(new Target("wave", MoodId: "focus")));
        using var started = await ActivateAsync(start, 0);
        var before = (await started.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        var next = before.Upcoming[0];
        Catalog.Snapshot = CatalogSnapshot.Create([(next.Track.TrackId, CopyId, true)]);
        Catalog.Publications = [Copy(true)];
        var request = new PrepareRequest(new Target("entry", EntryId: next.EntryId), Preload: true);
        var prepared = await PrepareTrackAsync(request);
        prepared.Track.TrackId.Should().Be(CopyId);
        Catalog.Snapshot = state switch
        {
            "hidden" => CatalogSnapshot.Create([(next.Track.TrackId, CopyId, true)], hidden: [CopyId]),
            "suspended" => CatalogSnapshot.Create([(next.Track.TrackId, CopyId, true)], suspended: [CopyId]),
            "unavailable" => CatalogSnapshot.Empty,
            _ => Catalog.Snapshot
        };

        var activation = new Activation(prepared.PreparationId, AdvanceCount: state == "manual" ? null : 1);
        using var response = await Client.PutAsJsonAsync($"/queue/current?revision={before.Revision}", activation);
        var after = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;

        if (state == "active")
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            after.Current!.Track.TrackId.Should().Be(CopyId);
            after.Current.SourceId.Should().Be(CopySource);
            after.Upcoming.Should().NotContain(item => item.EntryId == next.EntryId);
            return;
        }

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "queue_changed");
        after.Revision.Should().Be(before.Revision);
        after.Current.Should().BeEquivalentTo(before.Current);
        after.Upcoming.Should().BeEquivalentTo(before.Upcoming, options => options.WithStrictOrdering());
    }

    private static Track Copy(bool official) =>
        new(CopyId, "Audio", "Artist", CopySource, [new Source(CopySource, 180_000, Official: official)], TrackKinds.Music);

    private async Task<Preparation> PrepareTrackAsync(PrepareRequest request)
    {
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }
}
