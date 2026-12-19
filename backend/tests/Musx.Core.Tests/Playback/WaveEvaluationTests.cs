using AwesomeAssertions;
using Musx.Core.Playback;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveEvaluationTests
{
    private const int Runs = 10;
    private const int Plays = 200;
    private const int Batch = 5;
    private static readonly WaveCandidate[] Favorites = Enumerable.Range(0, 60).Select(i => Song($"f{i}")).ToArray();
    private static readonly WaveCandidate[] Familiar = Enumerable.Range(0, 80).Select(i => Song($"k{i}")).ToArray();
    private static readonly WaveCandidate[] Discoveries = Enumerable.Range(0, 300)
        .Select(i => Song($"n{i}", i % 2 == 0 ? Favorites[i / 2 % Favorites.Length].Artist : null)).ToArray();

    [TestCase(WaveModes.Familiar, 50, 30, 20)]
    [TestCase(WaveModes.Balanced, 20, 20, 60)]
    [TestCase(WaveModes.Discovery, 10, 10, 80)]
    public void Pick_RespectsSharesAndGap_WhenEachModePlaysTenIndependentSeries(
        string mode, int favorites, int familiar, int discoveries)
    {
        var output = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"wave-{mode}.csv");
        var series = Enumerable.Range(0, Runs).SelectMany(run => Run(mode, run)).ToArray();
        var gaps = series.Where(item => item.Category == WaveCategories.Favorite && item.Gap.HasValue)
            .Select(item => item.Gap!.Value).Order().ToArray();
        var median = gaps.Length == 0 ? 0 : (gaps[(gaps.Length - 1) / 2] + gaps[gaps.Length / 2]) / 2d;
        var early = series.Count(item => item.Gap < 50);
        var newArtists = series.Count(item => item.NewArtist);
        var counts = series.CountBy(item => item.Category).ToDictionary();

        File.WriteAllLines(output, series.Select(item =>
            $"{item.Run},{item.Index},{item.Track},{item.Category},{item.NewArtist},{item.Gap}")
            .Prepend("run,index,track,category,newArtist,distinctSinceLast"));
        TestContext.AddTestAttachment(output);
        TestContext.Progress.WriteLine($"{mode} | {string.Join(", ", counts)} | new artists {newArtists} | " +
            $"early {early} | favorite repeats {gaps.Length} | min {gaps.FirstOrDefault()} | " +
            $"median {median} | max {gaps.LastOrDefault()}");

        series.Should().HaveCount(Plays * Runs);
        early.Should().Be(0);
        (100d * counts[WaveCategories.Favorite] / series.Length).Should().BeApproximately(favorites, 5);
        (100d * counts[WaveCategories.Familiar] / series.Length).Should().BeApproximately(familiar, 5);
        (100d * counts[WaveCategories.New] / series.Length).Should().BeApproximately(discoveries, 5);
    }

    private static IEnumerable<(int Run, int Index, string Track, string Category, bool NewArtist, int? Gap)> Run(
        string mode, int run)
    {
        var radio = new Random(3100 + run);
        var random = new Random(3200 + run);
        var candidates = Favorites.Concat(Familiar).Concat(Discoveries).ToDictionary(track => track.TrackId);
        var likes = Favorites.Select(track => track.TrackId).ToHashSet();
        var artists = Favorites.Concat(Familiar).Select(track => track.Artist).ToHashSet();
        var history = Familiar.Select(track => Play(track.TrackId, start: Now.AddDays(-30))).ToList();
        var recent = new Queue<WaveCandidate>();
        var pool = Discoveries.ToArray();
        for (var i = 0; i < Plays; i += Batch)
        {
            radio.Shuffle(pool);
            WaveRanking[] sources = [new(2, pool), new(1, Favorites.Concat(Familiar))];
            var now = Now.AddMinutes(i * 3);
            var profile = new WaveProfile(history, [], likes, [], now, known: Favorites, mode: mode, random: random);
            var selected = profile.Pick(sources, recent.ToArray(), [], Batch);
            selected.Should().HaveCount(Batch);
            foreach (var (index, id) in selected.Index())
            {
                // Независимый подсчёт по фактически зазвучавшим песням. Все их слушают целиком.
                var track = candidates[id];
                var previous = history.FindLastIndex(play => play.TrackId == id);
                int? gap = previous < 0 ? null : history.Skip(previous + 1).Select(play => play.TrackId).Distinct().Count();
                var category = likes.Contains(id) ? WaveCategories.Favorite
                    : previous >= 0 ? WaveCategories.Familiar : WaveCategories.New;
                var start = now.AddMinutes(index * 3);
                history.Add(Play(id, artist: track.Artist, start: start, last: start.AddMinutes(3), category: category));
                recent.Enqueue(track);
                if (recent.Count > 30)
                    recent.Dequeue();

                yield return (run, i + index, id, category, artists.Add(track.Artist), gap);
            }
        }
    }
}
