using AwesomeAssertions;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Providers.YouTube;

public class YouTubeResolverTests
{
    private const string VideoId = "11aucq-07hU";
    private const string MissingExecutable = "musx-test-missing-yt-dlp";

    [TestCase(VideoId, true)]
    [TestCase("jPQ2TD7DK1w", true)]
    [TestCase("1234567890_", true)]
    [TestCase("11aucq-07hU\n", false)]
    [TestCase("https://www.youtube.com/watch?v=11aucq-07hU", false)]
    [TestCase("11aucq&07hU", false)]
    [TestCase("11aucq-07hЯ", false)]
    [TestCase(null, false)]
    public void IsValidId_ReturnsExpectedResult_ForYouTubeIdFormat(string? input, bool expected)
    {
        // Act
        var valid = YouTubeResolver.IsValidId(input);

        // Assert
        valid.Should().Be(expected);
    }

    [Test]
    public async Task ResolveAsync_RejectsInvalidId_BeforeStartingProcess()
    {
        // Arrange
        var resolver = new YouTubeResolver(MissingExecutable, TimeProvider.System);

        // Act
        var resolve = () => resolver.ResolveAsync("invalid", CancellationToken.None);

        // Assert
        var error = await resolve.Should().ThrowAsync<YouTubeException>();
        error.Which.Code.Should().Be(YouTubeErrorCode.InvalidVideoId);
    }

    [Test]
    public async Task ResolveAsync_PropagatesCancellation_BeforeStartingProcess()
    {
        // Arrange
        var resolver = new YouTubeResolver(MissingExecutable, TimeProvider.System);
        var cancellation = new CancellationToken(canceled: true);

        // Act
        var resolve = () => resolver.ResolveAsync(VideoId, cancellation);

        // Assert
        var error = await resolve.Should().ThrowAsync<OperationCanceledException>();
        error.Which.CancellationToken.Should().Be(cancellation);
    }

    [Test]
    public async Task ResolveAsync_HidesServerPath_WhenExecutableIsMissing()
    {
        // Arrange
        var resolver = new YouTubeResolver(MissingExecutable, TimeProvider.System);

        // Act
        var resolve = () => resolver.ResolveAsync(VideoId, CancellationToken.None);

        // Assert
        var error = await resolve.Should().ThrowAsync<YouTubeException>();
        error.Which.Code.Should().Be(YouTubeErrorCode.StartFailed);
        error.Which.Message.Should().NotContain(MissingExecutable);
    }
}
