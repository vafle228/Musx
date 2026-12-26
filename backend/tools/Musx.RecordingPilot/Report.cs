using System.Text.Json;
using System.Text.Json.Serialization;

namespace Musx.RecordingPilot;

internal static class Report
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task SaveAsync(string directory, List<Result> results, CancellationToken cancellationToken)
    {
        var total = Summarize(results);
        var report = new
        {
            Total = total,
            ByScenario = results.GroupBy(r => r.Pair.Scenario).ToDictionary(g => g.Key, Summarize),
            ByKind = results.GroupBy(r => r.Pair.Kind).ToDictionary(g => g.Key, Summarize),
            ByPlatform = results.GroupBy(r => r.Pair.Sources).ToDictionary(g => g.Key, Summarize),
            Results = results
        };

        var json = JsonSerializer.Serialize(report, Options);
        await File.WriteAllTextAsync(Path.Combine(directory, "results.json"), json, cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(total, Options));
    }

    private static object Summarize(IEnumerable<Result> results)
    {
        var rows = results.ToArray();
        return new
        {
            Baseline = Statistics.Count(rows, r => r.Scores.Baseline, r => r.Scores.Baseline),
            MetadataCandidates = rows.Count(r => r.Scores.Metadata),
            MissedByMetadata = rows.Count(r => r.Pair.Eligible && !r.Scores.Metadata),
            Fingerprint = Statistics.Count(rows, r => r.Scores.FingerprintCandidate, r => r.Scores.FingerprintCopy),
            Combined = Statistics.Count(rows, r => r.Scores.Candidate, r => r.Scores.VerifiedCopy),
            CombinedOutcomes = rows.CountBy(r => r.Scores.Outcome).ToDictionary()
        };
    }
}
