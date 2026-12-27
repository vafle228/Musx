using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Npgsql;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Recording;

public sealed class BlindTrialTests : AccountFixture
{
    private const string Path = "/admin/recognition";
    private AppDbContext db = null!;
    private string algorithm = null!;
    private Publication first = null!;
    private Publication second = null!;
    private Guid sampled;
    private DateTimeOffset at;

    [SetUp]
    public async Task CreatePairAsync()
    {
        db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES")).Options);
        var reviewer = (await RegisterAsync()).Profile.UserId;
        algorithm = Guid.NewGuid().ToString("N");
        sampled = Guid.NewGuid();
        at = DateTimeOffset.UtcNow.AddMinutes(-1);
        first = new Publication("a" + algorithm[..10], algorithm, "Test", "music", 20000, null, null, "audio", 0, false);
        second = first with { TrackId = "b" + algorithm[..10] };
        await new CatalogStore(db).ObserveAsync([new(first, at, true), new(second, at, true)], default);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.administrators(user_id) VALUES({reviewer});
            INSERT INTO recognition.modes(algorithm,scenario) VALUES({algorithm},'music/youtube');
            INSERT INTO recognition.families(track_id,family,dataset) VALUES
                ({first.TrackId},{algorithm},'control'),({second.TrackId},{algorithm},'control');
            INSERT INTO recognition.predictions(id,first_id,second_id,first_revision,second_revision,
                algorithm,scenario,outcome,confidence,reason)
            SELECT {sampled},a.track_id,b.track_id,a.revision,b.revision,{algorithm},'music/youtube','same',0.98,'test'
            FROM recognition.contents a CROSS JOIN recognition.contents b
            WHERE a.track_id={first.TrackId} AND b.track_id={second.TrackId}
            """);
    }

    [TearDown]
    public async Task EndReviewAsync()
    {
        await new CatalogStore(db).CloseManyAsync([first.TrackId, second.TrackId], at.AddMinutes(2), default);
        await db.DisposeAsync();
    }

    [Test]
    public async Task LabelAsync_KeepsSkippedSampleAndEvaluatesOriginalPrediction_WhenConfidenceChanges()
    {
        await PlanAsync();
        using var skip = await LabelAsync("unknown");
        skip.EnsureSuccessStatusCode();
        await ReplacePredictionAsync();

        var progress = await Client.GetFromJsonAsync<ReviewProgress>(Path + "/pair?skipped=true");
        using var manual = await LabelAsync("same", true);
        using var answer = await LabelAsync("different");
        await FinishAsync();
        var final = await Client.GetFromJsonAsync<RecognitionDashboard>(Path);

        progress!.Pair!.Id.Should().Be(sampled);
        progress.Pair.Prediction.Should().BeNull();
        await AssertProblemAsync(manual, HttpStatusCode.Conflict, "recognition_conflict");
        answer.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var score = final!.Versions.Single(v => v.Algorithm == algorithm).Quality.Single(q => q.Kind == "same");
        score.Checked.Should().Be(1);
        score.Errors.Should().Be(1);
        score.Unknown.Should().Be(0);
        (await new CatalogStore(db).SnapshotAsync(default)).Group(first.TrackId).Should().BeNull();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DashboardAsync_HidesPlansAndAnswers_UntilDeadline(bool history)
    {
        await PlanAsync();
        var trial = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM recognition.trials WHERE algorithm={algorithm}
            """).SingleAsync();
        await db.Database.ExecuteSqlAsync($"""
            CALL recognition.record_regression({trial},'test report',0,0::bigint,true)
            """);
        var path = Path + "?history=" + history;
        var before = await Client.GetFromJsonAsync<RecognitionDashboard>(path);
        using var answer = await LabelAsync("same");
        answer.EnsureSuccessStatusCode();

        var pending = await Client.GetFromJsonAsync<RecognitionDashboard>(path);
        await FinishAsync();
        var final = await Client.GetFromJsonAsync<RecognitionDashboard>(path);

