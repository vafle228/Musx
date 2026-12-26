using System.Diagnostics;
using Musx.RecordingPilot.Analysis;
using Musx.RecordingPilot.Signals;

namespace Musx.RecordingPilot;

internal sealed class Experiment
{
    private readonly Dictionary<string, Profile> profiles = [];
    private readonly string? export;
    private readonly Stopwatch fingerprintTime = new();
    private readonly Stopwatch spectrumTime = new();
    private readonly Stopwatch comparisonTime = new();

    public Experiment(string? export)
    {
        this.export = export;
    }

    public async Task<List<Result>> RunAsync(IEnumerable<Example> examples, CancellationToken cancellationToken)
    {
        var results = new List<Result>();
        foreach (var example in examples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var left = await AnalyzeAsync(example, example.A, cancellationToken);
            var right = example.HasAudioB ? await AnalyzeAsync(example, example.B, cancellationToken) : null;
            var (a, b) = Card.Create(example, left.DurationMs, right?.DurationMs ?? left.DurationMs);

            comparisonTime.Start();
            var scores = Evidence.Compare(a, b, left, right);
            comparisonTime.Stop();
            results.Add(new Result(example, a, b, scores, left.DurationMs, right?.DurationMs ?? 0));
        }

        return results;
    }

    public void PrintCost()
    {
        var seconds = profiles.Values.Sum(profile => profile.DurationMs) / 1000d;
        var bytes = profiles.Values.Sum(profile => profile.Fingerprint.Length) * sizeof(uint);
        Console.WriteLine($"Signals={profiles.Count} seconds={seconds:F1} fingerprintBytes={bytes} " +
            $"fpcalcMs={fingerprintTime.ElapsedMilliseconds} spectrumMs={spectrumTime.ElapsedMilliseconds} " +
            $"comparisonMs={comparisonTime.ElapsedMilliseconds}");
    }

    private async Task<Profile> AnalyzeAsync(Example example, string variant, CancellationToken cancellationToken)
    {
        var key = $"{example.Seed}-{variant}";
        if (profiles.TryGetValue(key, out var previous))
            return previous;

        var signal = variant == "mp3"
            ? await AudioTools.TranscodeAsync(Synthetic.Render(example.Seed, "original", example.Seconds), cancellationToken)
            : Synthetic.Render(example.Seed, variant, example.Seconds);
        if (export is not null)
            await AudioTools.ExportAsync(Path.Combine(export, key + ".wav"), signal, cancellationToken);

        fingerprintTime.Start();
        var fingerprint = await AudioTools.FingerprintAsync(signal, cancellationToken);
        fingerprintTime.Stop();

        spectrumTime.Start();
        var spectrum = Spectrum.Extract(signal);
        spectrumTime.Stop();

        var profile = new Profile((long)Math.Round(1000 * signal.Seconds), fingerprint, spectrum);
        profiles.Add(key, profile);

        return profile;
    }
}
