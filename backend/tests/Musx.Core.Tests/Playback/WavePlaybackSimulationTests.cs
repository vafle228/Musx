using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Playback;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WavePlaybackSimulationTests
{
    private const int Runs = 10;
    private const int Plays = 200;
    private const int Ahead = 5;
    private const int FavoriteCount = 60;
    private const int LibraryCount = FavoriteCount + 80;
    private const int DurationMs = 180_000;
    private static readonly WaveCandidate[] Library = Enumerable.Range(0, LibraryCount).SelectMany(Copies).ToArray();
    private static readonly string[] Likes = Enumerable.Range(0, FavoriteCount).Select(i => $"ym:{i}").ToArray();

    [TestCase(WaveModes.Familiar, 50, 30, 20)]
    [TestCase(WaveModes.Balanced, 20, 20, 60)]
    [TestCase(WaveModes.Discovery, 10, 10, 80)]
    public void Pick_ProtectsBothCopies_WhenSkipsSeeksAndDelayedReportsOverlap(
        string mode, int favorite, int familiar, int fresh)
    {
        var series = Enumerable.Range(0, Runs).SelectMany(run => Run(mode, run)).ToArray();
        var output = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"wave-playback-{mode}.csv");
        File.WriteAllLines(output, series.Select(item =>
            $"{item.Run},{item.Index},{item.Id},{item.Category},{item.Action},{item.Delay},{item.Copy},{item.Gap}")
            .Prepend("run,index,track,category,action,delayedByTracks,otherPublication,distinctSinceLast"));
        TestContext.AddTestAttachment(output);

        var early = series.Count(item => item.Gap < 50);
        var copies = series.Count(item => item.Copy);
        var counts = series.CountBy(item => item.Category).ToDictionary();
        TestContext.Progress.WriteLine($"with-reports {mode} | {string.Join(", ", counts)} | " +
            $"early {early} | repeats {series.Count(item => item.Gap.HasValue)} | other publication {copies}");

        series.Should().HaveCount(Plays * Runs);
        copies.Should().BePositive();
        early.Should().Be(0);
        (100d * counts[WaveCategories.Favorite] / series.Length).Should().BeApproximately(favorite, 5);
        (100d * counts[WaveCategories.Familiar] / series.Length).Should().BeApproximately(familiar, 5);
        (100d * counts[WaveCategories.New] / series.Length).Should().BeApproximately(fresh, 5);
    }

    private static IEnumerable<(int Run, int Index, string Id, string Category, string Action, int Delay, bool Copy, int? Gap)>
        Run(string mode, int run)
    {
        var random = new Random(4100 + run);
        var radio = new Random(4200 + run);
        var discoveries = Enumerable.Range(LibraryCount, 300).Select(Copies).ToArray();
        var library = Library.ToArray();
        var queue = new Queue<WaveCandidate>();
        var heard = new List<(int Song, Listening Row, bool Counts, int Due)>();
        for (var id = FavoriteCount; id < LibraryCount; id++)
        {
            var start = Now.AddDays(-30).AddMinutes(3 * id);
            var row = Play($"ym:{id}", artist: $"Artist {id}", title: $"Song {id}", start: start);
            heard.Add((id, row, true, 0));
        }

        var now = Now;
        for (var index = 0; index < Plays; index++)
        {
            // До доставки первого отчёта в подборе участвует только подтверждённая позиция.
            // Нет дополнительного исключения всех последних треков, которое скрыло бы ошибки профиля.
            var delivered = heard.Where(item => item.Due <= index).Select(item => item.Row);
            var pending = heard.Where(item => item.Due > index).Select(item => AsAudio(item.Row)).ToArray();
            radio.Shuffle(discoveries);
            radio.Shuffle(library);
            var pool = discoveries.Take(30).SelectMany(tracks => tracks).ToArray();
            radio.Shuffle(pool);
            var known = heard.TakeLast(30).Select(item => AsAudio(item.Row)).Concat(Library).Concat(pool);
            var profile = new WaveProfile(delivered, [], Likes, [], now, known, mode: mode, random: random);
            WaveRanking[] sources = [new(2, pool), new(1, library)];
            var selected = profile.Pick(sources, pending, queue.ToArray(), Ahead - queue.Count);
            foreach (var id in selected)
                queue.Enqueue(pool.Concat(Library).First(track => track.TrackId == id));

            queue.Count.Should().Be(Ahead);
            var track = queue.Dequeue();
            // Проверяем по исходному номеру песни и реальным действиям, независимо от
            // сопоставления метаданных, доставки отчётов и расчёта порогов внутри WaveProfile.
            var song = int.Parse(track.TrackId.AsSpan(3));
            var previous = heard.FindLastIndex(item => item.Song == song);
            var copy = previous >= 0 && heard[previous].Row.TrackId != track.TrackId;
            int? gap = previous < 0 ? null : heard.Skip(previous + 1).Where(item => item.Counts)
                .Select(item => item.Song).Distinct().Count();
            var category = song < FavoriteCount ? WaveCategories.Favorite
                : heard.Any(item => item.Song == song && item.Counts) ? WaveCategories.Familiar : WaveCategories.New;
            var action = (index % 10) switch { 0 or 5 => "skip", 3 => "seek", _ => "end" };
            var delay = index % 40 == 0 ? 31 : index % 8 == 0 ? 3 : 0;
            var row = Report(track.TrackId, song, category, action, now, index);
            heard.Add((song, row, action == "end", index + delay + 1));
            now = now.AddMilliseconds(row.ListenedMs);

            yield return (run, index, track.TrackId, category, action, delay, copy, gap);
        }
    }

    private static WaveCandidate[] Copies(int id)
    {
        var artist = $"Artist {id}";
        var title = $"Song {id}";
        return
        [
            Song($"ym:{id}", artist) with
            {
                Recording = Recording.Identify(artist, title, DurationMs, TrackKinds.Music)
            },
            Song($"yt:{id}", artist + " - Topic") with
            {
                Recording = Recording.Identify(artist, title + " (Official Audio)", DurationMs + 1000, TrackKinds.Music)
            }
        ];
    }

    private static WaveCandidate AsAudio(Listening row) =>
        Song(row.TrackId, row.Artist) with
        {
            Recording = Recording.Identify(row.Artist, row.Title, row.DurationMs, row.Kind)
        };

    private static Listening Report(string id, int song, string category, string action, DateTimeOffset now, int index)
    {
        // Нажатие на 29-й секунде, ещё 3 секунды звучания при подготовке следующей песни.
        // При перемотке плеер достигает конца, хотя реально звучало только 20 секунд.
        var listened = action switch { "skip" => 32_000, "seek" => 20_000, _ => DurationMs };
        var youtube = id.StartsWith("yt:", StringComparison.Ordinal);
        var row = new Listening
        {
            TrackId = id, SourceId = id, EntryId = $"entry{index}", Category = category,
            Artist = youtube ? $"Channel {song}" : $"Artist {song}",
            Title = youtube ? $"Upload {song}" : $"Song {song}",
            CatalogRecording = youtube ? Copies(song)[1].Recording : null,
            DurationMs = DurationMs, Kind = TrackKinds.Music,
            ActivatedAt = now, StartedAt = index % 13 == 0 ? now.AddMinutes(1) : now,
            Skipped = action == "skip"
        };
        var end = row.Skipped ? listened : DurationMs;
        row.TryUpdate(0, end, listened, !row.Skipped, now.AddMilliseconds(listened),
            [end - listened, end], row.Skipped ? null : DurationMs);

        return row;
    }
}
