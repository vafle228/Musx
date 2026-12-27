using Musx.Core.Recognition;

namespace Musx.Api.IntegrationTests.Fixtures;

internal static class RecordingSignals
{
    public static AudioFingerprint Fragment(int start, int period = 42)
    {
        var first = start * (AudioFingerprint.SampleRate / 1000d);
        var channel = Enumerable.Range(0, AudioFingerprint.MinimumSeconds * AudioFingerprint.SampleRate)
            .Select(i => (float)Math.Sin(Math.Tau * (i + first) / period)).ToArray();

        return AudioFingerprint.Extract(start, channel, channel, [1u, 2u, 3u, 4u]);
    }
}
