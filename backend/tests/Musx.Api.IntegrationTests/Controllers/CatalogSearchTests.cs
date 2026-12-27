using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Responses;
using Musx.Core.Catalog;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class CatalogSearchTests : PlaybackFixture
{
    private const string AudioId = "yt_audio_01";
    private const string OtherId = "yt_other_01";
    private const string YandexId = "ym:42";
    private const string Alternatives = "/search/alternatives?trackId=";
    private static readonly Track Audio = new(AudioId, "Signal Bend", "Mira", "yt_" + AudioId,
        [new Source("yt_" + AudioId, 258_000, Channel: "Mira - Topic", Official: true)], "music");
    private static readonly Track Video = new(VideoId, "Signal Bend", "Mira", "yt_" + VideoId,
        [new Source("yt_" + VideoId, 286_000, Kind: "video", IntroMs: 28_000, Channel: "Mira")], "music");
    private static readonly Track Yandex = new(YandexId, "Signal Bend", "Mira", "ym_42",
        [new Source("ym_42", 258_000, "yandex")], "music");

    [Test]
    public async Task Search_UsesExactFormerTitleBeforeLimit_WhenProviderOnlyReturnsPartialMatches()
    {
        Catalog.Hits = [new(Audio with { CoverUrl = "https://example.org/new" }, true)];
        Search.Results = [new(VideoId, "Old name (Live)", "Mira", TimeSpan.FromMinutes(3), "music")];

        var page = await SearchAsync(new { query = "Old name", limit = 1 });

        var result = page.Items.Should().ContainSingle().Which;
        result.Title.Should().Be("Signal Bend");
        result.CoverUrl.Should().Be("https://example.org/new");
        Catalog.Observed.Should().ContainSingle().Which.TrackId.Should().Be(VideoId);
    }

    [Test]
    public async Task Search_KeepsTheKnownArtist_WhenLiveSearchOnlyReportsTheChannel()
    {
        Catalog.Hits = [new(Audio, true)];
        Search.Results = [new(AudioId, "New title", "Mira - Topic", TimeSpan.FromSeconds(258), "music")];

        var page = await SearchAsync(new { query = "Mira" });

        var track = page.Items.Should().ContainSingle().Which;
        track.Title.Should().Be("New title");
        track.Artist.Should().Be("Mira");
        track.Sources.Single().Channel.Should().Be("Mira - Topic");
    }

    [Test]
    public async Task Search_KeepsNewMetadataOnce_WhenLiveAndCatalogResultsOverlap()
    {
        Catalog.Hits = [new(Video, true)];
        Search.Results = [new(VideoId, "Renamed", "Mira", TimeSpan.FromSeconds(286), "music")];

        var page = await SearchAsync(new { query = "Signal Bend" });

        var result = page.Items.Should().ContainSingle().Which;
        result.Title.Should().Be("Renamed");
        result.Sources.Single().IntroMs.Should().Be(28_000);
        result.Sources.Single().Kind.Should().Be("video");
    }

    [TestCase(null)]
    [TestCase("youtube")]
    public async Task Search_ReturnsEveryMatchingVariant_WhenOnlyOneRowFits(string? provider)
    {
        Catalog.Snapshot = CatalogSnapshot.Create([(VideoId, AudioId, true), (VideoId, YandexId, true)]);
        Catalog.Hits = [];
        Catalog.Publications = [Video, Audio, Yandex];
        Search.Results = [new(VideoId, "Signal Bend", "Mira", TimeSpan.FromSeconds(286), "music")];

        var page = await SearchAsync(new { query = "Signal Bend", provider, limit = 1, preferredProvider = "yandex" });

        page.Items.Should().ContainSingle().Which.TrackId.Should().Be(AudioId);
        page.Confirmed.Should().Equal(AudioId);
        var variants = page.Variants![AudioId];
        variants.First().TrackId.Should().Be(VideoId);
        variants.First().Sources.Single().IntroMs.Should().Be(28_000);
        if (provider is null)
        {
            variants.Should().HaveCount(2);
            variants.Last().TrackId.Should().Be(YandexId);
            variants.Last().Sources.Single().Available.Should().BeFalse();
            page.Alternatives![AudioId].TrackId.Should().Be(YandexId);
        }
        else
        {
            variants.Should().ContainSingle();
            page.Alternatives.Should().BeNull();
        }
    }

    [Test]
    public async Task Search_MovesDisconnectedTracksLast_WhenOnlyCatalogKnowsTheExactTitle()
    {
        Catalog.Hits = [new(Yandex, true)];
        Search.Results = [new(VideoId, "Signal Bend (Live)", "Mira", TimeSpan.FromMinutes(3), "music")];

        var page = await SearchAsync(new { query = "Signal Bend" });

        page.Items.Select(track => track.TrackId).Should().Equal(VideoId, YandexId);
        page.Items[1].Sources.Single().Available.Should().BeFalse();
        page.YandexConnected.Should().BeFalse();
        page.Partial.Should().BeFalse();
    }

    [Test]
    public async Task Search_UsesOnlyPublicationIdsUntilRecovery_WhenSnapshotReadFails()
    {
        Catalog.Hits = [new(Audio, true), new(Yandex, true)];
        Search.Results = [new(AudioId, Audio.Title, Audio.Artist, TimeSpan.FromSeconds(258), "music")];
        Catalog.Snapshot = CatalogSnapshot.Unavailable;

        var unavailable = await SearchAsync(new { query = Audio.Title });
        Catalog.Snapshot = CatalogSnapshot.Empty;
        var restored = await SearchAsync(new { query = Audio.Title });
        Catalog.Snapshot = CatalogSnapshot.Create([(AudioId, YandexId, false)]);
        var prohibited = await SearchAsync(new { query = Audio.Title });

        unavailable.Items.Select(track => track.TrackId).Should().Equal(AudioId, YandexId);
        unavailable.Variants.Should().BeNull();
        restored.Items.Should().ContainSingle();
        restored.Variants![AudioId].Single().TrackId.Should().Be(YandexId);
        prohibited.Items.Select(track => track.TrackId).Should().Equal(AudioId, YandexId);
    }

    [Test]
    public async Task Search_HidesClosedTracks_WhenTextLookupTimesOutButRulesAreAvailable()
    {
        Catalog.Hits = null;
        Catalog.Snapshot = CatalogSnapshot.Create([], hidden: [VideoId]);
        Search.Results = [new(VideoId, "Signal Bend", "Mira", TimeSpan.FromSeconds(286), "music")];

        var page = await SearchAsync(new { query = "Signal Bend" });

        page.Items.Should().BeEmpty();
    }

    [Test]
    public async Task Search_HidesClosedTracks_WhenStaleResultsContainTheirIds()
    {
        Catalog.Snapshot = CatalogSnapshot.Create([(AudioId, VideoId, true)], hidden: [VideoId]);
        Catalog.Hits = [new(Audio, true), new(Video, true)];
        Catalog.Publications = [Video, Audio];
        Search.Results = [new(VideoId, "Signal Bend", "Mira", TimeSpan.FromSeconds(286), "music")];

        var page = await SearchAsync(new { query = "Signal Bend" });

        page.Items.Should().ContainSingle().Which.TrackId.Should().Be(AudioId);
        page.Variants.Should().BeNull();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Search_LeavesSimilarCardsSeparate_WhenCatalogBlocksTheirMatch(bool suspended)
    {
        Catalog.Snapshot = suspended
            ? CatalogSnapshot.Create([(AudioId, YandexId, true)], suspended: [AudioId])
            : CatalogSnapshot.Create([(AudioId, YandexId, false)]);
        Catalog.Hits = [new(Audio, true), new(Yandex, true)];

        var page = await SearchAsync(new { query = "Signal Bend" });

        page.Items.Select(item => item.TrackId).Should().Equal(AudioId, YandexId);
        page.Alternatives.Should().BeNull();
        page.Variants.Should().BeNull();
        page.Confirmed.Should().BeNull();
    }

    [Test]
    public async Task Search_DropsStaleGroupImmediately_WhenLiveDurationChangesSubstantially()
    {
        Catalog.Snapshot = CatalogSnapshot.Create([(VideoId, AudioId, true)]);
        Catalog.Publications = [Audio, Video];
        Catalog.Hits = [new(Audio, true)];
        Search.Results = [new(VideoId, "Signal Bend", "Mira", TimeSpan.FromMinutes(10), "music")];

        var page = await SearchAsync(new { query = "Signal Bend" });

        page.Items.Should().HaveCount(2);
        page.Confirmed.Should().BeNull();
        page.Variants.Should().BeNull();
    }

    [Test]
    public async Task Search_ObservesOnlyPublicMusic_WhenResultsIncludeUncertainAndPrivateVideos()
    {
        Catalog.Hits = [];
        Search.Results =
        [
            new(VideoId, "Signal Bend", "Mira", TimeSpan.FromMinutes(3), "music"),
            new(OtherId, "Long mix", "DJ", TimeSpan.FromHours(2), "mix"),
            new(AudioId, "Discussion", "Mira", TimeSpan.FromMinutes(1), "uncertain"),
            new("privateid01", "Private", "Mira", TimeSpan.FromMinutes(3), "music", Public: false)
        ];

        var page = await SearchAsync(new { query = "Mira" });

        Catalog.Observed.Select(track => track.TrackId).Should().Equal(VideoId, OtherId);
        page.Items.Should().NotContain(track => track.TrackId == "privateid01");
    }

    [Test]
    public async Task Search_DistinguishesIncompleteResults_WhenOnlyCatalogResponds()
    {
        Catalog.Hits = [new(Audio, true)];
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable);

        var page = await SearchAsync(new { query = "Signal Bend" });

        page.Items.Should().ContainSingle().Which.TrackId.Should().Be(AudioId);
        page.Partial.Should().BeTrue();
    }

    [Test]
    public async Task GetAlternatives_RechecksActiveDecisions_WithoutOfferingClosedOrDisconnectedTracks()
    {
        Catalog.Snapshot = CatalogSnapshot.Create([(VideoId, AudioId, true), (VideoId, YandexId, true),
            (AudioId, OtherId, true)], hidden: [OtherId]);
        Catalog.Publications = [Video, Audio, Yandex, Video with { TrackId = OtherId }];

        var choices = await Client.GetFromJsonAsync<Track[]>(Alternatives + VideoId);
        Catalog.Snapshot = Catalog.Snapshot.WithSuspended([VideoId]);
        var suspended = await Client.GetFromJsonAsync<Track[]>(Alternatives + VideoId);

        choices.Should().ContainSingle().Which.TrackId.Should().Be(AudioId);
        suspended.Should().BeEmpty();
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task GetAlternatives_RejectsInvalidId_BeforeLookingUpThePublication()
    {
        using var response = await Client.GetAsync(Alternatives + "bad");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    private async Task<SearchPage> SearchAsync(object request)
    {
        using var response = await Client.PostAsJsonAsync("/search", request);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<SearchPage>())!;
    }
}
