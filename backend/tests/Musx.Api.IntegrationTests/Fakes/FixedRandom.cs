namespace Musx.Api.IntegrationTests.Fakes;

// При одинаковом результате жеребьёвки решают относительные веса направлений.
public sealed class FixedRandom : Random
{
    public override double NextDouble() => 0.5;
}
