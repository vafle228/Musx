using AwesomeAssertions;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Providers.YouTube;

public class YouTubeSearchTests
{
    private const string MissingExecutable = "musx-test-missing-yt-dlp";

    [Test]
    public async Task SearchAsync_StopsBeforeLaunchingProcess_WhenAlreadyCancelled()
    {
        // Arrange
        var search = new YouTubeSearch(MissingExecutable);
        var token = new CancellationToken(canceled: true);

        // Act
        var run = () => search.SearchAsync("Кино", 20, token);

        // Assert
        var error = await run.Should().ThrowAsync<OperationCanceledException>();
        error.Which.CancellationToken.Should().Be(token);
    }

    [Test]
    public async Task SearchAsync_ReportsStartFailure_WhenExecutableIsMissing()
    {
        // Arrange
        var search = new YouTubeSearch(MissingExecutable);

        // Act
        var run = () => search.SearchAsync("Кино", 20, CancellationToken.None);

        // Assert
        var error = await run.Should().ThrowAsync<YouTubeException>();
        error.Which.Code.Should().Be(YouTubeErrorCode.StartFailed);
    }
}
