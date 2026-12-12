using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class HistoryControllerTests : AccountFixture
{
    private PlaySample FirstSample => new(0, VideoId, "yt_" + VideoId, Clock.Now, 0, 0);

    [Test]
    public async Task GetHistory_RestoresPlayback_AfterLoginOnAnotherApiHost()
    {
        var session = await RegisterAsync();
        var track = await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        using var saved = await RecordAsync(id, FirstSample);
        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var logout = await Client.DeleteAsync("/session");
        logout.EnsureSuccessStatusCode();
        using var revoked = await Client.GetAsync("/history");
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "unauthorized");

        // Новый хост не имеет доступа к очереди и кэшу первого плеера.
        await using var anotherHost = CreateApplication();
        using var client = anotherHost.CreateClient();
        var credentials = new Credentials { Email = session.Profile.Email, Password = Password };
        using var login = await client.PostAsJsonAsync("/session", credentials);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<Session>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var page = await client.GetFromJsonAsync<HistoryPage>("/history");

        var item = page!.Items.Should().ContainSingle().Which;
        item.PlayId.Should().Be(id);
        item.Track.Should().BeEquivalentTo(track.Track);
        item.SourceId.Should().Be(track.SourceId);
        item.StartedAt.Should().BeCloseTo(Clock.Now, TimeSpan.FromMicroseconds(1));
    }

    [Test]
    public async Task RecordPlayback_IsolatesAccounts_EvenForTheSamePlayId()
    {
        var first = await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        using var saved = await RecordAsync(id, FirstSample);
        saved.EnsureSuccessStatusCode();

        await RegisterAsync();
        (await GetHistoryAsync()).Items.Should().BeEmpty();
        using var foreignCursor = await Client.GetAsync($"/history?cursor={id:N}");
        using var foreignTrack = await RecordAsync(id, FirstSample);
        await PrepareAndActivateAsync();
        using var other = await RecordAsync(id, FirstSample with { PositionMs = 15000 });
        other.EnsureSuccessStatusCode();

        await AssertProblemAsync(foreignCursor, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(foreignTrack, HttpStatusCode.NotFound, "not_found");
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.PositionMs.Should().Be(15000);
        Authenticate(first.AccessToken);
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.PositionMs.Should().Be(0);
    }

    [Test]
    public async Task GetHistory_ReturnsEmptyPage_AfterActivationWithoutSound()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();

        var page = await GetHistoryAsync();

        page.Items.Should().BeEmpty();
        page.NextCursor.Should().BeNull();
    }

    [Test]
    public async Task RecordPlayback_IgnoresRetriesAndOlderSamples_AfterSeek()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var seek = FirstSample with { Sample = 1, ListenedMs = 3000, PositionMs = 95000 };

        using var first = await RecordAsync(id, seek);
        using var retry = await RecordAsync(id, seek);
        using var late = await RecordAsync(id, FirstSample);

        first.EnsureSuccessStatusCode();
        retry.EnsureSuccessStatusCode();
        late.EnsureSuccessStatusCode();
        var item = (await GetHistoryAsync()).Items.Should().ContainSingle().Which;
        item.ListenedMs.Should().Be(3000);
        item.PositionMs.Should().Be(95000);
    }

    [Test]
    public async Task RecordPlayback_RejectsContradictions_ForAnExistingPlayId()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var sample = FirstSample with { ListenedMs = 10 };
        using var saved = await RecordAsync(id, sample);
        saved.EnsureSuccessStatusCode();

        using var duplicate = await RecordAsync(id, sample with { PositionMs = 15 });
        using var decrease = await RecordAsync(id, sample with { Sample = 2, ListenedMs = 5 });
        using var changedStart = await RecordAsync(id, sample with { StartedAt = Clock.Now.AddSeconds(1) });
        using var changedTrack = await RecordAsync(id, sample with { TrackId = "jPQ2TD7DK1w", SourceId = "yt_jPQ2TD7DK1w" });

        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "sample_conflict");
        await AssertProblemAsync(decrease, HttpStatusCode.Conflict, "sample_conflict");
        await AssertProblemAsync(changedStart, HttpStatusCode.Conflict, "sample_conflict");
        await AssertProblemAsync(changedTrack, HttpStatusCode.Conflict, "sample_conflict");
    }

    [Test]
    public async Task RecordPlayback_KeepsNewestSample_WhenUpdatesRace()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();

        var writes = Enumerable.Range(0, 6)
            .Select(i => RecordAsync(id, FirstSample with { Sample = i, ListenedMs = i * 1000 }));
        var responses = await Task.WhenAll(writes);

        foreach (var response in responses)
        {
            using (response)
                response.EnsureSuccessStatusCode();
        }

        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.ListenedMs.Should().Be(5000);
    }

    [Test]
    public async Task GetHistory_PagesRepeatedTracks_WhenStartTimesMatchAndNewRowsArrive()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        using var first = await RecordAsync(ids[0], FirstSample);
        using var second = await RecordAsync(ids[1], FirstSample);
        first.EnsureSuccessStatusCode();
        second.EnsureSuccessStatusCode();

        var page = await GetHistoryAsync("?limit=1");
        page.NextCursor.Should().NotBeNullOrEmpty();
        using var latest = await RecordAsync(Guid.NewGuid(), FirstSample with { StartedAt = Clock.Now.AddSeconds(5) });
        latest.EnsureSuccessStatusCode();
        var rest = await GetHistoryAsync($"?limit=1&cursor={page.NextCursor}");

        page.Items.Concat(rest.Items).Select(item => item.PlayId).Should().BeEquivalentTo(ids);
        rest.NextCursor.Should().BeNull();
        (await GetHistoryAsync()).Items.First().StartedAt.Should().BeAfter(Clock.Now);
    }

    [Test]
    public async Task RecordPlayback_RejectsBadData_BeforeSaving()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();

        using var negative = await RecordAsync(Guid.NewGuid(), FirstSample with { ListenedMs = -1 });
        using var negativeSample = await RecordAsync(Guid.NewGuid(), FirstSample with { Sample = -1 });
        using var source = await RecordAsync(Guid.NewGuid(), FirstSample with { SourceId = "other" });
        using var incomplete = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", new { trackId = VideoId });

        await AssertProblemAsync(negative, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(negativeSample, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(source, HttpStatusCode.UnprocessableEntity, "invalid_source");
        await AssertProblemAsync(incomplete, HttpStatusCode.BadRequest, "invalid");
        (await GetHistoryAsync()).Items.Should().BeEmpty();
    }

    [TestCase("?limit=0")]
    [TestCase("?limit=101")]
    [TestCase("?cursor=")]
    [TestCase("?cursor=broken")]
    public async Task GetHistory_RejectsInvalidPagination_ForSignedInListener(string query)
    {
        await RegisterAsync();

        using var response = await Client.GetAsync("/history" + query);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    private Task<HttpResponseMessage> RecordAsync(Guid id, PlaySample sample) =>
        Client.PutAsJsonAsync($"/history/{id}", sample);

    private async Task<HistoryPage> GetHistoryAsync(string query = "") =>
        (await Client.GetFromJsonAsync<HistoryPage>("/history" + query))!;
}
