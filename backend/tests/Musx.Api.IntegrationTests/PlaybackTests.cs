using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.Playback;
using Musx.Infrastructure.Providers.YouTube;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests;

public class PlaybackTests
{
    private const string Video = "11aucq-07hU";
    private const int Size = 2 * 1024 * 1024 + 33;
    private readonly Clock clock = new();
    private WebApplicationFactory<Program> app = null!;
    private HttpClient client = null!;
    private Cdn cdn = null!;

    [SetUp]
    public void Start()
    {
        cdn = new Cdn();
        clock.Now = DateTimeOffset.UtcNow;
        app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IYouTubeResolver>(new Resolver(clock, cdn));
                services.AddHttpClient("YouTubeAudio").ConfigurePrimaryHttpMessageHandler(() => cdn);
            }));
        client = app.CreateClient();
        NewSession();
    }

    private void NewSession() =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Guid.NewGuid().ToString("N"));

    [TearDown]
    public async Task Stop()
    {
        client.Dispose();
        await app.DisposeAsync();
    }

    private async Task<Preparation> Prepare()
    {
        using var response = await client.PostAsJsonAsync("/preparations", new PrepareRequest(new("track", Video)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private Task<HttpResponseMessage> Activate(Preparation prep, long revision) =>
        client.PutAsJsonAsync($"/queue/current?revision={revision}", new Activation(prep.PreparationId));

    [Test]
    public async Task PreparingAndReadingBytesDoNotCommitTheSelection()
    {
        var ready = await Prepare();
        Assert.That(ready.Media.Url, Does.Not.Contain("googlevideo"));
        Assert.That(ready.Status, Is.EqualTo("ready"));
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, ready.Media.Url));
        Assert.That(head.Content.Headers.ContentLength, Is.EqualTo(Size));
        Assert.That(cdn.Count, Is.Zero);
        var before = await client.GetFromJsonAsync<PlaybackQueue>("/queue");
        Assert.That(before!.Current, Is.Null);
        using var first = await Activate(ready, 0);
        var queue = await first.Content.ReadFromJsonAsync<PlaybackQueue>();
        Assert.That(queue!.Current!.Track.TrackId, Is.EqualTo(Video));
        Assert.That(queue.Revision, Is.EqualTo(1));
        using var duplicate = await Activate(ready, 1);
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using var cancel = await client.DeleteAsync($"/preparations/{ready.PreparationId}");
        Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        var second = await Prepare();
        using var stale = await Activate(second, 0);
        Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        var problem = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(problem.GetProperty("code").GetString(), Is.EqualTo("queue_changed"));
        using var current = await Activate(second, 1);
        Assert.That(current.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        NewSession();
        Assert.That((await client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.Revision, Is.Zero);
    }

    [Test]
    public async Task OnlyOwnerCanCommitOrCancelAndCancellationRevokesTheTicket()
    {
        var owner = client.DefaultRequestHeaders.Authorization;
        var prep = await Prepare();
        NewSession();
        var path = $"/preparations/{prep.PreparationId}";
        Assert.That((await Activate(prep, 0)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await client.DeleteAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        client.DefaultRequestHeaders.Authorization = owner;
        Assert.That((await client.DeleteAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await client.GetAsync(prep.Media.Url)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task ExpiryIsIndependentAfterActivation()
    {
        var active = await Prepare();
        var pending = await Prepare();
        await Activate(active, 0);
        clock.Now = pending.ExpiresAt;
        Assert.That((await Activate(pending, 1)).StatusCode, Is.EqualTo(HttpStatusCode.Gone));
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 1);
        Assert.That((await client.GetAsync(pending.Media.Url)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await client.GetAsync(active.Media.Url)).StatusCode, Is.EqualTo(HttpStatusCode.PartialContent));
        clock.Now = active.Media.ExpiresAt;
        Assert.That((await client.GetAsync(active.Media.Url)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [TestCase("bytes=0-1", 0, 1)]
    [TestCase("bytes=100000-100099", 100000, 100099)]
    [TestCase("bytes=2097182-", Size - 3, Size - 1)]
    [TestCase("bytes=2097182-99999999", Size - 3, Size - 1)]
    [TestCase("bytes=-10", Size - 10, Size - 1)]
    [TestCase(null, 0, Size - 1)]
    public async Task ReturnsExactBytesWithoutClientCredentials(string? range, int first, int last)
    {
        var prep = await Prepare();
        client.DefaultRequestHeaders.Authorization = null;
        if (range is not null) client.DefaultRequestHeaders.Range = RangeHeaderValue.Parse(range);
        using var response = await client.GetAsync(prep.Media.Url);
        var headers = response.Content.Headers;
        Assert.That(response.StatusCode, Is.EqualTo(range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent));
        Assert.That(response.Headers.AcceptRanges, Does.Contain("bytes"));
        Assert.That(headers.ContentRange?.ToString(), Is.EqualTo(range is null ? null : $"bytes {first}-{last}/{Size}"));
        Assert.That(headers.ContentLength, Is.EqualTo(last - first + 1));
        Assert.That(headers.ContentType!.MediaType, Is.EqualTo("audio/mp4"));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.That(bytes.Length, Is.EqualTo(last - first + 1));
        Assert.That(bytes[0], Is.EqualTo((byte)first));
        Assert.That(bytes[^1], Is.EqualTo((byte)last));
        Assert.That(cdn.Count, Is.EqualTo(range is null ? 2 : 1));
    }

    [Test]
    public async Task IndexedMediaSupportsTailOnlyAndCrossBoundaryRequests()
    {
        cdn.LongMix = true;
        var ready = await Prepare();
        var tail = Mp4SeekIndex.Create(Mp4SeekIndexTests.Prefix(), cdn.SizeBytes);
        Assert.That(ready.Media.SizeBytes, Is.EqualTo(cdn.SizeBytes + tail.Length));
        Assert.That(cdn.Count, Is.EqualTo(1));
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(null, 16);
        Assert.That(await client.GetByteArrayAsync(ready.Media.Url), Is.EqualTo(tail[^16..]));
        Assert.That(cdn.Count, Is.EqualTo(1));
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(cdn.SizeBytes - 1, cdn.SizeBytes + 7);
        var joint = await client.GetByteArrayAsync(ready.Media.Url);
        Assert.That(joint[0], Is.EqualTo((byte)(cdn.SizeBytes - 1)));
        Assert.That(joint[1..], Is.EqualTo(tail[..8]));
        Assert.That(cdn.Count, Is.EqualTo(2));
    }

    [TestCase("bytes=0-1,3-4")]
    [TestCase("bytes=-0")]
    [TestCase("bytes=9000000-")]
    [TestCase("x=5-9")]
    public async Task InvalidRangeNeverReachesTheProvider(string range)
    {
        var ready = await Prepare();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Range", range);
        using var response = await client.GetAsync(ready.Media.Url);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestedRangeNotSatisfiable));
        Assert.That(response.Content.Headers.ContentRange!.ToString(), Is.EqualTo($"bytes */{Size}"));
        Assert.That(cdn.Count, Is.Zero);
    }

    [Test]
    public async Task NoMediaWithoutTheCorrectTicketOrWithAnUnexpectedUpstreamResponse()
    {
        var ready = await Prepare();
        Assert.That((await client.GetAsync(ready.Media.Url + "bad")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(cdn.Count, Is.Zero);
        cdn.IgnoreRange = true;
        using var response = await client.GetAsync(ready.Media.Url);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }

    [Test]
    public async Task ValidatesSessionAndTrackBeforeResolving()
    {
        var invalid = new PrepareRequest(new("track", "https://example.org/"));
        Assert.That((await client.PostAsJsonAsync("/preparations", invalid)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        client.DefaultRequestHeaders.Authorization = null;
        Assert.That((await client.GetAsync("/queue")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Resolver(Clock time, Cdn cdn) : IYouTubeResolver
    {
        public Task<YouTubeAudio> ResolveAsync(string videoId, CancellationToken cancellationToken) =>
            Task.FromResult(new YouTubeAudio("Song", "Artist", TimeSpan.FromMinutes(cdn.LongMix ? 90 : 3),
                new Uri("https://example.googlevideo.com/audio"), cdn.SizeBytes, "Test", time.Now.AddHours(2)));
    }

    private sealed class Cdn : HttpMessageHandler
    {
        public bool IgnoreRange { get; set; }
        public bool LongMix { get; set; }
        public int SizeBytes => LongMix ? Mp4SeekIndexTests.Length : Size;
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            Assert.That(request.Headers.Authorization, Is.Null);
            if (IgnoreRange) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            var part = request.Headers.Range!.Ranges.Single();
            var from = (int)part.From!.Value;
            var to = (int)part.To!.Value;
            var data = new byte[to - from + 1];
            for (var i = 0; i < data.Length; i++) data[i] = (byte)(i + from);
            if (LongMix && from == 0) Mp4SeekIndexTests.Prefix().CopyTo(data, 0);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(data) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, SizeBytes);
            return Task.FromResult(response);
        }
    }
}
