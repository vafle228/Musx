using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using NUnit.Framework;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class WaveAccountTests : AccountFixture
{
    // Не входит в стартовую пятёрку. Без учёта истории первой эта песня не станет.
    private const string FavoriteId = "0QfZTKO-cpw";

    [Test]
    public async Task StartWave_AvoidsImmediateRepeat_AfterRestart()
    {
        var session = await RegisterAndListenAsync();
        await using var host = CreateApplication();
        using var client = CreateClient(host, session);

        var wave = await StartWaveAsync(client);

        wave.Current!.Track.TrackId.Should().NotBe(FavoriteId);
        wave.Previous!.Track.TrackId.Should().Be(FavoriteId);
    }

    [Test]
    public async Task StartWave_PrefersTheListenedSong_OnAnotherApiHost()
    {
        var session = await RegisterAndListenAsync();
        await PlayOtherTracksAsync(Client);
        await using var host = CreateApplication();
        using var client = CreateClient(host, session);

        var history = await client.GetFromJsonAsync<HistoryPage>("/history");
        var wave = await StartWaveAsync(client);

        history!.Items.Should().ContainSingle().Which.Track.Kind.Should().Be(TrackKinds.Music);
        wave.WaveActive.Should().BeTrue();
        wave.Current!.Track.TrackId.Should().Be(FavoriteId);
        wave.Current.Origin.Should().Be("wave");
        wave.Upcoming.Should().NotContain(entry => entry.Track.TrackId == FavoriteId);
    }

    [Test]
    public async Task StartWave_PrefersTenMinutesOfALongMix_WhenHistoryHasNoTrackKind()
    {
        var session = await RegisterAndListenAsync();
        await using var host = CreateApplication();
        using var client = CreateClient(host, session);
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        const string MixId = "legacyMix01";
        const int Listened = 600_000;
        var mix = new Listening
        {
            UserId = session.Profile.UserId,
            PlayId = Guid.NewGuid(),
            TrackId = MixId,
            SourceId = "yt_" + MixId,
            Title = "Evening DJ set",
            Artist = "DJ",
            Kind = TrackKinds.Uncertain,
            DurationMs = 7_200_000,
            StartedAt = Clock.Now.AddMilliseconds(-Listened)
        };
        mix.TryUpdate(0, Listened, Listened);
        database.Listenings.Add(mix);
        await database.SaveChangesAsync();

        var wave = await StartWaveAsync(client);

        wave.Current!.Track.TrackId.Should().Be(MixId);
        wave.Current.Track.Kind.Should().Be(TrackKinds.Mix);
    }

    [Test]
    public async Task ReduceSimilar_PreservesPlaylist_WhenStartingOnAnotherHost()
    {
        var session = await RegisterAndListenAsync();
        await ReduceSimilarAsync();
        await using var host = CreateApplication();
        using var client = CreateClient(host, session);
        var playlist = await StartAsync(client, new Target("list", ListId: "youtube"));

        var feedback = await ReduceSimilarAsync(client, playlist);

        feedback.Queue.Upcoming.Should().BeEquivalentTo(playlist.Upcoming, options => options.WithStrictOrdering());
        feedback.Queue.Upcoming.Should().NotContain(entry => entry.Track.TrackId == FavoriteId);
    }

    [Test]
    public async Task ReduceSimilar_ExcludesTheSongAcrossHosts_UntilTheListenerUndoesFeedback()
    {
        var session = await RegisterAndListenAsync();
        var feedbackId = await ReduceSimilarAsync();
        await PlayOtherTracksAsync(Client);
        await using var host = CreateApplication();
        using var client = CreateClient(host, session);

        var wave = await StartWaveAsync(client);
        using var undo = await client.DeleteAsync($"/queue/feedback/{feedbackId}?revision={wave.Revision}");
        undo.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterUndo = await undo.Content.ReadFromJsonAsync<PlaybackQueue>();
        await using var nextHost = CreateApplication();
        using var nextClient = CreateClient(nextHost, session);
        var restored = await StartWaveAsync(nextClient);

        wave.Current!.Track.TrackId.Should().NotBe(FavoriteId);
        wave.Upcoming.Should().NotContain(entry => entry.Track.TrackId == FavoriteId);
        afterUndo!.Current!.EntryId.Should().Be(wave.Current.EntryId);
        restored.Current!.Track.TrackId.Should().Be(FavoriteId);
    }

    [Test]
    public async Task UndoFeedback_ReturnsNotFound_ForAnotherListenerWithTheSameHistory()
    {
        var owner = await RegisterAndListenAsync();
        var feedbackId = await ReduceSimilarAsync();
        await PlayOtherTracksAsync(Client);
        var other = await RegisterAndListenAsync();
        await PlayOtherTracksAsync(Client);
        await using var host = CreateApplication();
        using var otherClient = CreateClient(host, other);
        using var ownerClient = CreateClient(host, owner);

        var otherQueue = (await otherClient.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        using var foreignUndo = await otherClient.DeleteAsync($"/queue/feedback/{feedbackId}?revision={otherQueue.Revision}");
        var otherWave = await StartWaveAsync(otherClient);
        var ownerWave = await StartWaveAsync(ownerClient);

        await AssertProblemAsync(foreignUndo, HttpStatusCode.NotFound, "not_found");
        otherWave.Current!.Track.TrackId.Should().Be(FavoriteId);
        ownerWave.Current!.Track.TrackId.Should().NotBe(FavoriteId);
        ownerWave.Upcoming.Should().NotContain(entry => entry.Track.TrackId == FavoriteId);
    }

    private async Task<Session> RegisterAndListenAsync()
    {
        // Отличаем запись от остальных треков с одинаковыми тестовыми метаданными.
        Resolver.Titles[FavoriteId] = "Favorite";
        var session = await RegisterAsync();
        var request = new PrepareRequest(new Target("track", FavoriteId));
        using var prepared = await Client.PostAsJsonAsync("/preparations", request);
        prepared.EnsureSuccessStatusCode();
        var ready = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        using var activation = await ActivateAsync(ready, 0);
        activation.EnsureSuccessStatusCode();

        const int Listened = 34_284;
        var sample = new PlaySample(0, FavoriteId, ready.SourceId, Clock.Now.AddMilliseconds(-Listened), Listened, Listened);
        using var saved = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);
        saved.EnsureSuccessStatusCode();

        return session;
    }

    private async Task<Guid> ReduceSimilarAsync()
    {
        var queue = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        return (await ReduceSimilarAsync(Client, queue)).FeedbackId;
    }

    private static async Task<Feedback> ReduceSimilarAsync(HttpClient client, PlaybackQueue queue)
    {
        var request = new FeedbackRequest(queue.Current!.EntryId, "less_like_this");
        using var response = await client.PostAsJsonAsync($"/queue/feedback?revision={queue.Revision}", request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        return (await response.Content.ReadFromJsonAsync<Feedback>())!;
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> host, Session session)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }

    private static Task<PlaybackQueue> StartWaveAsync(HttpClient client) => StartAsync(client, new Target("wave"));

    private static async Task PlayOtherTracksAsync(HttpClient client)
    {
        // Старт волны избегает трёх недавних записей, теперь и после перезапуска API.
        // Убираем любимую песню из этого окна, чтобы проверить именно влияние истории и оценки.
        foreach (var id in new[] { "otherSong01", "otherSong02", "otherSong03" })
            await StartAsync(client, new Target("track", id));
    }

    private static async Task<PlaybackQueue> StartAsync(HttpClient client, Target target)
    {
        var queue = (await client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        var request = new PrepareRequest(target);
        using var prepared = await client.PostAsJsonAsync("/preparations", request);
        prepared.EnsureSuccessStatusCode();
        var ready = await prepared.Content.ReadFromJsonAsync<Preparation>();

        using var response = await client.PutAsJsonAsync(
            $"/queue/current?revision={queue.Revision}", new Activation(ready!.PreparationId));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }
}
