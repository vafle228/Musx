using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using NUnit.Framework;
using Track = Musx.Api.Models.Responses.Track;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class WaveTasteTests : AccountFixture
{
    private readonly WaveRadio radio = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<Random>(new FixedRandom());
        services.AddSingleton<IYouTubeSearch>(radio);
    }

    [Test]
    public async Task StartWave_AlternatesAllDirections_WhenTracksArtistsAndCardsAreConfirmed()
    {
        await SaveAsync(new TasteSelection("examples", [new("artist", Seed(1)), new("track", Seed(2))],
            null, [new(Seed(3), "like")]));

        var queue = await PlayAsync(new PrepareRequest(new Target("wave")), 0);

        radio.Seeds.Should().BeEquivalentTo([Seed(1).TrackId, Seed(2).TrackId, Seed(3).TrackId]);
        var order = queue.Upcoming.Prepend(queue.Current!).Select(item => item.Track.TrackId[..8]);
        order.Should().Equal("seed0001", "seed0002", "seed0003", "seed0001", "seed0002", "seed0003");
    }

    [Test]
    public async Task StartWave_UsesTheModeForFirstSong_WhenTasteAlsoProvidesRadioDirections()
    {
        const string Favorite = "11aucq-07hU";
        await SaveAsync(new TasteSelection("examples", [new("track", Seed(1))], null, []));
        using var liked = await Client.PutAsync($"/collection/likes/{Favorite}", null);
        liked.EnsureSuccessStatusCode();
        using var changed = await Client.PatchAsJsonAsync("/settings?revision=0",
            new { recommendations = new { balance = "familiar" } });
        changed.EnsureSuccessStatusCode();

        var queue = await PlayAsync(new PrepareRequest(new Target("wave")), 1);

        queue.Current!.Track.TrackId.Should().Be(Favorite);
        radio.Seeds.Should().Contain(Seed(1).TrackId);
    }

    [Test]
    public async Task StartWave_SearchesByArtist_WhenTheRepresentativeSongIsDeclined()
    {
        var song = Seed(1) with { Artist = "Artist 1 - Topic" };
        var copy = Seed(2) with { Title = song.Title, Artist = "Artist 1" };
        await SaveAsync(new TasteSelection("examples", [new("artist", song)], null, [new(copy, "less_similar")]));

        var queue = await PlayAsync(new PrepareRequest(new Target("wave")), 0);

        radio.Seeds.Should().BeEmpty();
        radio.Queries.Should().Equal("Artist 1");
        queue.Current!.Track.TrackId.Should().Be("byartist001");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PlayEntry_SearchesByArtist_WhenTheNextDirectionHasADeclinedSong(bool preload)
    {
        await SaveAsync(new TasteSelection("examples",
            [new("track", Seed(1)), new("track", Seed(2)), new("track", Seed(3)), new("artist", Seed(4))],
            null, [new(Seed(4), "less_similar")]));
        var queue = await PlayAsync(new PrepareRequest(new Target("wave")), 0);
        var next = new Target("entry", EntryId: queue.Upcoming[0].EntryId);

        await PlayAsync(new PrepareRequest(next, Preload: preload), queue.Revision);

        radio.Seeds.Should().NotContain(Seed(4).TrackId);
        radio.Queries.Should().Equal(Seed(4).Artist);
    }

    [Test]
    public async Task PlayEntry_ReplacesTheArtistRadio_WhenItsSongIsDeclinedDuringPlayback()
    {
        var song = Seed(1);
        await SaveAsync(new TasteSelection("examples", [new("artist", song)], null, []));
        var queue = await PlayAsync(new PrepareRequest(new Target("wave")), 0);
        var next = new Target("entry", EntryId: queue.Upcoming[0].EntryId);

        await DeclineAsync(song.TrackId);
        var continued = await PlayAsync(new PrepareRequest(next, Preload: true), queue.Revision);

        radio.Seeds.Should().Equal(song.TrackId);
        radio.Queries.Should().Equal(song.Artist);
        continued.Upcoming[..^1].Should().BeEquivalentTo(queue.Upcoming[1..], options => options.WithStrictOrdering());
        continued.Upcoming[^1].Track.TrackId.Should().Be("byartist001");
    }

    [Test]
    public async Task Cards_RefreshesCachedRadioByArtist_WhenTheRepresentativeSongIsDeclined()
    {
        var song = Seed(1);
        await SaveAsync(new TasteSelection("examples", [new("artist", song)], null, []));
        using var first = await Client.PutAsJsonAsync("/taste", new { revision = 1, action = "cards" });
        first.EnsureSuccessStatusCode();
        using var back = await Client.PutAsJsonAsync("/taste", new { revision = 2, action = "examples" });
        back.EnsureSuccessStatusCode();
        using var declined = await Client.PutAsJsonAsync("/taste",
            new { revision = 3, action = "rate", kind = "track", trackId = song.TrackId, answer = "less_similar" });
        declined.EnsureSuccessStatusCode();

        using var cards = await Client.PutAsJsonAsync("/taste", new { revision = 4, action = "cards" });
        cards.EnsureSuccessStatusCode();
        var state = await cards.Content.ReadFromJsonAsync<TasteState>();

        radio.Seeds.Should().Equal(song.TrackId);
        radio.Queries.Should().Equal(song.Artist);
        state!.Draft!.Current!.TrackId.Should().Be("byartist001");
    }

    [Test]
    public async Task StartWave_IncreasesTheListenedDirection_WhenOneArtistHasRepeatedPlays()
    {
        await SaveAsync(new TasteSelection("examples", [new("artist", Seed(1)), new("track", Seed(2))],
            null, [new(Seed(3), "like")]), Seed(3));

        var queue = await PlayAsync(new PrepareRequest(new Target("wave")), 0);

        var order = queue.Upcoming.Prepend(queue.Current!).Select(item => item.Track.TrackId[..8]).ToArray();
        order.Count(id => id == "seed0003").Should().BeGreaterThan(2);
        order.Should().Contain("seed0001").And.Contain("seed0002");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task PlayEntry_VisitsOlderAnswersWithoutLoadingTheEntireSelection_WhenManyCardsAreConfirmed(bool preload)
    {
        var cards = Enumerable.Range(1, 105).Select(i => new TasteAnswer(Seed(i), "like")).ToArray();
        await SaveAsync(new TasteSelection("examples", [], null, cards));
        var started = await PlayAsync(new PrepareRequest(new Target("wave")), 0);
        radio.Seeds.Should().HaveCount(3);

        var next = new Target("entry", EntryId: started.Upcoming[0].EntryId);
        var continued = await PlayAsync(new PrepareRequest(next, Preload: preload), started.Revision);

        radio.Seeds.Should().BeEquivalentTo(cards.Take(4).Select(item => item.Track.TrackId));
        continued.Upcoming[^1].Track.TrackId.Should().StartWith("seed0004");
    }

    [Test]
    public async Task Preload_UsesAnotherRadio_WhenTheFirstUpcomingSongIsLikedAndDeclined()
    {
        await SaveAsync(new TasteSelection("examples", [], null, []));
        var queue = await PlayAsync(new PrepareRequest(new Target("list", ListId: "youtube")), 0);
        var first = queue.Upcoming[0];
        using var liked = await Client.PutAsync($"/collection/likes/{first.Track.TrackId}", null);
        liked.EnsureSuccessStatusCode();
        await DeclineAsync(first.Track.TrackId);
        var next = new Target("entry", EntryId: first.EntryId);

        var continued = await PlayAsync(new PrepareRequest(next, Preload: true), queue.Revision);

        continued.Current!.Track.TrackId.Should().Be(first.Track.TrackId);
        radio.Seeds.Should().NotContain(first.Track.TrackId).And.NotBeEmpty();
    }

    [Test]
    public async Task PlayEntry_DiscardsThePendingRadio_WhenItsSeedWasDeclinedAfterPreload()
    {
        await SaveAsync(new TasteSelection("examples", [], null, []));
        var queue = await PlayAsync(new PrepareRequest(new Target("list", ListId: "youtube")), 0);
        var first = queue.Upcoming[0];
        var next = new Target("entry", EntryId: first.EntryId);
        using var prepared = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(next, Preload: true));
        prepared.EnsureSuccessStatusCode();
        var ready = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        radio.Seeds.Should().Equal(first.Track.TrackId);

        await DeclineAsync(first.Track.TrackId);
        using var active = await ActivateAsync(ready, queue.Revision);
        active.EnsureSuccessStatusCode();
        var continued = (await active.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        continued.Upcoming[^1].Track.TrackId.Should().NotStartWith(first.Track.TrackId[..8]);
    }

    private async Task DeclineAsync(string trackId)
    {
        using var draft = await Client.PutAsJsonAsync("/taste",
            new { revision = 1, action = "rate", kind = "track", trackId, answer = "less_similar" });
        draft.EnsureSuccessStatusCode();
        using var saved = await Client.PutAsJsonAsync("/taste", new { revision = 2, action = "finish" });
        saved.EnsureSuccessStatusCode();
    }

    [Test]
    public async Task PlayEntry_KeepsTheQueueAndRefillsFromTheAddedDirection_WhenTasteChangesAfterPreload()
    {
        await SaveAsync(new TasteSelection("examples", [new("track", Seed(1))], null, []));
        var started = await PlayAsync(new PrepareRequest(new Target("wave")), 0);
        using var manual = await Client.PostAsJsonAsync($"/queue/entries?revision={started.Revision}",
            new EnqueueRequest(VideoId, "last"));
        manual.EnsureSuccessStatusCode();
        var before = (await manual.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        var next = new Target("entry", EntryId: before.Upcoming[0].EntryId);
        using var prepared = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(next, Preload: true));
        prepared.EnsureSuccessStatusCode();
        var ready = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        const string Added = "jPQ2TD7DK1w";

        using var draft = await Client.PutAsJsonAsync("/taste",
            new { revision = 1, action = "toggle", kind = "track", trackId = Added });
        draft.EnsureSuccessStatusCode();
        using var saved = await Client.PutAsJsonAsync("/taste", new { revision = 2, action = "finish" });
        saved.EnsureSuccessStatusCode();
        var after = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        using var active = await ActivateAsync(ready, before.Revision);
        active.EnsureSuccessStatusCode();
        var continued = (await active.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        after.Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        continued.Upcoming[..^1].Should().BeEquivalentTo(before.Upcoming[1..], options => options.WithStrictOrdering());
        continued.Upcoming[^1].Track.TrackId.Should().StartWith(Added[..8]);
    }

    private static Track Seed(int index)
    {
        var id = $"seed{index:0000}000";
        return new Track(id, $"Example {index}", $"Artist {index}", "yt_" + id, [new("yt_" + id, 180_000)], TrackKinds.Music);
    }

    private async Task SaveAsync(TasteSelection taste, Track? listened = null)
    {
        radio.Seeds.Clear();
        radio.Queries.Clear();
        var account = await RegisterAsync();
        await using var host = CreateApplication();
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.TastePreferences.Add(new TastePreference
        {
            UserId = account.Profile.UserId, Revision = 1, Status = "completed", Confirmed = JsonSerializer.Serialize(taste)
        });
        if (listened is not null)
        {
            for (var i = 0; i < 10; i++)
            {
                var row = new Listening
                {
                    UserId = account.Profile.UserId, PlayId = Guid.NewGuid(), TrackId = listened.TrackId,
                    SourceId = listened.DefaultSourceId, Artist = listened.Artist, Title = listened.Title,
                    StartedAt = Clock.Now.AddMinutes(-3 * (i + 1)), DurationMs = 180_000, Kind = TrackKinds.Music
                };
                row.TryUpdate(0, row.DurationMs, row.DurationMs);
                database.Listenings.Add(row);
            }
        }

        await database.SaveChangesAsync();
    }

    private async Task<PlaybackQueue> PlayAsync(PrepareRequest request, long revision)
    {
        using var prepared = await Client.PostAsJsonAsync("/preparations", request);
        prepared.EnsureSuccessStatusCode();
        var ready = await prepared.Content.ReadFromJsonAsync<Preparation>();
        using var activated = await ActivateAsync(ready!, revision);
        activated.EnsureSuccessStatusCode();

        return (await activated.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }
}