        foreach (var dashboard in new[] { before!, pending! })
        {
            dashboard.History.Should().NotContain(e => e.Algorithm == algorithm);
            dashboard.Versions.Single(v => v.Algorithm == algorithm).Quality.Should()
                .OnlyContain(q => q.Checked == 0 && q.Errors == 0 && q.Unknown == 0 && q.Lower == null && !q.Eligible);
        }

        final!.History.Where(e => e.Algorithm == algorithm).Select(e => e.Action)
            .Should().BeEquivalentTo(["plan", "regression"]);
        final.Versions.Single(v => v.Algorithm == algorithm).Quality.Single(q => q.Kind == "same")
            .Checked.Should().Be(1);
    }

    [Test]
    public async Task LabelAsync_RejectsFrozenPair_WhenSamePublicationReopens()
    {
        await PlanAsync();
        var catalog = new CatalogStore(db);
        await catalog.CloseAsync(first.TrackId, at.AddSeconds(1), default);
        await catalog.ObserveAsync([new(first, at.AddSeconds(2), true)], default);

        using var answer = await LabelAsync("same");
        var next = await Client.GetFromJsonAsync<ReviewProgress>(Path + "/pair");
        await FinishAsync();
        var report = await Client.GetFromJsonAsync<RecognitionDashboard>(Path);

        await AssertProblemAsync(answer, HttpStatusCode.Conflict, "recognition_conflict");
        (next!.Pair?.Id).Should().NotBe(sampled);
        report!.Versions.Single(v => v.Algorithm == algorithm).Quality.Single(q => q.Kind == "same")
            .Unknown.Should().Be(1);
    }

    [Test]
    public async Task LabelAsync_RejectsFrozenPair_AsSoonAsIncompatibleAudioIsDetected()
    {
        await PlanAsync();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.contents SET content_changed=true WHERE track_id={first.TrackId}
            """);

        using var answer = await LabelAsync("same");
        var next = await Client.GetFromJsonAsync<ReviewProgress>(Path + "/pair");

        await AssertProblemAsync(answer, HttpStatusCode.Conflict, "recognition_conflict");
        (next!.Pair?.Id).Should().NotBe(sampled);
    }

    [Test]
    public async Task LabelAsync_RejectsSupersededPrediction_AfterDeadline()
    {
        await PlanAsync();
        await ReplacePredictionAsync();
        await FinishAsync();

        using var answer = await LabelAsync("same");
        var next = await Client.GetFromJsonAsync<ReviewProgress>(Path + "/pair");

        await AssertProblemAsync(answer, HttpStatusCode.Conflict, "recognition_conflict");
        (next!.Pair?.Id).Should().NotBe(sampled);
    }

    [Test]
    public async Task PlanTrial_RejectsRepeatedPair_WhenEarlierForecastWasAlreadyLabeled()
    {
        using var answer = await LabelAsync("same");
        answer.EnsureSuccessStatusCode();
        await ReplacePredictionAsync();

        Func<Task> plan = PlanAsync;

        var error = await plan.Should().ThrowAsync<PostgresException>();
        error.Which.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        error.Which.MessageText.Should().Contain("Недостаточно независимых семейств");
    }

    private Task<HttpResponseMessage> LabelAsync(string answer, bool manual = false) =>
        Client.PostAsJsonAsync(Path + "/labels", new PairLabel(sampled, answer, Comment: "test", Manual: manual));

    private Task PlanAsync() =>
        db.Database.ExecuteSqlAsync($"""
            CALL recognition.plan_trial({algorithm},'music/youtube','same',1,now()+interval '1 day')
            """);

    private Task FinishAsync() =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.trials SET created_at=now()-interval '3 days',evaluate_at=now()-interval '1 day'
            WHERE algorithm={algorithm};
            UPDATE recognition.labels SET saved_at=now()-interval '2 days' WHERE prediction={sampled}
            """);

    private Task ReplacePredictionAsync() =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.predictions SET current=false WHERE id={sampled};
            INSERT INTO recognition.predictions(first_id,second_id,first_revision,second_revision,
                algorithm,scenario,outcome,confidence,reason)
            SELECT first_id,second_id,first_revision,second_revision,algorithm,scenario,outcome,0.99,reason
            FROM recognition.predictions WHERE id={sampled}
            """);
}
