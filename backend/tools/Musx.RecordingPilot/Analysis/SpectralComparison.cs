namespace Musx.RecordingPilot.Analysis;

internal sealed record SpectralComparison(double CoverageA, double CoverageB, double SpectralDistance,
    double StereoDistance, double EnvelopeDistance, double OverlapSimilarity);
