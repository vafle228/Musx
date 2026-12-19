namespace Musx.Core.Tests.Playback.Fakes;

// При одинаковом случайном числе порядок двух кандидатов определяют только их веса.
internal sealed class FixedRandom : Random
{
    public override double NextDouble() => 0.5;
}
