using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services;
using Musx.Api.Services.Interfaces;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;
using Musx.Infrastructure.Recognition;
using Musx.Infrastructure.Tests.Recognition.Fixtures;
using Musx.Worker;
using NUnit.Framework;
using static Musx.Infrastructure.Persistence.Recognition.RecognitionSettings;

namespace Musx.Api.IntegrationTests.Recording;

[NonParallelizable]
public sealed class RecognitionPlaybackTests : AccountFixture
{
    private const string Scenario = "music/youtube";
    private const string Actions = "/admin/recognition/actions";
    private const int Seconds = 60;
    private AppDbContext db = null!;
    private CatalogStore store = null!;
    private AnalysisQueue queue = null!;
    private AnalysisProcessor processor = null!;
    private string tag = null!;
    private string original = null!;
    private string copy = null!;
    private string starter = null!;
    private Guid? trial;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IMusicCatalog>(provider => provider.GetRequiredService<MusicCatalog>());
    }

    [SetUp]
    public async Task SetUpCatalogAsync()
    {
        var connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES")!;
        db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
        store = new CatalogStore(db);
        queue = new AnalysisQueue(db);
        tag = Guid.NewGuid().ToString("N");
        original = "a" + tag[..10];
        copy = "b" + tag[..10];
        starter = "c" + tag[..10];
        trial = null;
        var decisions = new RecordingDecisions(db, store, new DecisionImporter(db, store));
        var writer = new PredictionWriter(db, store, decisions, new RecognitionControl(db, decisions), queue);
        processor = new AnalysisProcessor(new FingerprintStore(db, queue, store), writer,
            new AudioAnalyzer(EncodedProbe.Ffmpeg, EncodedProbe.Fpcalc));

        var card = new Publication(original, tag, "Artist", "music", Seconds * 1000, null, "Artist", "audio", 0, false);
        var alternative = card with { TrackId = copy, Title = tag + " Audio", Official = true };
        await store.ObserveAsync([new(card, Clock.Now, true), new(alternative, Clock.Now, true)], default);
        Resolver.Durations[original] = Resolver.Durations[copy] = TimeSpan.FromSeconds(Seconds);
        Resolver.Titles[original] = card.Title;
        Resolver.Titles[copy] = alternative.Title;
    }

    [TearDown]
    public async Task CloseCatalogAsync()
    {
        if (trial != null)
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE recognition.modes SET mode='observe',allowed=ARRAY[]::text[]
                    WHERE algorithm={Algorithm} AND scenario={Scenario};
                UPDATE recognition.trials SET current=false WHERE id={trial.Value}
                """);
        }

        var samples = await db.Database.SqlQuery<string>($"""
            SELECT track_id FROM recognition.families WHERE family LIKE {tag + "%"}
            """).ToArrayAsync();
        await store.CloseManyAsync([original, copy, starter, .. samples], Clock.Now.AddMinutes(1), default);
        await db.DisposeAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Activate_RechecksWorkerCopyAfterPreload_WhenAdminControlsRecognition(bool rollback)
    {
        var account = (await RegisterAsync()).Profile.UserId;
        await db.Database.ExecuteSqlAsync($"""INSERT INTO recognition.administrators(user_id) VALUES({account})""");
        var signal = await EncodedProbe.CreateAsync("mp3", Seconds);
        await ProcessAsync(original, signal);
        await ProcessAsync(copy, signal);
        var prediction = await db.Database.SqlQuery<string>($"""
            SELECT outcome AS "Value" FROM recognition.live
            WHERE first_id={original} AND second_id={copy} AND algorithm={Algorithm}
            """).SingleAsync();
        var observed = await SearchAsync();
        var start = await StartWaveAsync();

        // Сначала есть лишь прогноз. Допуск без ручного включения всё ещё не разрешает замену.
        trial = await RecordingTrial.PlanAsync(db, Algorithm, tag, account, "same", "same", 598);
        await RecordingTrial.FinishAsync(db, trial.Value);
        await db.Database.ExecuteSqlAsync($"""
            CALL recognition.record_regression({trial.Value},'synthetic playback test',0,0::bigint,true)
            """);
        await ProcessAsync(copy, signal);
        var before = await PreloadAsync(start);
        await CommandAsync(new RecordingAction("mode", Algorithm: Algorithm, Scenario: Scenario,
            Mode: "active", Allowed: ["same"], Reason: "synthetic playback test"));
        await ProcessAsync(copy, signal);
        var active = await SearchAsync();
        var prepared = await PreloadAsync(start);
        if (rollback)
            await RollbackAsync();

        var activation = new Activation(prepared.PreparationId, AdvanceCount: 1);
        using var response = await Client.PutAsJsonAsync($"/queue/current?revision={start.Revision}", activation);
        var after = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        prediction.Should().Be("same");
        observed.Items.Should().HaveCount(2);
        observed.Confirmed.Should().BeNull();
        before.Track.TrackId.Should().Be(original);
        active.Items.Should().ContainSingle().Which.TrackId.Should().Be(copy);
        active.Confirmed.Should().Equal(copy);
        active.Variants![copy].Should().ContainSingle().Which.TrackId.Should().Be(original);
        prepared.Track.TrackId.Should().Be(copy);
        if (rollback)
        {
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "queue_changed");
            after.Should().BeEquivalentTo(start, options => options.WithStrictOrdering());
            (await SearchAsync()).Items.Should().HaveCount(2);
        }
        else
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            after!.Current!.Track.TrackId.Should().Be(copy);
            after.Upcoming.Should().NotContain(item => item.Track.TrackId == original || item.Track.TrackId == copy);
        }
    }

    private async Task ProcessAsync(string id, byte[] signal)
    {
        var revision = (await queue.RevisionAsync(id, DateTimeOffset.MaxValue, default))!.Value;
        await queue.ScheduleAsync(revision, id, default);
        // В тестовой базе есть и задания из других сценариев. Ускоряем только нужную публикацию.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET queued_at='1700-01-01' WHERE revision={revision}
            """);
        var job = (await queue.ClaimAsync(default))!;
        job.Revision.Should().Be(revision);
        var audio = new IncomingAudio(revision, 0, "audio/mpeg", signal, Clock.Now + Lifetime);
        var more = await processor.RunAsync(job, audio, default);
        await queue.FinishAsync(job, more, default);
    }

    private async Task<SearchPage> SearchAsync()
    {
        Search.Results = [
            new(original, tag, "Artist", TimeSpan.FromSeconds(Seconds), "music"),
            new(copy, tag + " Audio", "Artist", TimeSpan.FromSeconds(Seconds), "music")
        ];
        using var response = await Client.PostAsJsonAsync("/search", new { query = tag });
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<SearchPage>())!;
    }

    private async Task<PlaybackQueue> StartWaveAsync()
    {
        Search.Results = [
            new(starter, "Start", "Other", TimeSpan.FromMinutes(3), "music"),
            new(original, tag, "Artist", TimeSpan.FromSeconds(Seconds), "music")
        ];
        using var response = await Client.PostAsJsonAsync("/preparations",
            new PrepareRequest(new Target("wave", MoodId: "focus")));
        response.EnsureSuccessStatusCode();
        var preparation = (await response.Content.ReadFromJsonAsync<Preparation>())!;
        using var activated = await ActivateAsync(preparation, 0);
        activated.EnsureSuccessStatusCode();
        var started = (await activated.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        started.Current!.Track.TrackId.Should().Be(starter);
        started.Upcoming.First().Track.TrackId.Should().Be(original);

        return started;
    }

    private async Task<Preparation> PreloadAsync(PlaybackQueue current)
    {
        var target = new Target("entry", EntryId: current.Upcoming.First().EntryId);
        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target, Preload: true));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private async Task CommandAsync(RecordingAction action)
    {
        using var response = await Client.PostAsJsonAsync(Actions, action);
        response.EnsureSuccessStatusCode();
    }

    private async Task RollbackAsync()
    {
        var page = await Client.GetFromJsonAsync<RecognitionDashboard>("/admin/recognition?history=true");
        var decision = page!.History.Single(item => item.Reversible && item.Action.Contains(original));

        await CommandAsync(new RecordingAction("rollback", Id: decision.Id, Reason: "synthetic rollback"));
    }
}
