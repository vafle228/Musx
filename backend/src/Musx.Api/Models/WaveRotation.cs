namespace Musx.Api.Models;

// Сдвигаем выбор радио только вместе с подтверждённой очередью. Отмена подготовки не пропускает пример.
internal sealed record WaveRotation(string[] Seeds, int Next = 0, int Remaining = 0)
{
    public WaveRotation Update(IEnumerable<string> directions)
    {
        var seeds = directions.ToArray();
        if (Seeds.SequenceEqual(seeds))
            return this;

        // Добавленный пример должен попасть уже в следующее пополнение, даже при большом списке.
        var previous = Seeds.ToHashSet();
        var firstNew = Array.FindIndex(seeds, id => !previous.Contains(id));
        return new WaveRotation(seeds, Math.Max(firstNew, 0), seeds.Length);
    }

    public WaveRotation Advance(int count) =>
        this with { Next = (Next + count) % Seeds.Length, Remaining = Remaining - count };
}
