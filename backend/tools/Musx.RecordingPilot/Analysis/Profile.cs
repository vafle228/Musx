namespace Musx.RecordingPilot.Analysis;

internal sealed record Profile(long DurationMs, uint[] Fingerprint, Spectrum Spectrum);
