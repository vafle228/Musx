using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Recording;

public sealed class RecognitionControllerTests : AccountFixture
{
    private const string Path = "/admin/recognition";
    private AppDbContext db = null!;
    private Guid reviewer;
    private string algorithm = null!;
    private string first = null!;
    private string second = null!;
    private Guid pair;

    [SetUp]
    public async Task PrepareReviewAsync()
    {
        var connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES")!;
        db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
        var account = await RegisterAsync();
        reviewer = account.Profile.UserId;
        algorithm = Guid.NewGuid().ToString("N");
        first = "a" + algorithm[..10];
        second = "b" + algorithm[..10];
        pair = Guid.NewGuid();
        var card = new Publication(first, "Synthetic", "Test", "music", 20000, null, null, "audio", 0, false);
        var at = DateTimeOffset.UtcNow;
        await new CatalogStore(db).ObserveAsync([new Observation(card, at, true),
            new Observation(card with { TrackId = second }, at, true)], default);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.modes(algorithm,scenario) VALUES({algorithm},'music/youtube');
            INSERT INTO recognition.predictions(id,first_id,second_id,first_revision,second_revision,
                algorithm,scenario,outcome,confidence,reason)
            SELECT {pair},a.track_id,b.track_id,a.revision,b.revision,{algorithm},'music/youtube','same',0.98,'test'
            FROM recognition.contents a CROSS JOIN recognition.contents b WHERE a.track_id={first} AND b.track_id={second}
            """);
    }

    [TearDown]
    public async Task EndReviewAsync()
    {
        var samples = await db.Database.SqlQuery<string>($"""
            SELECT track_id FROM recognition.families WHERE family LIKE {algorithm + "%"}
            """).ToArrayAsync();
        await new CatalogStore(db).CloseManyAsync([first, second, .. samples], DateTimeOffset.UtcNow.AddMinutes(1), default);
        await db.DisposeAsync();
    }

    private Task GrantAsync() =>
        db.Database.ExecuteSqlAsync($"""INSERT INTO recognition.administrators(user_id) VALUES({reviewer})""");

    private Task<HttpResponseMessage> LabelAsync(string answer, bool manual = false) =>
        Client.PostAsJsonAsync(Path + "/labels", new PairLabel(pair, answer, Comment: "test", Manual: manual));

    private Task<bool> IndependentAsync() =>
        db.Database.SqlQuery<bool>($"""
            SELECT independent AS "Value" FROM recognition.labels WHERE prediction={pair} AND reviewer={reviewer}
            """).SingleAsync();

    [Test]
    public async Task Access_RejectsReviewAndManagement_WithoutRole()
    {
        using var denied = await Client.GetAsync(Path);
        using var label = await LabelAsync("same");
        using var action = await Client.PostAsJsonAsync(Path + "/actions",
            new RecordingAction("mode", Algorithm: algorithm, Scenario: "music/youtube", Mode: "off", Reason: "test"));

        await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "administrator_required");
        await AssertProblemAsync(label, HttpStatusCode.Forbidden, "administrator_required");
        await AssertProblemAsync(action, HttpStatusCode.Forbidden, "administrator_required");
    }

    [Test]
    public async Task Labels_PreserveIndependentAnswer_WhenPredictionAppearsAfterwards()
    {
        await GrantAsync();
        using var skipped = await LabelAsync("unknown");
        var pending = await Client.GetFromJsonAsync<ReviewProgress>(Path + "/pair?skipped=true");
        using var answer = await LabelAsync("different");
        var review = await Client.GetFromJsonAsync<ReviewProgress>(Path + "/pair?review=true");

        skipped.StatusCode.Should().Be(HttpStatusCode.NoContent);
        pending!.Pair!.Id.Should().Be(pair);
        pending.Pair.Prediction.Should().BeNull();
        pending.Skipped.Should().Be(1);
        review!.Pair!.Prediction.Should().NotBeNull();
        answer.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await IndependentAsync()).Should().BeTrue();
        (await new CatalogStore(db).SnapshotAsync(default)).Group(first).Should().BeNull();
    }

    [Test]
    public async Task Labels_ExcludeReviewHints_AcrossSessionsAndRevisions()
    {
        await GrantAsync();
        using var skipped = await LabelAsync("unknown");
        await using var host = CreateApplication();
        using var other = CreateClientWithSameSession(host);
        var store = new ReviewStore(db, new CatalogStore(db));
        await store.ExposeAsync((await store.FindAsync(pair, default))!, reviewer, default);

        using var answer = await other.PostAsJsonAsync(Path + "/labels", new PairLabel(pair, "same"));

        answer.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await IndependentAsync()).Should().BeFalse();
    }

    [Test]
    public async Task History_ExcludesAnswersAfterExplicitDisclosure_ButNotOnOverview()
    {
        await GrantAsync();
        var otherUser = (await RegisterAsync()).Profile.UserId;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.administrators(user_id) VALUES({otherUser})
            """);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var saved = await new ReviewStore(db, new CatalogStore(db)).FindAsync(pair, default);
            var catalog = new CatalogStore(db);
            var decisions = new RecordingDecisions(db, catalog, new DecisionImporter(db, catalog));
            var result = await decisions.ApplyAsync(saved!.Decision("same", reviewer.ToString(), true), default);
            result.Status.Should().Be("applied");
            await transaction.CommitAsync();
        }

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
            SELECT 'test','observe',{algorithm},'music/youtube',n::text FROM generate_series(1,200) n
            """);
        var overview = await Client.GetFromJsonAsync<RecognitionDashboard>(Path);
        var recent = await Client.GetFromJsonAsync<RecognitionDashboard>(Path + "?history=true");
        var history = await Client.GetFromJsonAsync<RecognitionDashboard>(Path + "?history=true&offset=200");
        using var answer = await LabelAsync("same");

        overview!.History.Should().NotContain(h => h.Action.Contains(first));
        recent!.History.Should().HaveCount(200).And.NotContain(h => h.Action.Contains(first));
        history!.History.Should().Contain(h => h.Action.Contains(first));
        answer.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await db.Database.SqlQuery<bool>($"""
            SELECT independent AS "Value" FROM recognition.labels WHERE prediction={pair} AND reviewer={otherUser}
            """).SingleAsync()).Should().BeFalse();
    }

    [Test]
    public async Task Labels_ChangeCatalogOnlyWithExplicitDecision_AndKeepTheFirstAnswer()
    {
        await GrantAsync();
        using var answer = await LabelAsync("same");
        using var again = await LabelAsync("different");
        (await new CatalogStore(db).SnapshotAsync(default)).Group(first).Should().BeNull();

        using var applied = await LabelAsync("same", true);

        answer.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(again, HttpStatusCode.Conflict, "recognition_conflict");
        applied.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await new CatalogStore(db).SnapshotAsync(default)).Members(first).Should().Contain(second);
    }

    [Test]
    public async Task Change_RequiresTrialBeforeActivation_AndShowsWorkerStatus()
    {
        await GrantAsync();
        var command = new RecordingAction("mode", Algorithm: algorithm, Scenario: "music/youtube",
            Mode: "active", Allowed: ["same"], Reason: "test");
        using var denied = await Client.PostAsJsonAsync(Path + "/actions", command);
        using var stopped = await Client.PostAsJsonAsync(Path + "/actions", command with { Mode = "off", Allowed = [] });
        var report = await Client.GetFromJsonAsync<RecognitionDashboard>(Path);

        await AssertProblemAsync(denied, HttpStatusCode.Conflict, "recognition_conflict");
        stopped.StatusCode.Should().Be(HttpStatusCode.NoContent);
        report!.Versions.Single(v => v.Algorithm == algorithm).Mode.Should().Be("off");
        report.History.Should().Contain(h => h.Algorithm == algorithm && h.Actor == reviewer.ToString());
    }

    [TestCase("same", "same", 598)]
    [TestCase("different", "different", 299)]
    [TestCase("source", "derivedA", 299)]
    public async Task Change_RequiresBothRegressionAndScheduledControl_BeforeManualActivation(
        string kind, string outcome, int size)
    {
        await GrantAsync();
        await db.Database.ExecuteSqlAsync($"""
            WITH data AS (
                SELECT n, 's'||substr(md5({algorithm}||n),1,10) AS a,
                    't'||substr(md5({algorithm}||n),1,10) AS b FROM generate_series(1,{size}) n
            ), items AS (SELECT a AS id,n FROM data UNION ALL SELECT b,n FROM data),
            rec AS (INSERT INTO catalog.recordings(origin) SELECT id FROM items RETURNING id,origin),
            families AS (
                INSERT INTO recognition.families SELECT id,{algorithm}||n,'control' FROM items
            )
            INSERT INTO catalog.publications(track_id,recording_id,title,artist,duration_ms,kind,observed_at,public_at)
                SELECT origin,id,'Example','Test',5000,'music',now(),now() FROM rec;
            INSERT INTO recognition.predictions(first_id,second_id,first_revision,second_revision,algorithm,
                scenario,outcome,confidence,reason)
            SELECT a.track_id,b.track_id,a.revision,b.revision,{algorithm},'music/youtube',{outcome},1,'test'
            FROM recognition.families x JOIN recognition.families y USING(family)
            JOIN recognition.contents a ON a.track_id=x.track_id JOIN recognition.contents b ON b.track_id=y.track_id
            WHERE x.family LIKE {algorithm + "%"} AND x.track_id COLLATE "C" < y.track_id COLLATE "C";
            UPDATE recognition.families SET family=family||'-other'
                WHERE family={algorithm + "1"} AND track_id LIKE 't%';
            CALL recognition.plan_trial({algorithm},'music/youtube',{kind},{size},now()+interval '1 day');
            INSERT INTO recognition.labels(prediction,reviewer,answer,independent)
                SELECT s.prediction,{reviewer},{outcome},true FROM recognition.sample s
                JOIN recognition.trials t ON s.trial=t.id WHERE t.algorithm={algorithm}
            """);
        var trial = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM recognition.trials WHERE algorithm={algorithm}
            """).SingleAsync();
        var command = new RecordingAction("mode", Algorithm: algorithm, Scenario: "music/youtube",
            Mode: "active", Allowed: [kind], Reason: "synthetic test");
        using var early = await Client.PostAsJsonAsync(Path + "/actions", command);
        // Целиком переносим синтетический прогон в прошлое. Часы Docker могут сдвинуться между запросами.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.trials SET created_at=now()-interval '3 days', evaluate_at=now()-interval '1 day'
            WHERE id={trial};
            UPDATE recognition.labels SET saved_at=now()-interval '2 days'
            WHERE prediction IN (SELECT prediction FROM recognition.sample WHERE trial={trial})
            """);
        using var uncheckedRegression = await Client.PostAsJsonAsync(Path + "/actions", command);
        await db.Database.ExecuteSqlAsync($"""
            CALL recognition.record_regression({trial},'synthetic test',0,0::bigint,true)
            """);
        var before = await Client.GetFromJsonAsync<RecognitionDashboard>(Path);
        using var activated = await Client.PostAsJsonAsync(Path + "/actions", command);
        var otherKind = kind == "source" ? "same" : "source";
        using var rejected = await Client.PostAsJsonAsync(Path + "/actions", command with { Allowed = [otherKind] });
        var after = await Client.GetFromJsonAsync<RecognitionDashboard>(Path);

        early.StatusCode.Should().Be(HttpStatusCode.Conflict);
        uncheckedRegression.StatusCode.Should().Be(HttpStatusCode.Conflict);
        before!.Versions.Single(v => v.Algorithm == algorithm).Mode.Should().Be("observe");
        activated.StatusCode.Should().Be(HttpStatusCode.NoContent);
        rejected.StatusCode.Should().Be(HttpStatusCode.Conflict);
        after!.Versions.Single(v => v.Algorithm == algorithm).Allowed.Should().Equal(kind);
        (await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM recognition.trial_families WHERE trial={trial}
            """).SingleAsync()).Should().Be(size + 1);
        await CheckActivationAsync(kind, outcome);
    }

    private async Task CheckActivationAsync(string kind, string outcome)
    {
        var catalog = new CatalogStore(db);
        var queue = new AnalysisQueue(db);
        var decisions = new RecordingDecisions(db, catalog, new DecisionImporter(db, catalog));
        var control = new RecognitionControl(db, decisions);
        var writer = new PredictionWriter(db, catalog, decisions, control, queue);
        var observed = (await new ReviewStore(db, catalog).FindAsync(pair, default))!;
        if (kind == "source")
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await decisions.ApplyAsync(observed.Decision("different", "test", true), default);
            await tx.CommitAsync();
        }

        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET queued_at='1800-01-01' WHERE revision={observed.A}
            """);
        var job = (await queue.ClaimAsync(default))!;
        job.Revision.Should().Be(observed.A);
        await writer.SaveAsync(job, observed with { Id = Guid.NewGuid(), Outcome = outcome }, default);
        await queue.FinishAsync(job, false, default);

        var snapshot = await catalog.SnapshotAsync(default);
        snapshot.Same(first, second).Should().Be(kind == "same");
        (await db.Database.SqlQuery<string>($"""
            SELECT decision AS "Value" FROM catalog.recognition_decisions
            WHERE first_id={first} AND second_id={second} AND algorithm={algorithm} AND active
            """).SingleAsync()).Should().Be(outcome);
    }

    [Test]
    public async Task Change_StopsEntireVersion_WhenMandatoryScenarioFails()
    {
        var failed = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.modes SET mode='active', allowed=ARRAY['same'] WHERE algorithm={algorithm};
            INSERT INTO recognition.modes(algorithm,scenario) VALUES({algorithm},'music/cross');
            INSERT INTO recognition.trials(id,algorithm,scenario,kind,planned,evaluate_at)
                VALUES({failed},{algorithm},'music/cross','different',299,now()+interval '1 day'),
                    (gen_random_uuid(),{algorithm},'music/youtube','same',598,now()+interval '1 day')
            """);

        await db.Database.ExecuteSqlAsync($"""
            CALL recognition.record_regression({failed},'synthetic regression',0,0::bigint,false)
            """);

        (await db.Database.SqlQuery<bool>($"""
            SELECT bool_and(mode='observe' AND cardinality(allowed)=0) AS "Value"
            FROM recognition.modes WHERE algorithm={algorithm}
            """).SingleAsync()).Should().BeTrue();
        (await db.Database.SqlQuery<bool>($"""
            SELECT bool_or(current) AS "Value" FROM recognition.trials WHERE algorithm={algorithm}
            """).SingleAsync()).Should().BeFalse();
    }
}
