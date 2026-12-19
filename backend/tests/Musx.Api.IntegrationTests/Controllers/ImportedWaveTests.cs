using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Yandex.Models;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class ImportedWaveTests : TasteImportFixture
{
    private const string YouTubeCopy = "copy0000001";

    [Test]
    public async Task StartWave_UsesTheImportedFavorite_WhenOnlyLikesWereSelected()
    {
        await ConnectAsync();
        var song = Music.SearchResults[0];
        Music.ImportPages["likes"] = new([new(song.Id, song.Title, [song])]);
        await ImportAsync(new { likes = true });

        var entries = await StartWaveAsync();

        Music.SeedId.Should().Be(song.Id);
        entries.Single(entry => entry.Track.TrackId == "ym:" + song.Id).Category.Should().Be(WaveCategories.Favorite);
    }

    [TestCase("playlists")]
    [TestCase("albums")]
    public async Task StartWave_UsesTheArtistButKeepsTheSongNew_WhenOnlyAListWasImported(string category)
    {
        await ConnectAsync();
        var song = Music.SearchResults[0];
        Music.ImportPages[category] = new([new("123", "Список", [song])]);
        Search.Results = [new(YouTubeCopy, song.Title, song.Artist, song.Duration, TrackKinds.Music)];
        await ImportAsync(new { playlists = category == "playlists", albums = category == "albums" });

        var entries = await StartWaveAsync();

        Music.SeedId.Should().Be(song.Id);
        Search.Query.Should().Be(song.Artist);
        entries.Single(entry => entry.Track.TrackId == YouTubeCopy).Category.Should().Be(WaveCategories.New);
    }

    [TestCase(1, WaveCategories.New)]
    [TestCase(3, WaveCategories.Familiar)]
    public async Task StartWave_CountsDaysWithoutProtectingTheSong_WhenOnlyHistoryDatesAreKnown(int days, string category)
    {
        await ConnectAsync();
        var song = Music.SearchResults[0];
        var events = Enumerable.Range(1, days)
            .Select(day => new YandexImportItem($"day{day}", song.Title, [song], Clock.Now.AddDays(-day))).ToArray();
        Music.ImportPages["history"] = new(events);
        await ImportAsync(new { history = true });

        var entries = await StartWaveAsync();

        Music.SeedId.Should().Be(song.Id);
        entries.Single(entry => entry.Track.TrackId == "ym:" + song.Id).Category.Should().Be(category);
    }

    [Test]
    public async Task StartWave_ProtectsTheRecentRecording_WhenHistoryIncludesListeningTime()
    {
        await ConnectAsync();
        var song = Music.SearchResults[0];
        Music.ImportPages["history"] = new([new("play", song.Title, [song], Clock.Now.AddMinutes(-5), 120_000)]);
        await ImportAsync(new { history = true });

        var entries = await StartWaveAsync();

        Music.Query.Should().NotBeNullOrEmpty();
        entries.Should().NotContain(entry => entry.Track.TrackId == "ym:" + song.Id);
        entries.Should().Contain(entry => entry.Track.TrackId == "ym:57");
    }

    [Test]
    public async Task StartWave_ForgetsExternalHistory_AfterDeletingTheImport()
    {
        await ConnectAsync();
        var song = Music.SearchResults[0];
        Music.ImportPages["history"] = new(Enumerable.Range(1, 3)
            .Select(day => new YandexImportItem($"day{day}", song.Title, [song], Clock.Now.AddDays(-day))).ToArray());
        await ImportAsync(new { history = true });
        using var removed = await Client.DeleteAsync(Path);
        removed.EnsureSuccessStatusCode();

        var entries = await StartWaveAsync();

        Music.SeedId.Should().BeNull();
        entries.Single(entry => entry.Track.TrackId == "ym:" + song.Id).Category.Should().Be(WaveCategories.New);
    }

    [Test]
    public async Task StartWave_FindsTheFavoriteOnYouTube_AfterDisconnectingYandex()
    {
        await ConnectAsync();
        var song = Music.SearchResults[0];
        Music.ImportPages["likes"] = new([new(song.Id, song.Title, [song])]);
        await ImportAsync(new { likes = true });
        using var disconnected = await Client.DeleteAsync(Connection);
        disconnected.EnsureSuccessStatusCode();
        Search.Results = [new(YouTubeCopy, song.Title, song.Artist, song.Duration, TrackKinds.Music)];

        var entries = await StartWaveAsync();

        Search.Query.Should().Be(song.Artist);
        entries.Should().NotContain(entry => entry.Track.TrackId.StartsWith("ym:"));
        entries.Single(entry => entry.Track.TrackId == YouTubeCopy).Category.Should().Be(WaveCategories.Favorite);
    }

    private async Task<Entry[]> StartWaveAsync()
    {
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        using var prepared = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("wave")));
        prepared.EnsureSuccessStatusCode();
        var ready = await prepared.Content.ReadFromJsonAsync<Preparation>();
        using var activated = await ActivateAsync(ready!, queue!.Revision);
        activated.EnsureSuccessStatusCode();
        var started = (await activated.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        return [started.Current!, .. started.Upcoming];
    }
}
