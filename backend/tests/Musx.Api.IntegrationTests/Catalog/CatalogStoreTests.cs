using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Providers.Models;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Catalog;

public sealed class CatalogStoreTests
{
    private readonly string connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES") ?? "";
    private AppDbContext database = null!;
    private CatalogStore store = null!;
    private DecisionImporter importer = null!;
    private DateTimeOffset now;
    private string a = null!;
    private string b = null!;
    private string c = null!;

    [OneTimeSetUp]
    public async Task MigrateAsync()
    {
        if (string.IsNullOrEmpty(connection))
            Assert.Ignore("Для проверки каталога нужна тестовая база MUSX_TEST_POSTGRES.");

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    [SetUp]
    public void Start()
    {
        database = CreateContext();
        store = new CatalogStore(database);
        importer = new DecisionImporter(database, store);
        now = DateTimeOffset.UtcNow;
        a = Id();
        b = Id();
        c = Id();
    }

    [TearDown]
    public async Task StopAsync() => await database.DisposeAsync();

    [Test]
    public async Task ImportAsync_OnlyGroupsCopiesOfSameRemaster_WhenRecordingsShareWorkAndSources()
    {
        var copy = Id();
        var mashup = Id();
        await store.ObserveAsync(new[] { a, b, c, copy, mashup }.Select(id =>
            new Observation(Card(id) with { Title = "Sun" }, now, true)), default);
        await ImportAsync(Pair(a, b, "different"), Pair(a, c, "different"), Pair(b, c, "different"), Pair(b, copy));
        await database.Database.ExecuteSqlAsync($"""
            WITH work AS (INSERT INTO catalog.works(title) VALUES ('Sun') RETURNING id)
            INSERT INTO catalog.recording_works (recording_id, work_id)
            SELECT r.id, work.id FROM catalog.recordings r, work WHERE r.origin IN ({a}, {b}, {c});

            INSERT INTO catalog.originals (recording_id, original_id)
            SELECT mix.id, r.id FROM catalog.recordings mix, catalog.recordings r
            WHERE mix.origin = {mashup} AND r.origin IN ({a}, {b});
            """);

        var snapshot = await store.SnapshotAsync(default);
        var distinct = await database.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT recording_id)::int AS "Value" FROM catalog.publications
            WHERE track_id IN ({a}, {b}, {c}, {copy}, {mashup})
            """).SingleAsync();

        distinct.Should().Be(4);
        snapshot.Same(a, b).Should().BeFalse();
        snapshot.Same(b, c).Should().BeFalse();
        snapshot.Same(b, copy).Should().BeTrue();
        snapshot.Members(mashup).Should().Equal(mashup);
    }

    [Test]
    public async Task ObserveAsync_KeepsOrderedPerformersAndSeparateEditions_WhenTrackIsRepeated()
    {
        var track = "ym:" + Random.Shared.Next(100000, int.MaxValue);
        var artistId = Random.Shared.Next().ToString();
        var albumId = Random.Shared.Next().ToString();
        var expandedId = Random.Shared.Next().ToString();
        var details = new PublicationDetails("Live", [new Performer(artistId, "Группа"), new Performer(null, "Гость")],
        [
            new ReleasePosition(albumId, "Концерт", "live", null, new DateOnly(2020, 1, 1), 1, 3),
            new ReleasePosition(expandedId, "Концерт Deluxe", "live", null, null, 1, 3),
            new ReleasePosition(expandedId, "Концерт Deluxe", "live", null, null, 2, 1)
        ]);
        var item = new Observation(Card(track), now, true, details);

        await store.ObserveAsync([item], default);
        await store.ObserveAsync([item with { ObservedAt = now.AddSeconds(1) }], default);

        var names = await database.Database.SqlQuery<string>($"""
            SELECT a.name FROM catalog.artists a JOIN catalog.credits c ON c.artist_id = a.id
            JOIN catalog.recordings r ON r.id = c.recording_id WHERE r.origin = {track} ORDER BY c.position
            """).ToArrayAsync();
        var positions = await database.Database.SqlQuery<string>($"""
            SELECT r.title FROM catalog.releases r JOIN catalog.positions t ON t.release_id = r.id
            WHERE t.track_id = {track} ORDER BY r.title, t.disc
            """).ToArrayAsync();
        names.Should().Equal("Группа", "Гость");
        positions.Should().Equal("Концерт", "Концерт Deluxe", "Концерт Deluxe");
    }

    [Test]
    public async Task ObserveAsync_RemovesObsoleteMainPerformer_WhenTheLineupShrinks()
    {
        var track = "ym:" + Random.Shared.Next(100000, int.MaxValue);
        var first = new Performer(null, Id());
        var second = new Performer(null, Id());
        var details = new PublicationDetails(null, [first, second], []);
        var original = Card(track) with { Artist = $"{first.Name}, {second.Name}", Channel = null };
        await store.ObserveAsync([new Observation(original, now, true, details)], default);

        await store.ObserveAsync([new Observation(original with { Artist = first.Name }, now.AddSeconds(1), true,
            details with { Artists = [first] })], default);

        (await store.SearchAsync(second.Name, 1, null, default)).Should().BeEmpty();
        (await store.SearchAsync(first.Name, 1, null, default)).Should().ContainSingle().Which.TrackId.Should().Be(track);
    }

    [Test]
    public async Task ObserveAsync_PreservesConfirmedPerformers_WhenNewCardOmitsTheLineup()
    {
        var track = "ym:" + Random.Shared.Next(100000, int.MaxValue);
        var performer = new Performer(null, Id());
        var details = new PublicationDetails(null, [performer], []);
        var original = new Observation(Card(track), now, true, details);
        await store.ObserveAsync([original], default);
        var update = original with { ObservedAt = now.AddSeconds(1), Details = details with { Artists = [] } };

        await store.ObserveAsync([update], default);

        (await store.SearchAsync(performer.Name, 1, null, default)).Should().ContainSingle().Which.TrackId.Should().Be(track);
    }

    [Test]
    public async Task ObserveAsync_SuspendsMatch_WhenChannelLabelSeparatesTwoDifferentArtists()
    {
        await SaveAsync(Card(a) with { Artist = "Alice" });
        await SaveAsync(Card(b));
        await ImportAsync(Pair(a, b));

        await SaveAsync(Card(a), 1);
        var afterSearch = await store.PublicationsAsync([a], default);
        await SaveAsync(Card(a) with { Artist = "Bob" }, 2);

        afterSearch.Should().ContainSingle().Which.Artist.Should().Be("Alice");
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeFalse();
    }

    [Test]
    public async Task ObserveAsync_KeepsPlaybackAndFormerTitle_WhenTheSameBatchAlsoConfirmsPublicAccess()
    {
        await SaveAsync(Card(b));
        await ImportAsync(Pair(a, b));
        var playback = Card(a) with { Title = Id(), DurationMs = 600_000 };

        await store.ObserveAsync([
            new Observation(playback, now.AddSeconds(1), false),
            new Observation(Card(a), now, true)
        ], default);

        var results = await store.SearchAsync(a, 1, null, default);
        results.Should().ContainSingle().Which.Should().Be(playback with { Exact = true });
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeFalse();
    }

    [Test]
    public async Task ObserveAsync_RetainsSuspension_WhenTheLastCardInTheBatchMatchesTheOriginalAgain()
    {
        await SaveAsync(Card(a));
        await SaveAsync(Card(b));
        await ImportAsync(Pair(a, b));
        var changed = Card(a) with { Title = Id(), DurationMs = 600_000 };

        await store.ObserveAsync([
            new Observation(changed, now.AddSeconds(1), true),
            new Observation(Card(a), now.AddSeconds(2), true)
        ], default);

        (await store.SnapshotAsync(default)).Same(a, b).Should().BeFalse();
        (await store.SearchAsync(changed.Title, 1, null, default)).Should().ContainSingle().Which.TrackId.Should().Be(a);
    }

    [Test]
    public async Task SearchAsync_PrefersPlayableRecording_WhenOnlyTheDisconnectedProviderMatchesTheTitle()
    {
        var title = Id();
        var first = "ym:1" + Random.Shared.Next(100000, int.MaxValue);
        var second = "ym:2" + Random.Shared.Next(100000, int.MaxValue);
        await SaveAsync(Card(first) with { Title = title });
        await SaveAsync(Card(second) with { Title = title });
        await SaveAsync(Card(a));
        await ImportAsync(Pair(a, second));

        var matches = await store.SearchAsync(title, 1, null, default, yandexConnected: false);

        matches.Should().ContainSingle().Which.TrackId.Should().Be(second);
    }

    [Test]
    public async Task SearchAsync_PrefersCurrentTitle_WhenFormerTitleIsAlsoAPartialMatch()
    {
        var title = Id();
        var former = Card("1" + a[1..]);
        var current = Card("2" + b[1..]) with { Title = $"{title} (Live)" };
        await SaveAsync(former with { Title = $"{title} (Remix)" });
        await SaveAsync(former, 1);
        await SaveAsync(current);

        var matches = await store.SearchAsync(title, 1, null, default);

        matches.Should().ContainSingle().Which.TrackId.Should().Be(current.TrackId);
    }

    [Test]
    public async Task SearchAsync_ReturnsNewCard_WhenQueryIsFormerTitle()
    {
        var original = Card(a);
        var updated = original with { Title = Id(), Cover = "https://example.org/art" };
        await SaveAsync(original);
        await SaveAsync(updated, 1);
        await SaveAsync(original);

        var found = await store.SearchAsync(original.Title, 1, null, default);

        found.Should().ContainSingle().Which.Should().Be(updated with { Exact = true });
    }

    [Test]
    public async Task ObserveAsync_DoesNotCreatePublicCard_WhenOnlyPlayedPrivately()
    {
        await store.ObserveAsync([new Observation(Card(a), now, false)], default);

        var cards = await store.PublicationsAsync([a], default);

        cards.Should().BeEmpty();
    }

    [Test]
    public async Task CloseManyAsync_HidesOnlyOlderCardsAndSplitsGroups_WhenPlaylistContainsDuplicateIds()
    {
        await SaveAsync(Card(a));
        await SaveAsync(Card(b));
        await SaveAsync(Card(c), 2);
        await ImportAsync(Pair(a, c));

        await store.CloseManyAsync([a, a, b, c], now.AddSeconds(1), default);

        var visible = await store.PublicationsAsync([a, b, c], default);
        visible.Should().ContainSingle().Which.TrackId.Should().Be(c);
        var snapshot = await store.SnapshotAsync(default);
        snapshot.Members(c).Should().Equal(c);
        var groups = await database.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT recording_id)::int AS "Value"
            FROM catalog.publications WHERE track_id IN ({a}, {c})
            """).SingleAsync();
        groups.Should().Be(2);
    }

    [Test]
    public async Task CloseAsync_HonorsDelayedClosure_WhenNewerPlaybackDidNotConfirmPublicAccess()
    {
        await SaveAsync(Card(a));
        await store.ObserveAsync([new Observation(Card(a), now.AddSeconds(4), false)], default);

        await store.CloseAsync(a, now.AddSeconds(3), default);

        (await store.SnapshotAsync(default)).Hidden(a).Should().BeTrue();
    }

    [Test]
    public async Task ObserveAsync_SuspendsOldMatch_WhenReopenedTrackHasChanged()
    {
        await SaveAsync(Card(a));
        await SaveAsync(Card(b));
        await ImportAsync(Pair(a, b));
        await store.CloseAsync(b, now.AddSeconds(2), default);

        await SaveAsync(Card(b) with { DurationMs = 600_000 }, 3);

        var snapshot = await store.SnapshotAsync(default);
        snapshot.Hidden(b).Should().BeFalse();
        snapshot.Same(a, b).Should().BeFalse();
    }

    [Test]
    public async Task CloseAsync_RetainsClosureAfterRestart_WhenOldCardArrivesLate()
    {
        await SaveAsync(Card(a));
        await store.CloseAsync(a, now.AddSeconds(3), default);
        await SaveAsync(Card(a), 2);
        await store.ObserveAsync([new Observation(Card(a), now.AddSeconds(4), false)], default);
        await using var restarted = CreateContext();
        var other = new CatalogStore(restarted);

        var snapshot = await other.SnapshotAsync(default);
        var hidden = await other.SearchAsync(a, 1, null, default);

        snapshot.Hidden(a).Should().BeTrue();
        hidden.Should().BeEmpty();
        await SaveAsync(Card(a), 5);
        (await other.PublicationsAsync([a], default)).Should().ContainSingle();
    }

    [Test]
    public async Task ImportAsync_WaitsForPublications_WhenPairsArriveFirst()
    {
        await ImportAsync(Pair(a, b));
        await SaveAsync(Card(a));

        var pending = await store.SnapshotAsync(default);
        await SaveAsync(Card(b));
        var active = await store.SnapshotAsync(default);

        pending.Same(a, b).Should().BeNull();
        active.Same(a, b).Should().BeTrue();
        (await store.PublicationsAsync([a, b], default)).Should().HaveCount(2);
    }

    [Test]
    public async Task ImportAsync_RejectsEntireFile_WhenGroupingWouldViolateBlock()
    {
        await ImportAsync(Pair(a, b), Pair(a, c, "different"));
        var d = Id();
        var e = Id();

        var act = () => ImportAsync(Pair(d, e), Pair(b, c));

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*2* different*");
        (await ImportAsync(Pair(d, e))).Should().Be(1);
    }

    [Test]
    public async Task ImportAsync_KeepsCorrectionAndHistory_WhenPriorFileIsLoadedAgain()
    {
        await SaveAsync(Card(a));
        await SaveAsync(Card(b));
        var old = Pair(a, b);
        await ImportAsync(old);
        var fix = Pair(b, a, "different") with { Date = now.AddMinutes(1), Correct = true };
        await ImportAsync(fix);

        var repeated = await ImportAsync(fix);
        var stale = await ImportAsync(old);
        await using var restarted = CreateContext();
        var snapshot = await new CatalogStore(restarted).SnapshotAsync(default);

        repeated.Should().Be(0);
        stale.Should().Be(0);
        snapshot.Same(a, b).Should().BeFalse();
        var count = await restarted.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM catalog.decisions WHERE first_id = {a} OR second_id = {a}
            """).SingleAsync();
        count.Should().Be(2);
    }

    [Test]
    public async Task ObserveAsync_SuspendsUntilRechecked_WhenDurationChangesMaterially()
    {
        await SaveAsync(Card(a));
        await SaveAsync(Card(b));
        await ImportAsync(Pair(a, b));

        await SaveAsync(Card(a) with { DurationMs = 600_000 }, 1);
        var suspended = await store.SnapshotAsync(default);

        suspended.Same(a, b).Should().BeFalse();
        await ImportAsync(Pair(a, b) with { Date = now.AddMinutes(1), Correct = true });
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeTrue();
    }

    [Test]
    public async Task SearchAsync_FindsRecordingByAlias_WhenChannelIsNotPerformer()
    {
        await SaveAsync(Card(a));
        var alias = Id();
        await database.Database.ExecuteSqlAsync($"""
            WITH artist AS (
                INSERT INTO catalog.artists (name, aliases) VALUES ('Кино', ARRAY[{alias}]) RETURNING id)
            INSERT INTO catalog.credits(artist_id, recording_id, role, position)
            SELECT artist.id, p.recording_id, 'main', 1 FROM artist, catalog.publications p WHERE p.track_id = {a}
            """);

        var hits = await store.SearchAsync(alias, 1, "youtube", default);

        hits.Should().ContainSingle().Which.TrackId.Should().Be(a);
    }

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);

    private static string Id() => Guid.NewGuid().ToString("N")[..11];

    private static Publication Card(string id) =>
        new(id, id, "Test channel", "music", 180_000, null, "Test channel", "audio", 0, false);

    private Task SaveAsync(Publication card, int seconds = 0) =>
        store.ObserveAsync([new Observation(card, now.AddSeconds(seconds), true)], default);

    private PairDecision Pair(string left, string right, string decision = "same") =>
        new(left, right, decision, now, "Проверенный пример", "Тест");

    private async Task<int> ImportAsync(params PairDecision[] pairs)
    {
        await using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(pairs));

        return await importer.ImportAsync(stream, default);
    }
}
