using System.Text.Json;
using AwesomeAssertions;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Models;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Providers.YouTube;

public class YouTubeSearchParserTests
{
    [Test]
    public void Parse_ExcludesUnverifiedSeedAndUnlistedVideos_WhenRadioEchoesTheListenersLink()
    {
        const string output = """
            {"id":"mx34audio01","title":"Seed (Audio)","duration":180}
            {"id":"mx34audio02","title":"Private (Audio)","duration":180,"availability":"unlisted"}
            {"id":"mx34audio03","title":"Public (Audio)","duration":180,"availability":"public"}
            """;

        var tracks = YouTubeSearchParser.Parse("", output, "mx34audio01");

        tracks.Select(item => item.VideoId).Should().Equal("mx34audio03");
    }

    [Test]
    public void Parse_ReportsOnlyConfirmedClosures_WhenTheProviderOmitsTitles()
    {
        var closed = new HashSet<string>();
        const string output = """
            {"id":"mx34audio01","availability":"unlisted"}
            {"id":"mx34audio02","availability":"private"}
            {"id":"mx34audio03","availability":"needs_auth"}
            {"id":"mx34audio04","availability":"premium_only"}
            {"id":"bad","availability":"private"}
            {"id":"mx34audio05","title":"Sun (Audio)","duration":180}
            """;

        var tracks = YouTubeSearchParser.Parse("", output, closed: closed);

        closed.Should().BeEquivalentTo("mx34audio01", "mx34audio02");
        tracks.Should().ContainSingle().Which.VideoId.Should().Be("mx34audio05");
    }

    [Test]
    public void Parse_KeepsOrderAndDistinctUploads_WhenTitlesMatch()
    {
        // Arrange
        const string output = """
            {"id":"11aucq-07hU","title":"Ёлка, Династия, Хлопушки (мэшап)","channel":"dayblo","duration":159}
            {"id":"11aucq-07hU","title":"Повтор","channel":"dayblo","duration":159}
            {"id":"HRtRpt3iHgE","title":"Ёлка, Династия, Хлопушки (мэшап)","channel":"KIAN","duration":159}
            """;

        // Act
        var matches = YouTubeSearchParser.Parse("dayblo", output);

        // Assert
        matches.Select(item => item.VideoId).Should().Equal("11aucq-07hU", "HRtRpt3iHgE");
        matches[0].Should().Be(new YouTubeSearchResult(
            "11aucq-07hU", "Ёлка, Династия, Хлопушки (мэшап)", "dayblo", TimeSpan.FromSeconds(159), "music"));
    }

    [TestCase("Boris Brejcha at Grand Palais in Paris, France for Cercle", 8028, "Playing an exclusive DJ set", "mix")]
    [TestCase("Energized Gaming Music 2026", 9660, "", "mix")]
    [TestCase("DJ-сет с голосом ведущего", 3600, "", "mix")]
    [TestCase("Timeflies - Undress Rehearsal (Audio)", 215, "", "music")]
    [TestCase("ヴァンパイア", 179, "Provided to YouTube by The Orchard", "music")]
    [TestCase("Mili - world.execute(me); [FMV]", 213, "", "music")]
    [TestCase("Rammstein - Sonne [AMV]", 239, "", "music")]
    [TestCase("Rammstein - Sonne X Shanks vs Kidd [ AMV ] One Piece Episode 1112", 146, "", "uncertain")]
    [TestCase("Tal Wilkenfeld - Under The Sun (live on Lex Fridman Podcast)", 291, "", "uncertain")]
    [TestCase("Interstellar (Piano Cover)", 287, "", "music")]
    [TestCase("Виктор Цой - Группа крови", 291, "", "uncertain")]
    [TestCase("Joe Rogan Podcast Theme Music (Guitar)", 95, "", "uncertain")]
    [TestCase("Запись выступления", 7200, "Infiny Mix+ high-speed blender", "uncertain")]
    public void Parse_ReturnsExpectedKind_ForMusicAndAmbiguousVideos(
        string title, int duration, string description, string expectedKind)
    {
        // Arrange
        var output = JsonSerializer.Serialize(new { id = "Abcde_Fg-hi", title, duration, description });

        // Act
        var matches = YouTubeSearchParser.Parse("музыка", output);

        // Assert
        matches.Should().ContainSingle().Which.Kind.Should().Be(expectedKind);
    }

