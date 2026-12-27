using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services;
using Musx.Core.Catalog;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;
using Musx.Infrastructure.Providers;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Recognition;
using Musx.Infrastructure.Tests.Recognition.Fixtures;
using Musx.Tests.Fixtures;
using Musx.Worker;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Recording;

public sealed class FragmentRelayTests : TasteImportFixture
{
    private const string Secret = "synthetic-test-internal-worker-key";
    private static readonly Uri Endpoint = new("http://worker.test/");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private AppDbContext database = null!;
    private FragmentCdnHandler media = null!;
    private WorkerHandler worker = null!;
    private FragmentRelay relay = null!;
    private string first = null!;
    private string second = null!;
    private string yandex = null!;
    private RecognitionSettings settings = DefaultSettings();

    private static RecognitionSettings DefaultSettings() => new() { Youtube = true, Secret = Secret, Endpoint = Endpoint };

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        media = new FragmentCdnHandler(Cdn);
        worker = new WorkerHandler();
        services.AddSingleton(Options.Create(settings));
        services.AddSingleton(provider => relay = ActivatorUtilities.CreateInstance<FragmentRelay>(provider));
        services.AddHttpClient(FragmentRelay.ClientName).ConfigurePrimaryHttpMessageHandler(() => worker);
        services.AddHttpClient(AudioStreamClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => media);
    }

    [SetUp]
    public async Task SeedAsync()
    {
        var connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES");
        database = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options);
        first = Guid.NewGuid().ToString("N")[..11];
        second = Guid.NewGuid().ToString("N")[..11];
        yandex = $"ym:{Random.Shared.Next(1_000_000, int.MaxValue)}";
        Cdn.LongMix = true;

        await new CatalogStore(database).ObserveAsync(new[] { first, second, yandex }.Select(id =>
            new Observation(Card(id), Clock.Now.AddSeconds(-1), true)), default);
    }

    [TearDown]
    public async Task DisposeDatabaseAsync()
    {
        worker.Gate?.TrySetResult();
        settings = DefaultSettings();
        await new CatalogStore(database).CloseManyAsync([first, second, yandex], Clock.Now.AddMinutes(1), default);
        await database.DisposeAsync();
    }

    [Test]
    public async Task Media_SendsOnlyPublicContainerAndVersion_WhenOnlyOneConnectedSourcePermitsAnalysis()
    {
        await ConnectAsync();
        var forbidden = await GetPreparationAsync(Client, yandex);
        using var play = await ActivateAsync(forbidden, 0);
        play.EnsureSuccessStatusCode();
        using var fromYandex = new HttpRequestMessage(HttpMethod.Get, forbidden.Media.Url);
        fromYandex.Headers.Range = new RangeHeaderValue(0, 499_199);
        using var mp3 = await Client.SendAsync(fromYandex);
        mp3.EnsureSuccessStatusCode();
        var allowed = await GetPreparationAsync(Client, first);
        using var change = await ActivateAsync(allowed, 1);
        change.EnsureSuccessStatusCode();

        var bytes = await Client.GetByteArrayAsync(allowed.Media.Url);
        await WaitAsync(() => worker.Packets.Count > 0);

        var revision = await RevisionAsync(first);
        var packet = worker.Packets.Should().ContainSingle().Which;
        packet.Method.Should().Be(HttpMethod.Post);
        packet.Address.Should().Be(new Uri(Endpoint, $"fragments/{revision}/0?trackId={first}"));
        packet.Authorization.Should().Be("Bearer " + Secret);
        packet.Headers.Should().Equal("Authorization");
        packet.ContentHeaders.Should().OnlyContain(key => key == "Content-Type" || key == "Content-Length" || key == "Expires");
        packet.ContentType.Should().Be("audio/mp4");
        packet.Body.AsSpan(0, Mp4Fixture.Index).SequenceEqual(media.Mix.AsSpan(0, Mp4Fixture.Index)).Should().BeTrue();
        packet.Body.AsSpan(Mp4Fixture.Index).SequenceEqual(media.Mix.AsSpan(Mp4Fixture.FirstFragment)).Should().BeTrue();
        bytes.AsSpan(Mp4Fixture.Length).SequenceEqual(Mp4Fixture.ExpectedSeekIndex(false)).Should().BeTrue();
        (await mp3.Content.ReadAsByteArrayAsync()).Should().HaveCount(499_200);
        (await CoveredAsync(yandex)).Should().Be(0);
        media.Requests.Should().Be(3);
    }

    [Test]
    public async Task Media_RetainsPrefixWithoutBlockingOtherTracks_WhenPublicCardArrivesAfterPlayback()
    {
        var id = Guid.NewGuid().ToString("N")[..11];
        var observed = Clock.Now;
        var delayed = await GetPreparationAsync(Client, id);
        var known = await GetPreparationAsync(Client, second);
        var store = new CatalogStore(database);
        try
        {
            await Client.GetByteArrayAsync(delayed.Media.Url);
            await Client.GetByteArrayAsync(known.Media.Url);
            await WaitAsync(() => worker.Packets.Count > 0);
            worker.Packets.Should().ContainSingle().Which.Address.Query.Should().Be($"?trackId={second}");

            await store.ObserveAsync([new Observation(Card(id), observed, true)], default);
            Clock.Now += TimeSpan.FromSeconds(2);
            await WaitAsync(() => worker.Packets.Count > 1);

            var revision = await RevisionAsync(id);
            var packet = worker.Packets.Last();
            packet.Address.Should().Be(new Uri(Endpoint, $"fragments/{revision}/0?trackId={id}"));
            packet.Expires.Should().Be(observed + RecognitionSettings.Lifetime);
            packet.Body.AsSpan(0, Mp4Fixture.Index).SequenceEqual(media.Mix.AsSpan(0, Mp4Fixture.Index)).Should().BeTrue();
            packet.Body.AsSpan(Mp4Fixture.Index).SequenceEqual(media.Mix.AsSpan(Mp4Fixture.FirstFragment)).Should().BeTrue();
            media.Requests.Should().Be(4);
        }
        finally
        {
            await store.CloseAsync(id, Clock.Now.AddMinutes(1), default);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Media_DropsDeferredPrefix_WhenExpiredOrOnlyLaterRevisionIsPublic(bool expired)
    {
        var id = Guid.NewGuid().ToString("N")[..11];
        var observed = Clock.Now;
        var delayed = await GetPreparationAsync(Client, id);
        var known = await GetPreparationAsync(Client, second);
        var store = new CatalogStore(database);
        try
        {
            await Client.GetByteArrayAsync(delayed.Media.Url);
            await Client.GetByteArrayAsync(known.Media.Url);
            await WaitAsync(() => worker.Packets.Count > 0);

            var published = expired ? observed : observed.AddSeconds(1);
            await store.ObserveAsync([new Observation(Card(id), published, true)], default);
            Clock.Now += expired ? RecognitionSettings.Lifetime : TimeSpan.FromSeconds(2);
            await Client.GetByteArrayAsync(known.Media.Url);
            await WaitAsync(() => worker.Packets.Count > 1);

            worker.Packets.Should().OnlyContain(packet => packet.Address.Query == $"?trackId={second}");
            media.Requests.Should().Be(5);
        }
        finally
        {
            await store.CloseAsync(id, Clock.Now.AddMinutes(1), default);
        }
    }

    [Test]
    public async Task Media_ReservesSpaceForPublicTracks_WhenUnverifiedPlaybackFillsDeferredBuffer()
    {
        const int Reads = 10;
        Cdn.LongMix = false;
        var unknown = await GetPreparationAsync(Client, Guid.NewGuid().ToString("N")[..11]);
        var known = await GetPreparationAsync(Client, first);

        for (var index = 0; index < Reads; index++)
            await Client.GetByteArrayAsync(unknown.Media.Url);
        await Client.GetByteArrayAsync(known.Media.Url);
        await WaitAsync(() => worker.Packets.Count > 0);

        relay.Lost.Should().BePositive();
        worker.Packets.Should().ContainSingle().Which.Address.Query.Should().Be($"?trackId={first}");
        media.Requests.Should().Be(2 * (Reads + 1));
    }

    [Test]
    public async Task Media_SkipsUnverifiedIdsAndOldTickets_WhenAccessReopensUnderSameId()
    {
        var privateId = Guid.NewGuid().ToString("N")[..11];
        var unknown = await GetPreparationAsync(Client, privateId);
        var old = await GetPreparationAsync(Client, first);
        var store = new CatalogStore(database);
        await store.CloseAsync(first, Clock.Now.AddSeconds(1), default);
        await store.ObserveAsync([new Observation(Card(first), Clock.Now.AddSeconds(2), true)], default);
        Clock.Now += TimeSpan.FromSeconds(3);
        var fresh = await GetPreparationAsync(Client, first);

        await Client.GetByteArrayAsync(unknown.Media.Url);
        await Client.GetByteArrayAsync(old.Media.Url);
        await Client.GetByteArrayAsync(fresh.Media.Url);
        await WaitAsync(() => worker.Packets.Count > 0);

        var revision = await RevisionAsync(first);
        worker.Packets.Should().ContainSingle().Which.Address.AbsolutePath.Should().Be($"/fragments/{revision}/0");
        media.Requests.Should().Be(6);
    }

    [Test]
    public async Task Media_IgnoresHeadAndIndexOnlyRequests_WhenBrowserSeeksToEnd()
    {
        var track = await GetPreparationAsync(Client, first);
        using var head = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, track.Media.Url));
        head.EnsureSuccessStatusCode();
        using var tail = new HttpRequestMessage(HttpMethod.Get, track.Media.Url);
        tail.Headers.Range = new RangeHeaderValue(Mp4Fixture.Length, null);
        using var index = await Client.SendAsync(tail);
        var next = await GetPreparationAsync(Client, second);

        await Client.GetByteArrayAsync(next.Media.Url);
        await WaitAsync(() => worker.Packets.Count > 0);

        (await index.Content.ReadAsByteArrayAsync()).Should().Equal(Mp4Fixture.ExpectedSeekIndex(false));
        worker.Packets.Should().ContainSingle().Which.Address.Query.Should().Be($"?trackId={second}");
        media.Requests.Should().Be(3);
    }

    [Test]
    public async Task Media_DropsExpiredBytesAndAcceptsNextRead_WhenWorkerBlocksForSixtySeconds()
    {
        worker.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var track = await GetPreparationAsync(Client, first);
        await Client.GetByteArrayAsync(track.Media.Url);
        await WaitAsync(() => worker.Packets.Count == 1);
        var next = await GetPreparationAsync(Client, second);
        await Client.GetByteArrayAsync(next.Media.Url);

        Clock.Now += TimeSpan.FromSeconds(60);
        worker.Gate.SetResult();
        await WaitAsync(() => relay.Lost > 0);
        await Client.GetByteArrayAsync(next.Media.Url);
        await WaitAsync(() => worker.Packets.Count >= 2);

        worker.Packets.Select(packet => packet.Address.Query).Should().Equal($"?trackId={first}", $"?trackId={second}");
        media.Requests.Should().Be(5);
    }

    [Test]
    public async Task Media_ContinuesReadingAndSwitching_WhenRelayBufferIsFull()
    {
        Cdn.LongMix = false;
        worker.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var track = await GetPreparationAsync(Client, first);
        using var activation = await ActivateAsync(track, 0);
        activation.EnsureSuccessStatusCode();
        await Client.GetByteArrayAsync(track.Media.Url);
        await WaitAsync(() => worker.Packets.Count == 1);

        var reads = 0;
        while (relay.Lost == 0 && reads < 20)
        {
            var received = await Client.GetByteArrayAsync(track.Media.Url);
            received.Length.Should().Be(FakeCdnHandler.SongSize);
            reads++;
        }
        var next = await GetPreparationAsync(Client, second);
        using var change = await ActivateAsync(next, 1);
        change.EnsureSuccessStatusCode();

        relay.Lost.Should().BePositive();
        worker.Gate.Task.IsCompleted.Should().BeFalse();
        (await change.Content.ReadFromJsonAsync<PlaybackQueue>())!.Current!.Track.TrackId.Should().Be(second);
        (await CoveredAsync(first)).Should().Be(0);
        media.Requests.Should().Be(2 * (1 + reads));
        Clock.Now += TimeSpan.FromMinutes(1);
        worker.Gate.SetResult();
    }

    [Test]
    public async Task Media_LeavesSearchQueueAndConfirmedCopiesAvailable_WhenWorkerConnectionFails()
    {
        worker.Unavailable = true;
        Catalog.Snapshot = CatalogSnapshot.Create([(first, second, true)]);
        Catalog.Publications = [new Track(second, "Set", "Artist", "yt_" + second,
            [new Source("yt_" + second, 5_400_000)], "mix")];
        Search.Results = [new(first, "Set", "Artist", TimeSpan.FromMinutes(90), "mix")];
        var track = await GetPreparationAsync(Client, first);
        using var start = await ActivateAsync(track, 0);
        start.EnsureSuccessStatusCode();
        var bytes = await Client.GetByteArrayAsync(track.Media.Url);
        await WaitAsync(() => relay.Lost > 0);

        using var search = await Client.PostAsJsonAsync("/search", new { query = "Set" });
        search.EnsureSuccessStatusCode();
        var page = (await search.Content.ReadFromJsonAsync<SearchPage>())!;
        var next = await GetPreparationAsync(Client, second);
        using var change = await ActivateAsync(next, 1);
        change.EnsureSuccessStatusCode();
        var health = await Client.GetFromJsonAsync<HealthResponse>("/health");

        bytes.Length.Should().Be((int)track.Media.SizeBytes);
        page.Confirmed.Should().ContainSingle();
        page.Variants![first].Should().ContainSingle().Which.TrackId.Should().Be(second);
        health!.Status.Should().Be("ok");
        (await change.Content.ReadFromJsonAsync<PlaybackQueue>())!.Current!.Track.TrackId.Should().Be(second);
        (await CoveredAsync(first)).Should().Be(0);
        media.Requests.Should().Be(3);
    }

    [Test]
    public async Task Playback_SubstitutesConfirmedCopy_WhenWorkerAndOriginalAreUnavailable()
    {
        worker.Unavailable = true;
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);
        Resolver.Durations[second] = TimeSpan.FromSeconds(180);
        Catalog.Snapshot = CatalogSnapshot.Create([(first, second, true)]);
        Catalog.Publications = [new Track(second, "Song", "Artist", "yt_" + second,
            [new Source("yt_" + second, 180_000)], "music")];
        Search.Results = [new(first, "Song", "Artist", TimeSpan.FromSeconds(180), "music")];
        using var prepared = await Client.PostAsJsonAsync("/preparations",
            new PrepareRequest(new Target("wave", MoodId: "focus")));
        prepared.EnsureSuccessStatusCode();
        var ticket = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;

        var bytes = await Client.GetByteArrayAsync(ticket.Media.Url);
        await WaitAsync(() => relay.Lost > 0);
        using var response = await ActivateAsync(ticket, 0);
        response.EnsureSuccessStatusCode();

        bytes.AsSpan().SequenceEqual(media.Mix).Should().BeTrue();
        (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!.Current!.Track.TrackId.Should().Be(second);
        Resolver.RequestCount.Should().Be(2);
        media.Requests.Should().Be(1);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Playback_ReportsStartupAndSwitchTime_WhenMixIsForwardedInBackground(bool enabled)
    {
        settings = enabled
            ? new RecognitionSettings { Youtube = true, Yandex = true, Secret = Secret, Endpoint = Endpoint }
            : new RecognitionSettings();

        await using var application = CreateApplication();
        using var client = application.CreateClient();
        var starts = new List<double>();
        var switches = new List<double>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var signal = await EncodedProbe.CreateAsync("mp3", 130);
        var chunks = new AudioChunker("audio/mpeg", signal.Length).Append(0, signal);
        chunks.Count.Should().BeGreaterThan(1);
        var analysis = Task.CompletedTask;
        var concurrent = 0;
        const int Passes = 10;
        for (var i = 0; i <= Passes; i++)
        {
            if (i > 0 && !analysis.IsCompleted)
                concurrent++;

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Guid.NewGuid().ToString("N"));
            var start = await PlayAsync(client, first, 0);
            var change = await PlayAsync(client, second, 1);
            if (i == 0)
            {
                if (enabled)
                {
                    var queue = new AnalysisQueue(database);
                    var job = await ClaimAsync(queue, token);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    analysis = AnalyzeAsync(queue, job, chunks, started, token);
                    await Task.WhenAny(started.Task, analysis).WaitAsync(token);
                }

                continue;
            }

            starts.Add(start);
            switches.Add(change);
        }

        var requests = (Passes + 1) * 2;
        if (enabled)
        {
            await analysis;
            concurrent.Should().BePositive();
            (await CoveredAsync(yandex)).Should().BeInRange(129_900, 130_100);
            await WaitAsync(() => worker.Packets.Count >= requests);
        }

        worker.Packets.Should().HaveCount(enabled ? requests : 0);
        media.Requests.Should().Be(requests * 2);
        TestContext.Progress.WriteLine($"forward={enabled}, concurrent={concurrent}, starts {Report(starts)}, switches {Report(switches)}");
    }

    private async Task<AnalysisJob> ClaimAsync(AnalysisQueue queue, CancellationToken token)
    {
        var id = await RevisionAsync(yandex);
        await database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET queued_at='1800-01-01' WHERE revision={id}
            """, token);
        var job = (await queue.ClaimAsync(token))!;
        job.Revision.Should().Be(id);

        return job;
    }

    private async Task AnalyzeAsync(AnalysisQueue queue, AnalysisJob job, IReadOnlyList<AudioChunk> chunks,
        TaskCompletionSource started, CancellationToken token)
    {
        var store = new CatalogStore(database);
        var fingerprints = new FingerprintStore(database, queue, store);
        var decisions = new RecordingDecisions(database, store, new DecisionImporter(database, store));
        var control = new RecognitionControl(database, decisions);
        var writer = new PredictionWriter(database, store, decisions, control, queue);
        var analyzer = new AudioAnalyzer(EncodedProbe.Ffmpeg, EncodedProbe.Fpcalc);
        var processor = new AnalysisProcessor(fingerprints, writer, analyzer);
        foreach (var chunk in chunks)
        {
            var incoming = new IncomingAudio(job.Revision, chunk.StartMs, "audio/mpeg",
                chunk.Audio, Clock.Now + RecognitionSettings.Lifetime);
            await processor.RunAsync(job, incoming, token);
            started.TrySetResult();
        }

        await queue.FinishAsync(job, false, token);
    }

    private static async Task<double> PlayAsync(HttpClient client, string id, int revision)
    {
        var started = Stopwatch.GetTimestamp();
        var prepared = await GetPreparationAsync(client, id);
        var bytes = await client.GetByteArrayAsync(prepared.Media.Url);
        using var response = await client.PutAsJsonAsync($"/queue/current?revision={revision}",
            new Activation(prepared.PreparationId));
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        result.Current!.Track.TrackId.Should().Be(id);
        bytes.Length.Should().Be((int)prepared.Media.SizeBytes);

        return elapsed;
    }

    private static string Report(List<double> samples)
    {
        samples.Sort();
        var median = (samples[(samples.Count - 1) / 2] + samples[samples.Count / 2]) / 2;
        return $"n={samples.Count} median={median:F2} ms max={samples[^1]:F2} ms";
    }

    private static async Task<Preparation> GetPreparationAsync(HttpClient client, string id)
    {
        using var response = await client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("track", id)));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private Task<Guid> RevisionAsync(string id) => database.Database.SqlQuery<Guid>($"""
        SELECT revision AS "Value" FROM recognition.contents WHERE track_id={id}
        """).SingleAsync();

    private Task<long> CoveredAsync(string id) => database.Database.SqlQuery<long>($"""
        SELECT coalesce(c.covered_ms,0) AS "Value" FROM recognition.contents
        LEFT JOIN recognition.coverage c USING(revision) WHERE track_id={id}
        """).SingleAsync();

    private static Publication Card(string id) =>
        new(id, "Set", "Artist", "mix", 5_400_000, null, null, "audio", 0, true);
}
