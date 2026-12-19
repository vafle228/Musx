namespace Musx.Core.Playback;

internal sealed class WaveMix
{
    internal const int Window = 20;

    private readonly Queue<string> categories;
    private readonly int favorites;
    private readonly int familiar;

    public WaveMix(string mode, IEnumerable<string> previous)
    {
        categories = new Queue<string>(previous.TakeLast(Window - 1));
        (favorites, familiar) = mode switch
        {
            WaveModes.Familiar => (10, 6),
            WaveModes.Discovery => (2, 2),
            _ => (4, 4)
        };
    }

    public string Next(IReadOnlySet<string> available)
    {
        // В двадцатку войдёт и следующая рекомендация. Сравниваем дефицит каждой категории
        // в целых единицах, чтобы округление не влияло на короткие очереди.
        var missing = new Dictionary<string, int>
        {
            [WaveCategories.Favorite] = favorites * (categories.Count + 1),
            [WaveCategories.Familiar] = familiar * (categories.Count + 1),
            [WaveCategories.New] = (Window - favorites - familiar) * (categories.Count + 1)
        };
        foreach (var category in categories)
            missing[category] -= Window;

        if (available.Count == 1)
            return available.First();

        // Если категория закончилась, передаём только её недостающую долю.
        // Когда остались две категории, замена всегда есть.
        if (!available.Contains(WaveCategories.Favorite))
            missing[WaveCategories.Familiar] += Math.Max(0, missing[WaveCategories.Favorite]);
        else if (!available.Contains(WaveCategories.Familiar))
            missing[WaveCategories.Favorite] += Math.Max(0, missing[WaveCategories.Familiar]);
        else if (!available.Contains(WaveCategories.New))
            missing[WaveCategories.Familiar] += Math.Max(0, missing[WaveCategories.New]);

        return missing.Where(item => available.Contains(item.Key)).MaxBy(item => item.Value).Key;
    }

    public void Add(string category)
    {
        categories.Enqueue(category);
        if (categories.Count == Window)
            categories.Dequeue();
    }
}
