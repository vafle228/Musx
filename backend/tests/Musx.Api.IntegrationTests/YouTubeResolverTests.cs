using System.Text.Json;
using Musx.Infrastructure.Providers.YouTube;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests;

public class YouTubeResolverTests
{
    private const string VideoId = "11aucq-07hU";
    private static readonly long Expiry = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
    private static readonly string AudioUrl = $"https://rr1.googlevideo.com/videoplayback?expire={Expiry}&id=abc";

    private static string Metadata(string url, long? filesize = 975326) => JsonSerializer.Serialize(new
    {
        id = VideoId,
        title = "Длинный сет",
        uploader = "Музыкант",
        duration = 7441.25,
        filesize,
        url,
        http_headers = new Dictionary<string, string> { ["User-Agent"] = "MusX test" }
    });

    [TestCase("11aucq-07hU", true)]
    [TestCase("jPQ2TD7DK1w", true)]
    [TestCase("1234567890_", true)]
    [TestCase("11aucq-07hU\n", false)]
    [TestCase("https://www.youtube.com/watch?v=11aucq-07hU", false)]
    [TestCase("11aucq&07hU", false)]
    [TestCase("11aucq-07hЯ", false)]
    [TestCase(null, false)]
    public void AcceptsOnlyVideoIds(string? input, bool expected) =>
        Assert.That(YouTubeResolver.IsValidId(input), Is.EqualTo(expected));

    [Test]
    public void ReadsSelectedFormatAndUsesUploaderWhenArtistIsMissing()
    {
        var audio = YouTubeResolver.ParseAudio(VideoId, Metadata(AudioUrl));
        Assert.That(audio, Is.EqualTo(new YouTubeAudio("Длинный сет", "Музыкант", TimeSpan.FromSeconds(7441.25),
            new Uri(AudioUrl), 975326, "MusX test", DateTimeOffset.FromUnixTimeSeconds(Expiry))));
    }

    [TestCase("http://rr1.googlevideo.com")]
    [TestCase("https://rr1.googlevideo.com.example.org")]
    [TestCase("https://not-googlevideo.com")]
    [TestCase("https://rr1.googlevideo.com:4443")]
    [TestCase("https://example.org@rr1.googlevideo.com")]
    public void RejectsUntrustedOrigins(string origin)
    {
        var output = Metadata($"{origin}/videoplayback?expire={Expiry}");
        Assert.Throws<YouTubeException>(() => YouTubeResolver.ParseAudio(VideoId, output));
    }

    [Test]
    public void RejectsExpiredUrlsUnknownSizesAndMismatchedVideos()
    {
        var expired = Metadata("https://rr1.googlevideo.com/videoplayback?expire=123");
        Assert.Throws<YouTubeException>(() => YouTubeResolver.ParseAudio(VideoId, expired));
        Assert.Throws<YouTubeException>(() => YouTubeResolver.ParseAudio(VideoId, Metadata(AudioUrl, null)));
        Assert.Throws<YouTubeException>(() => YouTubeResolver.ParseAudio("jPQ2TD7DK1w", Metadata(AudioUrl)));
    }

    [Test]
    public void MissingExecutableDoesNotExposeTheServerPath()
    {
        var resolver = new YouTubeResolver("musx-test-missing-yt-dlp");
        var exception = Assert.ThrowsAsync<YouTubeException>(() => resolver.ResolveAsync(VideoId, CancellationToken.None));
        Assert.That(exception!.Message, Does.Not.Contain("musx-test-missing"));
    }
}
