using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Catalog;

public sealed class RecordingDecisionTests : AccountFixture
{
    private readonly string connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES") ?? "";
    private AppDbContext database = null!;
    private CatalogStore store = null!;
    private RecordingDecisions decisions = null!;
    private DateTimeOffset now;
    private string a = null!;
    private string b = null!;
    private string c = null!;
    private string d = null!;
    private string x = null!;

    [SetUp]
    public async Task SeedAsync()
    {
        database = CreateContext();
        store = new CatalogStore(database);
        decisions = new RecordingDecisions(database, store, new DecisionImporter(database, store));
        now = DateTimeOffset.UtcNow.AddMinutes(-1);
        a = Id();
        b = Id();
        c = Id();
        d = Id();
        x = Id();
        await store.ObserveAsync(new[] { a, b, c, d, x }.Select(id =>
            new Observation(Card(id), now, true)), default);
    }

    [TearDown]
    public async Task DisposeContextAsync() => await database.DisposeAsync();

    [TestCase(false, false, false)]
    [TestCase(false, true, true)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, true)]
    [TestCase(true, true, false)]
    public async Task ApplyAsync_LeavesBridgeAlone_WhenItMatchesTwoIncompatibleGroups(
        bool reverse, bool manualOriginal, bool manualRemix)
    {
        await ApplyAsync(a, b, "same", manualOriginal ? null : "v1");
        await ApplyAsync(c, d, "same", manualRemix ? null : "v1");
        await ApplyAsync(a, c, "different", null);
        await ApplyAsync(x, reverse ? d : b, "same");
        var provisional = await store.SnapshotAsync(default);

        var last = await ApplyAsync(reverse ? b : d, x, "same");
        var final = await store.SnapshotAsync(default);

        provisional.Members(x).Should().HaveCount(3);
        last.Status.Should().Be("conflict");
        final.Members(x).Should().Equal(x);
        final.Members(a).Should().BeEquivalentTo(a, b);
        final.Members(c).Should().BeEquivalentTo(c, d);
        final.Same(x, a).Should().BeFalse();
        final.Same(x, c).Should().BeFalse();
    }

    [Test]
    public async Task ImportAsync_BlocksAllAutomaticPathsAcrossRestart_WhenManualCopiesAreNested()
    {
        await ApplyAsync(a, b, "same", null);
        await ApplyAsync(b, x, "same");
        await ApplyAsync(x, c, "same");
        await ApplyAsync(a, d, "same");
        await ApplyAsync(d, c, "same");
        var importer = new DecisionImporter(database, store);
        PairDecision[] manual = [new(a, c, "different", now.AddSeconds(30), "Разные записи", "operator")];
        await using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manual));

        await importer.ImportAsync(stream, default);
        var retry = await ApplyAsync(c, a, "same");
        await using var restart = CreateContext();
        var snapshot = await new CatalogStore(restart).SnapshotAsync(default);

        retry.Status.Should().Be("conflict");
        snapshot.Members(a).Should().BeEquivalentTo(a, b);
        snapshot.Same(b, c).Should().BeFalse();
        snapshot.Members(c).Should().Equal(c);
        snapshot.Members(d).Should().Equal(d);
        snapshot.Members(x).Should().Equal(x);
    }

    [Test]
    public async Task ApplyAsync_RejectsManualConflictWithoutMutation_WhenTwoManualDecisionsAlreadyExist()
    {
        await ApplyAsync(a, b, "same", null);
        await ApplyAsync(b, c, "different", null);

        var blocked = await ApplyAsync(a, c, "same", null);
        var snapshot = await store.SnapshotAsync(default);

        blocked.Status.Should().Be("conflict");
        snapshot.Same(a, b).Should().BeTrue();
        snapshot.Same(a, c).Should().BeFalse();
    }

    [Test]
    public async Task ApplyAsync_RequiresEachSourceToBeSeparated_WhenMashupHasTwoSources()
    {
        await ApplyAsync(x, a, "different", null);
        await ApplyAsync(x, a, "derivedA");
        var pending = await ApplyAsync(b, x, "derivedB");
        var partial = await store.SnapshotAsync(default);
        var first = await OriginalsAsync(x);

        var split = await ApplyAsync(x, b, "different", "v2");
        await ApplyAsync(b, x, "derivedB");
        var both = await OriginalsAsync(x);
        await RollbackAsync(split.Id!.Value);

        pending.Status.Should().Be("pending");
        partial.Same(x, b).Should().BeNull();
        first.Should().Equal(a);
        both.Should().BeEquivalentTo(a, b);
        (await OriginalsAsync(x)).Should().Equal(a);
    }

    [Test]
    public async Task ApplyAsync_AssignsAWorkWithoutOriginal_WhenNoImmediateSourceIsKnown()
    {
        await ApplyAsync(a, b, "different");

        await ApplyAsync(b, a, "work", null);
        var works = await database.Database.SqlQuery<Guid>($"""
            SELECT w.work_id FROM catalog.recording_works w
            JOIN catalog.publications p ON p.recording_id=w.recording_id WHERE p.track_id IN ({a},{b})
            """).ToArrayAsync();

        works.Should().HaveCount(2);
        works.Distinct().Should().ContainSingle();
        (await OriginalsAsync(a)).Should().BeEmpty();
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeFalse();
    }

    [Test]
    public async Task ApplyAsync_DropsLateResultAndWaitsForNewConfirmation_WhenPublicationReopens()
    {
        var old = await PairAsync(a, b, "same", "v1");
        await ApplyAsync(old);
        await ApplyAsync(a, c, "different", null);
        await store.CloseAsync(a, now.AddSeconds(1), default);
        await store.ObserveAsync([new Observation(Card(a), now.AddSeconds(2), true)], default);

        var late = await ApplyAsync(old);
        var before = await store.SnapshotAsync(default);
        var current = await ApplyAsync(a, b, "same");

        late.Status.Should().Be("stale");
        before.Same(a, c).Should().BeFalse();
        before.Same(a, b).Should().BeFalse();
        current.Status.Should().Be("applied");
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeTrue();
    }

    [TestCase("Remix")]
    [TestCase("Live")]
    [TestCase("Slowed")]
    [TestCase("Remastered 2020")]
    public async Task ObserveAsync_ExpiresOnlyMaterialChanges_WhenTitlePresentationChangesFirst(string treatment)
    {
        var old = await PairAsync(a, b, "same", "v1");
        await ApplyAsync(old);
        var video = Card(b) with { Title = "SUN (Official Video)", Cover = "https://example.org/cover" };
        await store.ObserveAsync([new Observation(video, now.AddSeconds(1), true)], default);
        var same = await store.SnapshotAsync(default);

        var changed = video with { Title = $"Sun ({treatment})" };
        await store.ObserveAsync([new Observation(changed, now.AddSeconds(2), true)], default);
        var late = await ApplyAsync(old);

        same.Same(a, b).Should().BeTrue();
        late.Status.Should().Be("stale");
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeFalse();
        (await ApplyAsync(a, b, "different")).Status.Should().Be("applied");
        (await ApplyAsync(a, b, "derivedB")).Status.Should().Be("applied");
    }

    [Test]
    public async Task ApplyAsync_ReplacesMergeWithDispute_WhenNewEvidenceContradictsIt()
    {
        var original = await ApplyAsync(a, b, "same");

        var repeat = await ApplyAsync(b, a, "same");
        var dispute = await ApplyAsync(a, b, "review");
        var history = await HistoryAsync(original.Id!.Value);

        original.GroupSize.Should().Be(2);
        repeat.Status.Should().Be("duplicate");
        dispute.Status.Should().Be("applied");
        history.Should().Equal("applied", "superseded");
        (await store.SnapshotAsync(default)).Same(a, b).Should().BeFalse();
    }

    [Test]
    public async Task SuspendAsync_RetainsIndependentVersionAndManualCorrection_WhenAnotherVersionStops()
    {
        var version = Guid.NewGuid().ToString("N");
        var first = await ApplyAsync(a, b, "same", version);
        await ApplyAsync(b, c, "same", "v2");
        await ApplyAsync(d, x, "same", version);
        await ApplyAsync(x, d, "different", null);

        await using var tx = await database.Database.BeginTransactionAsync();
        var count = await decisions.SuspendAsync(version, "operator", "Пауза", default);
        await tx.CommitAsync();
        var snapshot = await store.SnapshotAsync(default);

        count.Should().Be(1);
        (await HistoryAsync(first.Id!.Value)).Should().Equal("applied", "suspended");
        snapshot.Same(a, b).Should().BeFalse();
        snapshot.Same(b, c).Should().BeTrue();
        snapshot.Same(d, x).Should().BeFalse();
        (await ApplyAsync(a, b, "same", version)).Status.Should().Be("pending");
    }

    [Test]
    public async Task RollbackAsync_PreservesListenerDataAndHistory_WhenMistakenLinkIsWithdrawn()
    {
        var user = (await RegisterAsync()).Profile.UserId;
        await store.ObserveAsync([new Observation(Card(VideoId), now, true)], default);
        var prepared = await PrepareAndActivateAsync();
        var sample = new PlaySample(0, VideoId, prepared.SourceId, Clock.Now, 12_000, 12_000, prepared.PreparationId);
        using var report = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);
        report.EnsureSuccessStatusCode();
        using var queued = await Client.PostAsJsonAsync("/queue/entries?revision=1", new EnqueueRequest(a, "last"));
        queued.EnsureSuccessStatusCode();
        database.CollectionTracks.Add(new CollectionTrack
        {
            UserId = user, TrackId = a, Artist = "Mira", Title = "Sun", Kind = "music", DurationMs = 180_000
        });
        await database.SaveChangesAsync();
        var before = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var merge = await ApplyAsync(a, VideoId, "same");

        await RollbackAsync(merge.Id!.Value);
        var after = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        (await HistoryAsync(merge.Id.Value)).Should().Equal("applied", "rolled_back");
        (await store.SnapshotAsync(default)).Same(a, VideoId).Should().BeFalse();
        after.Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        after!.Upcoming.Should().Contain(item => item.Track.TrackId == a && item.Origin == "manual");
        (await database.CollectionTracks.AsNoTracking().SingleAsync(t => t.UserId == user)).TrackId.Should().Be(a);
        (await database.Listenings.SingleAsync(t => t.UserId == user)).TrackId.Should().Be(VideoId);
    }

    private async Task RollbackAsync(Guid id)
    {
        await using var tx = await database.Database.BeginTransactionAsync();
        (await decisions.RollbackAsync(id, "operator", "Ошибка", default)).Should().BeTrue();
        await tx.CommitAsync();
    }

    private async Task<DecisionResult> ApplyAsync(string left, string right, string kind, string? algorithm = "v1") =>
        await ApplyAsync(await PairAsync(left, right, kind, algorithm));

    private async Task<DecisionResult> ApplyAsync(RecordingDecision decision)
    {
        await using var tx = await database.Database.BeginTransactionAsync();
        var result = await decisions.ApplyAsync(decision, default);
        await tx.CommitAsync();
        return result;
    }

    private async Task<RecordingDecision> PairAsync(string left, string right, string kind, string? algorithm) =>
        new(left, await RevisionAsync(left), right, await RevisionAsync(right), kind,
            algorithm, "song", algorithm == null ? "operator" : "worker", "Проверка");

    private Task<Guid> RevisionAsync(string id) => database.Database.SqlQuery<Guid>($"""
        SELECT revision AS "Value" FROM recognition.contents WHERE track_id={id}
        """).SingleAsync();

    private Task<string[]> OriginalsAsync(string id) => database.Database.SqlQuery<string>($"""
        SELECT source.origin FROM catalog.originals o
        JOIN catalog.recordings source ON source.id=o.original_id
        JOIN catalog.publications p ON p.recording_id=o.recording_id
        WHERE p.track_id={id}
        """).ToArrayAsync();

    private Task<string[]> HistoryAsync(Guid id) => database.Database.SqlQuery<string>($"""
        SELECT status FROM catalog.recognition_history WHERE id={id} ORDER BY seq
        """).ToArrayAsync();

    private AppDbContext CreateContext() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);

    private static string Id() => Guid.NewGuid().ToString("N")[..11];

    private static Publication Card(string id) =>
        new(id, "Sun", "Mira", "music", 180_000, null, "Mira", "audio", 0, true);
}
