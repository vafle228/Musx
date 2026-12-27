using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Musx.Core.Recognition;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;
using NUnit.Framework;
using static Musx.Api.IntegrationTests.Fixtures.RecordingSignals;

namespace Musx.Api.IntegrationTests.Recording;

public sealed class RecognitionWorkflowTests
{
    private readonly string? connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES");
    private AppDbContext db = null!;
    private CatalogStore catalog = null!;
    private AnalysisQueue queue = null!;
    private FingerprintStore fingerprints = null!;
    private PredictionWriter writer = null!;
    private RecognitionControl control = null!;
    private RecordingDecisions decisions = null!;
    private AnalysisJob job = null!;
    private AnalysisCard first = null!;
    private AnalysisCard second = null!;
    private DateTimeOffset now;
    private string algorithm = null!;

    [OneTimeSetUp]
    public async Task MigrateAsync()
    {
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Ignore("Для проверки очереди нужна тестовая БД MUSX_TEST_POSTGRES.");

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);

    [SetUp]
    public async Task StartAsync()
    {
        db = CreateContext();
        catalog = new CatalogStore(db);
        queue = new AnalysisQueue(db);
        decisions = new RecordingDecisions(db, catalog, new DecisionImporter(db, catalog));
        control = new RecognitionControl(db, decisions);
        writer = new PredictionWriter(db, catalog, decisions, control, queue);
        fingerprints = new FingerprintStore(db, queue, catalog);
        now = DateTimeOffset.UtcNow;
        var title = Guid.NewGuid().ToString("N");
        algorithm = "test-" + title;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.modes(algorithm,scenario) VALUES({algorithm},'music/youtube')
            """);
        first = await PublishAsync("a" + title[..10], title);
        second = await PublishAsync("b" + title[..10], title);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET queued_at='1900-01-01' WHERE revision={first.Revision}
            """);
        job = (await queue.ClaimAsync(default))!;
        job.Revision.Should().Be(first.Revision);
    }

    [TearDown]
    public async Task FinishAsync()
    {
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.modes SET mode='observe',allowed=ARRAY[]::text[] WHERE algorithm={algorithm};
            DELETE FROM recognition.alerts WHERE algorithm={algorithm};
            """);
        await catalog.CloseManyAsync([first.TrackId, second.TrackId], now.AddMinutes(1), default);
        await db.DisposeAsync();
    }

    private async Task<AnalysisCard> PublishAsync(string id, string title)
    {
        var card = new Publication(id, title, "Example", "music", 12000, null, null, "audio", 0, false);
        await catalog.ObserveAsync([new Observation(card, now, true)], default);
        var revision = await queue.RevisionAsync(id, now, default);

        return (await fingerprints.CardAsync(revision!.Value, default))!;
    }

    private Prediction Pair(RecognitionOutcome outcome = RecognitionOutcome.Copy) =>
        Prediction.Create(first, second, new RecordingMatch(outcome, 1, "test", true)) with { Algorithm = algorithm };

    private Task ActivateForTestAsync(params string[] kinds) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.modes SET mode='active', allowed={kinds}
            WHERE algorithm={algorithm} AND scenario='music/youtube'
            """);

    [Test]
    public async Task SaveAsync_CombinesOnlyAnalyzedIntervals_AfterRetryAndOverlap()
    {
        foreach (var ms in new[] { 0, 0, 2000, 8000 })
            (await fingerprints.SaveAsync(job, Fragment(ms), default)).Should().BeTrue();

        var profile = await fingerprints.ProfileAsync(first, default);
        var coverage = await db.Database.SqlQuery<long>($"""
            SELECT covered_ms AS "Value" FROM recognition.coverage WHERE revision={job.Revision}
            """).SingleAsync();

        profile!.CoveredMs.Should().Be(10000);
        profile.Fragments.Should().HaveCount(3);
        coverage.Should().Be(10000);
        (await fingerprints.CandidatesAsync(first, [1, 2], null, 16, default))
            .Should().Contain(candidate => candidate.Revision == second.Revision);
    }

    [Test]
    public async Task SaveAsync_ExcludesEncoderPadding_WhenTheTrackHasAnInternalGap()
    {
        // Три отрезка по 4 с. Последняя секунда за пределами трека не закрывает разрыв между 8 и 9 с.
        foreach (var ms in new[] { 0, 4000, 9000 })
            (await fingerprints.SaveAsync(job, Fragment(ms), default)).Should().BeTrue();

        var profile = await fingerprints.ProfileAsync(first, default);
        var coverage = await db.Database.SqlQuery<long>($"""
            SELECT covered_ms AS "Value" FROM recognition.coverage WHERE revision={job.Revision}
            """).SingleAsync();

        profile!.CoveredMs.Should().Be(11000);
        coverage.Should().Be(profile.CoveredMs);
    }

    [Test]
    public async Task CloseAsync_RejectsOldDeliveryAndRemovesCoverage_AfterReopening()
    {
        await fingerprints.SaveAsync(job, Fragment(0), default);
        var old = now;
        await catalog.CloseAsync(first.TrackId, now.AddSeconds(1), default);
        now = now.AddSeconds(2);
        var reopened = await PublishAsync(first.TrackId, first.Title);

        (await queue.RevisionAsync(first.TrackId, old, default)).Should().BeNull();
        reopened.Revision.Should().NotBe(job.Revision);
        (await fingerprints.SaveAsync(job, Fragment(4000), default)).Should().BeFalse();
        (await fingerprints.ProfileAsync(first, default))!.Fragments.Should().BeEmpty();
        (await fingerprints.ProfileAsync(reopened, default))!.Fragments.Should().BeEmpty();
    }

    [Test]
    public async Task SaveAsync_PreservesCatalogDuringObservation_WhenAudioConflictsWithEarlierCoverage()
    {
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await decisions.ApplyAsync(Pair().Decision("same", "test", manual: true), default);
            await transaction.CommitAsync();
        }
        await fingerprints.SaveAsync(job, Fragment(0), default);

        var saved = await fingerprints.SaveAsync(job, Fragment(0, period: 11), default);
        await ReclaimAsync();
        var processor = new Musx.Worker.AnalysisProcessor(fingerprints, writer, new Musx.Infrastructure.Recognition.AudioAnalyzer());
        await processor.RunAsync(job, null, default);

        saved.Should().BeFalse();
        (await fingerprints.CardAsync(first.Revision, default))!.ContentChanged.Should().BeTrue();
        (await fingerprints.SaveAsync(job, Fragment(4000), default)).Should().BeFalse();
        (await fingerprints.ProfileAsync(first, default))!.Fragments.Should().BeEmpty();
        (await catalog.SnapshotAsync(default)).Same(first.TrackId, second.TrackId).Should().BeTrue();
        (await db.Database.SqlQuery<string>($"""
            SELECT outcome AS "Value" FROM recognition.live WHERE first_revision={first.Revision}
                AND second_revision={second.Revision} AND algorithm={RecognitionSettings.Algorithm}
            """).SingleAsync()).Should().Be("conflict");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RunAsync_DefersAudioComparisonBeforeDecoding_WhenEitherProfileExceedsBudget(bool oversizedFirst)
    {
        var card = oversizedFirst ? first : second;
        // 80 участков по три минуты. Нулевые блоки не декодируются, если бюджет проверяется заранее.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.fingerprints(revision,algorithm,start_ms,end_ms,keys,data)
            SELECT {card.Revision},{RecognitionSettings.Algorithm},i*180000,(i+1)*180000,ARRAY[]::integer[],
                decode(repeat('00',250000),'hex') FROM generate_series(0,79) i;
            INSERT INTO recognition.links(a,b,evidence) VALUES({first.Revision},{second.Revision},'test version link')
            """);
        await ReclaimAsync();
        var processor = new Musx.Worker.AnalysisProcessor(fingerprints, writer, new Musx.Infrastructure.Recognition.AudioAnalyzer());

        await processor.RunAsync(job, null, default);

        (await fingerprints.ProfileAsync(card, default)).Should().BeNull();
        (await db.Database.SqlQuery<string>($"""
            SELECT outcome||':'||reason AS "Value" FROM recognition.live
            WHERE first_revision={first.Revision} AND second_revision={second.Revision}
            """).SingleAsync()).Should().Be("insufficient:duration-limit");
    }

    private async Task ReclaimAsync()
    {
        await queue.ReleaseAsync(job, default);
        job = (await queue.ClaimAsync(default))!;
        job.Revision.Should().Be(first.Revision);
    }

    [Test]
    public async Task ClaimAsync_CanRecoverAfterCrash_ButRejectsStaleCompletion()
    {
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET due=now()-interval '1 second' WHERE revision={job.Revision}
            """);
        var next = (await queue.ClaimAsync(default))!;
        await queue.FinishAsync(job, false, default);

        next.Lease.Should().NotBe(job.Lease);
        (await queue.OwnsAsync(job, default)).Should().BeFalse();
        (await queue.OwnsAsync(next, default)).Should().BeTrue();
        await queue.FinishAsync(next, false, default);
        (await StateAsync()).Should().Be("waiting:0");
    }

    [Test]
    public async Task ScheduleAsync_DoesNotLoseNewData_DuringRunningJob()
    {
        await queue.ScheduleAsync(job.Revision, job.TrackId, default);
        await queue.ScheduleAsync(job.Revision, job.TrackId, default);
        await queue.FinishAsync(job, false, default);

        (await StateAsync()).Should().Be("ready:0");
    }

    [Test]
    public async Task FailAsync_QuarantinesDamageWithoutRetry_AndAllowsManualRestart()
    {
        await queue.FailAsync(job, true, default);
        (await StateAsync()).Should().Be("failed:1");

        await queue.ScheduleAsync(job.Revision, job.TrackId, default);
        (await StateAsync()).Should().Be("ready:0");
    }

    [Test]
    public async Task FailAsync_StopsAfterFiveRetries_ForTransientErrors()
    {
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            await queue.FailAsync(job, false, default);
            if (attempt == 6)
                break;

            (await StateAsync()).Should().Be($"ready:{attempt}");
            await db.Database.ExecuteSqlAsync($"""
                UPDATE recognition.jobs SET due=now() WHERE revision={job.Revision}
                """);
            job = (await queue.ClaimAsync(default))!;
        }

        (await StateAsync()).Should().Be("failed:6");
    }

    private Task<string> StateAsync() =>
        db.Database.SqlQuery<string>($"""
            SELECT state||':'||attempts AS "Value" FROM recognition.jobs WHERE revision={job.Revision}
            """).SingleAsync();

    [Test]
    public async Task SaveAsync_DoesNotInfluenceCatalog_DuringObservationAndRepeatedDelivery()
    {
        var pair = Pair();
        await writer.SaveAsync(job, pair, default);
        await writer.SaveAsync(job, Pair(), default);

        (await new ReviewStore(db, catalog).FindAsync(pair.Id, default)).Should().BeEquivalentTo(pair);
        (await catalog.SnapshotAsync(default)).Group(first.TrackId).Should().BeNull();
        (await writer.EnabledAsync(first, default)).Should().BeTrue();
    }

    [Test]
    public async Task SaveAsync_RequiresConfirmedSeparation_BeforeApplyingSource()
    {
        await ActivateForTestAsync("source");
        await writer.SaveAsync(job, Pair(RecognitionOutcome.DerivedLeft), default);
        (await CountRelationsAsync()).Should().Be(0);

        await ActivateForTestAsync("different", "source");
        await writer.SaveAsync(job, Pair(RecognitionOutcome.DerivedLeft), default);
        (await CountRelationsAsync()).Should().Be(1);
    }

    private Task<int> CountRelationsAsync() =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM catalog.recognition_decisions
            WHERE first_id={first.TrackId} AND active AND relation
            """).SingleAsync();

    [Test]
    public async Task SaveAsync_ReturnsToObservation_WhenMergeLimitTrips()
    {
        await ActivateForTestAsync("same");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.alerts(algorithm,scenario,max_merges) VALUES({algorithm},'music/youtube',1)
            """);

        await writer.SaveAsync(job, Pair(), default);

        (await ModeAsync()).Should().Be("observe");
        (await catalog.SnapshotAsync(default)).Group(first.TrackId).Should().NotBeNull();
    }

    private Task<string> ModeAsync() =>
        db.Database.SqlQuery<string>($"""
            SELECT mode AS "Value" FROM recognition.modes WHERE algorithm={algorithm} AND scenario='music/youtube'
            """).SingleAsync();

    [TestCase(RecognitionOutcome.Different)]
    [TestCase(RecognitionOutcome.DerivedRight)]
    public async Task SaveAsync_SuspendsAutomaticCopy_WithoutGrantingSeparation(RecognitionOutcome outcome)
    {
        await ActivateForTestAsync("same");
        await writer.SaveAsync(job, Pair(), default);

        await writer.SaveAsync(job, Pair(outcome), default);

        (await catalog.SnapshotAsync(default)).Group(first.TrackId).Should().BeNull();
        (await db.Database.SqlQuery<string>($"""
            SELECT decision AS "Value" FROM catalog.effective_decisions
            WHERE first_id={first.TrackId} AND second_id={second.TrackId}
            """).SingleAsync()).Should().Be("review");
    }

    [Test]
    public async Task SaveAsync_CountsSourceDisagreement_WhenOnlySourceIsAllowed()
    {
        var pair = Pair(RecognitionOutcome.DerivedRight);
        await ActivateForTestAsync("source");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.alerts(algorithm,scenario,max_conflicts) VALUES({algorithm},{pair.Scenario},1)
            """);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await decisions.ApplyAsync(pair.Decision("different", "test", true), default);
            await decisions.ApplyAsync(pair.Decision("derivedA", "test", true), default);
            await transaction.CommitAsync();
        }

        await writer.SaveAsync(job, pair, default);

        (await ModeAsync()).Should().Be("observe");
        (await CountRelationsAsync()).Should().Be(1);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task SaveAsync_RejectsStalePrediction_WhenEitherCardChanged(bool ownCard)
    {
        var pair = Pair();
        await ActivateForTestAsync("same");
        var changed = ownCard ? first.Revision : second.Revision;
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.contents SET external_id='changed' WHERE revision={changed}
            """);

        await writer.SaveAsync(job, pair, default, second);

        (await new ReviewStore(db, catalog).FindAsync(pair.Id, default)).Should().BeNull();
        (await catalog.SnapshotAsync(default)).Group(first.TrackId).Should().BeNull();
    }

    [Test]
    public async Task CandidatesAsync_FindsPreviousShortTitle_AcrossVideoDecoration()
    {
        var previous = first.TrackId;
        await db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.publications SET previous=ARRAY[{previous}] WHERE track_id={first.TrackId};
            UPDATE catalog.publications SET title={previous + " (Official Video)"} WHERE track_id={second.TrackId}
            """);
        var a = await fingerprints.CardAsync(first.Revision, default);
        var b = await fingerprints.CardAsync(second.Revision, default);

        var forward = await fingerprints.CandidatesAsync(a!, [], null, 16, default);
        var reverse = await fingerprints.CandidatesAsync(b!, [], null, 16, default);

        forward.Should().Contain(item => item.Revision == second.Revision);
        reverse.Should().Contain(item => item.Revision == first.Revision);
    }

    [TestCase("size", "Аномальный размер группы")]
    [TestCase("manual", "Противоречия с ручными решениями")]
    [TestCase("quality", "Снижение точности на проверенных парах")]
    public async Task SaveAsync_RecordsStopReason_WhenLimitsAreExceeded(string signal, string reason)
    {
        var pair = Pair();
        var scenario = pair.Scenario;
        await ActivateForTestAsync("same");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.alerts(algorithm,scenario,max_members,max_merges,max_conflicts,max_errors)
            VALUES({algorithm},{scenario},2,1000000,1,1)
            """);
        if (signal == "manual")
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await decisions.ApplyAsync(pair.Decision("different", "test", true), default);
            await transaction.CommitAsync();
        }
        if (signal == "quality")
        {
            await writer.SaveAsync(job, pair, default);
            await new ReviewStore(db, catalog).LabelAsync(pair, Guid.NewGuid(), "different", null, null, default);
        }

        if (signal == "manual")
            await writer.SaveAsync(job, pair, default);
        else
            await control.CheckAnomaliesAsync(algorithm, scenario, signal == "size" ? 3 : 0, default);

        (await ModeAsync()).Should().Be("observe");
        var last = await db.Database.SqlQuery<string>($"""
            SELECT reason AS "Value" FROM recognition.events WHERE actor='monitor' AND algorithm={algorithm}
                AND scenario={scenario} ORDER BY at DESC LIMIT 1
            """).SingleAsync();
        last.Should().Be(reason);
    }

    [Test]
    public async Task Upgrade_RechecksConflictsFirst_WithoutGrantingNewVersionAccess()
    {
        var otherVersion = "next-" + algorithm;
        await writer.SaveAsync(job, Pair(RecognitionOutcome.Conflict), default);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"""CALL recognition.register_version({otherVersion})""");

        (await db.Database.SqlQuery<int>($"""
            SELECT priority AS "Value" FROM recognition.jobs WHERE revision={first.Revision}
            """).SingleAsync()).Should().Be(3);
        (await db.Database.SqlQuery<bool>($"""
            SELECT bool_and(mode='observe' AND cardinality(allowed)=0) AS "Value"
            FROM recognition.modes WHERE algorithm={otherVersion}
            """).SingleAsync()).Should().BeTrue();
        (await queue.OwnsAsync(job, default)).Should().BeFalse();
    }

    [Test]
    public async Task RunAsync_FindsMetadataCandidate_WithoutReceivingAudio()
    {
        var processor = new Musx.Worker.AnalysisProcessor(fingerprints, writer, new Musx.Infrastructure.Recognition.AudioAnalyzer());

        (await processor.RunAsync(job, null, default)).Should().BeFalse();

        (await db.Database.SqlQuery<string>($"""
            SELECT outcome AS "Value" FROM recognition.live WHERE first_revision={first.Revision}
            """).SingleAsync()).Should().Be("insufficient");
        (await catalog.SnapshotAsync(default)).Group(first.TrackId).Should().BeNull();
    }

    [Test]
    public async Task RunAsync_RevisitsPairWithDifferentTitles_AfterDirectLinkIsRemoved()
    {
        var otherTitle = Guid.NewGuid().ToString("N");
        await db.Database.ExecuteSqlAsync($"""
            UPDATE catalog.publications SET title={otherTitle} WHERE track_id={second.TrackId};
            INSERT INTO recognition.links(a,b,evidence) VALUES({first.Revision},{second.Revision},'test version link')
            """);
        await ReclaimAsync();
        var processor = new Musx.Worker.AnalysisProcessor(fingerprints, writer, new Musx.Infrastructure.Recognition.AudioAnalyzer());
        await processor.RunAsync(job, null, default);
        var before = job.Generation;

        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM recognition.links WHERE a={first.Revision} AND b={second.Revision}
            """);
        await ReclaimAsync();
        await processor.RunAsync(job, null, default);

        job.Generation.Should().BeGreaterThan(before);
        (await db.Database.SqlQuery<string>($"""
            SELECT outcome FROM recognition.predictions
            WHERE first_revision={first.Revision} AND second_revision={second.Revision} ORDER BY current
            """).ToArrayAsync()).Should().Equal("same", "insufficient");
    }

    [Test]
    public async Task RunAsync_UsesDirectEvidence_ButRejectsItsReuseAfterVersionChange()
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.links(a,b,evidence) VALUES({first.Revision},{second.Revision},'test version link')
            """);
        await ReclaimAsync();
        var processor = new Musx.Worker.AnalysisProcessor(fingerprints, writer, new Musx.Infrastructure.Recognition.AudioAnalyzer());
        await processor.RunAsync(job, null, default);
        (await db.Database.SqlQuery<string>($"""
            SELECT outcome AS "Value" FROM recognition.live WHERE first_revision={first.Revision}
            """).SingleAsync()).Should().Be("same");

        now = now.AddSeconds(2);
        second = await PublishAsync(second.TrackId, second.Title + " (Live)");
        await ReclaimAsync();
        await processor.RunAsync(job, null, default);

        (await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM recognition.live WHERE first_revision={first.Revision} AND outcome='same'
            """).SingleAsync()).Should().Be(0);
    }
}
