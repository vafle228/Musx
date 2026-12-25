using System.Text.Json;
using AwesomeAssertions;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Providers.YouTube;

public class YouTubeAudioParserTests
{
    private const string VideoId = "11aucq-07hU";
    private const string AudioUrl = "https://rr1.googlevideo.com/videoplayback?expire=1800007200&id=abc";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);

    [TestCase("ERROR: [youtube] AAAAAAAAAAA: This video is unavailable", true)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Video unavailable. Video removed", true)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Private video. Sign in", true)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Requested format is not available.", true)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Unable to download webpage: timed out", false)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: HTTP Error 503: Service Unavailable", false)]
    [TestCase("WARNING: [youtube] AAAAAAAAAAA: Video unavailable", false)]
    public void IsAudioUnavailable_RecognizesOnlyExplicitRejections_ForVideoErrors(string line, bool expected)
    {
        // Act
        var unavailable = YouTubeAudioParser.IsAudioUnavailable(line);

        // Assert
        unavailable.Should().Be(expected);
    }

    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Private video. Sign in", true)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: This video has been removed by the uploader", true)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Video unavailable", false)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: Requested format is not available.", false)]
    [TestCase("ERROR: [youtube] AAAAAAAAAAA: This video is unavailable in your country", false)]
    public void IsClosed_RequiresExplicitRemovalOrPrivacy_WhenVideoIsUnavailable(string line, bool closed)
    {
        YouTubeAudioParser.IsClosed(line).Should().Be(closed);
    }

    [Test]
    public void Parse_UsesUploaderAsArtist_WhenArtistIsMissing()
    {
        // Arrange
        var json = CreateMetadata(AudioUrl);
        var expected = new AudioStream(
            Title: "Длинный сет",
            Artist: "Музыкант",
            Duration: TimeSpan.FromSeconds(7441.25),
            Url: new Uri(AudioUrl),
            SizeBytes: 975326,
            UserAgent: "MusX test",
            ExpiresAt: Now.AddHours(2),
            Channel: "Музыкант");

        // Act
        var audio = YouTubeAudioParser.Parse(VideoId, json, Now);

        // Assert
        audio.Should().Be(expected);
    }

    [TestCase("http://rr1.googlevideo.com")]
    [TestCase("https://rr1.googlevideo.com.example.org")]
    [TestCase("https://not-googlevideo.com")]
    [TestCase("https://rr1.googlevideo.com:4443")]
    [TestCase("https://example.org@rr1.googlevideo.com")]
    public void Parse_RejectsAudioStream_WhenOriginIsUntrusted(string origin)
    {
        // Arrange
        var json = CreateMetadata($"{origin}/videoplayback?expire=1800007200");

        // Act
        var parse = () => YouTubeAudioParser.Parse(VideoId, json, Now);

        // Assert
        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.InvalidAudioStream);
    }

    [TestCase("123")]
    [TestCase("1800000000")]
    [TestCase("253402300800")]
    [TestCase("")]
    public void Parse_RejectsLink_WhenExpiryIsInvalidOrPassed(string expiry)
    {
        // Arrange
        var json = CreateMetadata($"https://rr1.googlevideo.com/videoplayback?expire={expiry}");

        // Act
        var parse = () => YouTubeAudioParser.Parse(VideoId, json, Now);

        // Assert
        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.InvalidLink);
    }

    [Test]
    public void Parse_RejectsAudioStream_WhenUserAgentContainsLineBreaks()
    {
        // Arrange
        var json = CreateMetadata(AudioUrl, userAgent: "Invalid\r\nAgent");

        // Act
        var parse = () => YouTubeAudioParser.Parse(VideoId, json, Now);

        // Assert
        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.InvalidAudioStream);
    }

    [Test]
    public void Parse_RejectsAudioStream_WhenVideoIdDoesNotMatch()
    {
        // Arrange
        var json = CreateMetadata(AudioUrl);

        // Act
        var parse = () => YouTubeAudioParser.Parse("jPQ2TD7DK1w", json, Now);

        // Assert
        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.InvalidAudioStream);
    }

    [Test]
    public void Parse_RejectsResponse_WhenFileSizeIsNull()
    {
        // Arrange
        var json = CreateMetadata(AudioUrl, fileSize: null);

        // Act
        var parse = () => YouTubeAudioParser.Parse(VideoId, json, Now);

        // Assert
        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.InvalidResponse);
    }

    private static string CreateMetadata(string url, long? fileSize = 975326, string userAgent = "MusX test") =>
        JsonSerializer.Serialize(new
        {
            id = VideoId,
            title = "Длинный сет",
            uploader = "Музыкант",
            duration = 7441.25,
            filesize = fileSize,
            url,
            http_headers = new Dictionary<string, string> { ["User-Agent"] = userAgent }
        });
}
