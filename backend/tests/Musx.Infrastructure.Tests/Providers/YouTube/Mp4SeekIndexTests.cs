using AwesomeAssertions;
using NUnit.Framework;
using Musx.Tests.Fixtures;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Infrastructure.Tests.Providers.YouTube;

public class Mp4SeekIndexTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Create_PreservesTimestampsAndOffsets_ForBothSegmentIndexVersions(bool wide)
    {
        // Arrange
        var prefix = Mp4Fixture.Prefix(wide);
        var fileSize = Mp4Fixture.FileSize(wide);
        var expected = Mp4Fixture.ExpectedSeekIndex(wide);

        // Act
        var index = Mp4SeekIndex.Create(prefix, fileSize);

        // Assert
        index.Should().Equal(expected);
    }

    [Test]
    public void Create_ReturnsEmptyIndex_WhenPrefixIsTruncated()
    {
        // Arrange
        var prefix = Mp4Fixture.Prefix();

        // Act
        var indexes = Enumerable.Range(0, prefix.Length)
            .Select(length => Mp4SeekIndex.Create(prefix.AsSpan(0, length), Mp4Fixture.Length))
            .ToArray();

        // Assert
        indexes.Should().OnlyContain(index => index.Length == 0);
    }

    [TestCase(Mp4Fixture.Length - 1)]
    [TestCase(Mp4Fixture.Length + 1)]
    public void Create_ReturnsEmptyIndex_WhenFragmentsDoNotMatchFileSize(int fileSize)
    {
        // Arrange
        var prefix = Mp4Fixture.Prefix();

        // Act
        var index = Mp4SeekIndex.Create(prefix, fileSize);

        // Assert
        index.Should().BeEmpty();
    }

    [TestCase(Mp4Fixture.FileType)]
    [TestCase(Mp4Fixture.Movie)]
    [TestCase(Mp4Fixture.Index)]
    [TestCase(Mp4Fixture.Version)]
    [TestCase(Mp4Fixture.FirstOffset)]
    [TestCase(Mp4Fixture.ReferenceCount)]
    [TestCase(Mp4Fixture.FirstReference)]
    [TestCase(Mp4Fixture.FragmentType)]
    public void Create_ReturnsEmptyIndex_WhenFieldIsCorrupt(int fieldOffset)
    {
        // Arrange
        var prefix = Mp4Fixture.Prefix();
        prefix[fieldOffset] = byte.MaxValue;

        // Act
        var index = Mp4SeekIndex.Create(prefix, Mp4Fixture.Length);

        // Assert
        index.Should().BeEmpty();
    }

    [Test]
    public void Create_ReturnsEmptyIndex_WhenTimestampOverflows()
    {
        // Arrange
        var prefix = Mp4Fixture.Prefix(wide: true, timestamp: ulong.MaxValue);
        var fileSize = Mp4Fixture.FileSize(wide: true);

        // Act
        var index = Mp4SeekIndex.Create(prefix, fileSize);

        // Assert
        index.Should().BeEmpty();
    }
}
