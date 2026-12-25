using AwesomeAssertions;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Providers.YouTube;

[TestFixture]
public sealed class YouTubeAlbumParserTests
{
    private const string PlaylistId = "PLabcdefghijklmnop";
    private const string Header = """ALBUM {"id":"PLabcdefghijklmnop","title":"Концерт","availability":"public"}""";
    private const string Song = """{"id":"11aucq-07hU","title":"Ёлка (мэшап)","channel":"dayblo","duration":159}""";

    [TestCase(PlaylistId, true)]
    [TestCase("PL6NdkXsPL07LBOz-XhgCJJGlI4jarMKzp", true)]
    [TestCase("OLAK5uy_aBcDeF-ghiJ_klMnOp", true)]
    [TestCase("PL123", false)]
    [TestCase("RDabcdefghijklmnop", false)]
    [TestCase("https://www.youtube.com/playlist?list=PLabcdefghijklmnop", false)]
    [TestCase("PLabcdefghijklmnop&v=11aucq-07hU", false)]
    [TestCase("PLabcdefghijklmnop\n", false)]
    public void IsAlbumId_ValidatesOnlySupportedPlaylistIds_BeforeLaunchingTheProvider(string id, bool valid)
    {
        YouTubeSearch.IsAlbumId(id).Should().Be(valid);
    }

    [Test]
    public void Parse_ReportsClosedVideos_WhenTheAlbumHasNoPlayableTracks()
    {
        var closed = new HashSet<string>();
        const string output = """
            {"id":"mx34audio01","availability":"unlisted"}
            {"id":"mx34audio02","availability":"private"}
            ALBUM {"id":"PLabcdefghijklmnop","title":"Концерт","availability":"public"}
            """;

        var parse = () => YouTubeAlbumParser.Parse(PlaylistId, output, closed);

        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.AudioUnavailable);
        closed.Should().BeEquivalentTo("mx34audio01", "mx34audio02");
    }

    [Test]
    public void Parse_PreservesOrderAndArtist_WhenSomeEntriesCannotPlay()
    {
        const string output = """
            {"id":"bad","title":"Incorrect","duration":200}
            {"id":"11aucq-07hU","title":"Private video","availability":"private","duration":199}
            {"id":"11aucq-07hU","title":"Ёлка (мэшап)","channel":"dayblo","duration":159}
            {"id":"11aucq-07hU","title":"Повтор","duration":159}
            {"id":"uhC9fC6YXfk","title":"Radio","live_status":"is_live","duration":200}
            {"id":"uhC9fC6YXfk","title":"Premiere","duration":null}
            {"id":"uhC9fC6YXfk","title":"DJ set","uploader":"DJ","duration":7210}
            ALBUM {"id":"PLabcdefghijklmnop","title":" Концерт ","availability":"public"}
            """;

        var album = YouTubeAlbumParser.Parse(PlaylistId, output);

        album.Name.Should().Be("Концерт");
        album.Tracks.Select(row => row.VideoId).Should().Equal("11aucq-07hU", "uhC9fC6YXfk");
        album.Tracks.Select(row => row.Artist).Should().Equal("dayblo", "DJ");
        album.Tracks.Select(row => row.Kind).Should().Equal("music", "mix");
    }

    [TestCase(Song, YouTubeErrorCode.InvalidResponse)]
    [TestCase(Header, YouTubeErrorCode.AudioUnavailable)]
    [TestCase("{\n" + Header, YouTubeErrorCode.InvalidResponse)]
    [TestCase(Song + "\n" + Header + "\n" + Header, YouTubeErrorCode.InvalidResponse)]
    [TestCase(Song + "\nALBUM {\"id\":\"unexpected\",\"title\":\"Album\"}", YouTubeErrorCode.InvalidResponse)]
    [TestCase(Song + "\nALBUM {\"id\":\"PLabcdefghijklmnop\",\"title\":\"Album\",\"availability\":\"unlisted\"}",
        YouTubeErrorCode.AudioUnavailable)]
    [TestCase(Song + "\nALBUM {\"id\":\"PLabcdefghijklmnop\",\"title\":\"Album\",\"playlist_count\":101}",
        YouTubeErrorCode.AlbumTooLong)]
    public void Parse_RejectsInvalidOrUnavailableAlbum_InsteadOfSavingPartialData(string output, YouTubeErrorCode code)
    {
        var parse = () => YouTubeAlbumParser.Parse(PlaylistId, output);

        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(code);
    }

    [Test]
    public void Parse_RejectsTooManyRows_EvenWhenVideosRepeat()
    {
        var output = string.Join('\n', Enumerable.Repeat(Song, 101).Append(Header));

        var parse = () => YouTubeAlbumParser.Parse(PlaylistId, output);

        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.AlbumTooLong);
    }
}
