using Musx.Core.Playback;

namespace Musx.RecordingPilot;

internal sealed record Example(string Scenario, string Kind, int Seed, int Seconds, string Sources,
    string A, string B, string Metadata, Answer Expected, bool Eligible, string Reason)
{
    private const string MissingSignal = "-";

    public string Id => $"{Seed}-{Scenario}";
    public bool HasAudioB => B != MissingSignal;

    public static Example[] Load()
    {
        var rows = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "cases.tsv"));
        var cases = rows.Skip(1).SelectMany(Expand).ToArray();
        if (cases.Length is < 100 or > 200 || cases.DistinctBy(c => c.Id).Count() != cases.Length)
            throw new InvalidDataException("Для пилота нужно 100–200 пар с уникальными ID.");

        return cases;
    }

    private static IEnumerable<Example> Expand(string row)
    {
        var fields = row.Split('\t');
        if (fields.Length != 8 || fields.Any(string.IsNullOrWhiteSpace) || fields[2] == MissingSignal
            || fields[1] is not (TrackKinds.Music or TrackKinds.Mix)
            || !Enum.GetNames<Answer>().Contains(fields[5]) || fields[6] is not ("yes" or "no"))
            throw new InvalidDataException($"Некорректная разметка «{row}».");

        var expected = Enum.Parse<Answer>(fields[5]);
        var eligible = fields[6] == "yes";
        if (eligible && (expected != Answer.Copy || fields[3] == MissingSignal))
            throw new InvalidDataException($"Неверная разметка полноты для {fields[0]}.");

        var mix = fields[1] == TrackKinds.Mix;
        string[] sources = ["yt-yt", "ym-ym", "yt-ym"];
        for (var i = 0; i < (mix ? 3 : 5); i++)
        {
            yield return new Example(fields[0], fields[1], mix ? 201 + i : 101 + i,
                mix ? 130 + i * 5 : 18 + i * 2, sources[i % sources.Length],
                fields[2], fields[3], fields[4], expected, eligible, fields[7]);
        }
    }
}