    [TestCase("Rick Rubin", "Rick Rubin: Legendary Music Producer | Lex Fridman Podcast #275")]
    [TestCase("Skrillex", "SKRILLEX - QUEST FOR FIRE Basement Set Reaction")]
    [TestCase("Кино", "Кукушка на гитаре — быстрый разбор")]
    [TestCase("Metallica", "Reacting to the official music video for One")]
    [TestCase("Rammstein", "Reaction to Sonne [AMV] One Piece Episode 1112")]
    [TestCase("Joe Rogan", "Reacting to Joe Rogan Podcast Theme Music (Guitar)")]
    [TestCase("One Piece", "One Piece Episode 1112")]
    [TestCase("Интервью с музыкантом", "Самая известная русская группа в мире прямо сейчас")]
    [TestCase("подкаст о музыке", "Animal Jazz – World Street Art and Russian Music")]
    [TestCase("Post Malone", "Joe Rogan Experience #1516 - Post Malone")]
    public void Parse_ExcludesSpeech_EvenWhenMusicIsMentioned(string query, string title)
    {
        // Arrange
        var output = JsonSerializer.Serialize(new { id = "Abcde_Fg-hi", title, duration = 3700 });

        // Act
        var matches = YouTubeSearchParser.Parse(query, output);

        // Assert
        matches.Should().BeEmpty();
    }

    [Test]
    public void Parse_PreservesFractionalDuration_WhenProviderReportsPartialSeconds()
    {
        // Arrange
        const string output = """
            {"id":"Abcde_Fg-hi","title":"Cover","duration":159.25}
            """;

        // Act
        var matches = YouTubeSearchParser.Parse("cover", output);

        // Assert
        matches.Should().ContainSingle().Which.Duration.Should().Be(TimeSpan.FromMilliseconds(159_250));
    }

    [Test]
    public void Parse_SkipsUnplayableEntries_AndKeepsRecordedLiveSet()
    {
        // Arrange
        const string output = """
            {"id":"rFZHOHl-L8A","title":"Lofi radio","live_status":"is_live","duration":5400}
            {"id":"Abcde_Fg-hi","title":"Premiere","live_status":"is_upcoming","duration":5400}
            {"id":"Abcde_Fg-hi","title":"Missing duration"}
            {"id":"Abcde_Fg-hi","title":"Missing duration","duration":null}
            {"id":"Abcde_Fg-hi","title":"Unknown","duration":0}
            {"id":"Abcde_Fg-hi","title":"Too long","duration":1e25}
            {"id":"bad","title":"Bad ID","duration":120}
            {"id":"Abcde_Fg-hi","title":" ","duration":120}
            {"id":"vqz8c4ZP3Wg","title":"Live set","live_status":"was_live","duration":8028}
            """;

        // Act
        var matches = YouTubeSearchParser.Parse("live", output);

        // Assert
        matches.Should().ContainSingle().Which.Duration.Should().Be(TimeSpan.FromSeconds(8028));
    }

    [Test]
    public void Parse_ReturnsEmptyResults_WhenOutputIsBlank()
    {
        var matches = YouTubeSearchParser.Parse("неизвестная песня", "\r\n");

        matches.Should().BeEmpty();
    }

    [Test]
    public void Parse_ReportsProviderError_WhenOutputIsCorrupt()
    {
        var parse = () => YouTubeSearchParser.Parse("музыка", "{");

        parse.Should().Throw<YouTubeException>().Which.Code.Should().Be(YouTubeErrorCode.InvalidResponse);
    }
}
