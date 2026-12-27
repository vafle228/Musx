namespace Musx.Core.Catalog;

public sealed record GroupingErrors(int MixedGroups, long WrongPairs)
{
    public static GroupingErrors Measure(CatalogSnapshot snapshot, IReadOnlyDictionary<string, string> recordings)
    {
        if (!snapshot.Available)
            throw new ArgumentException("Нужен доступный снимок для проверки групп.", nameof(snapshot));

        var mixed = 0;
        var errors = 0L;
        foreach (var group in recordings.GroupBy(pair => snapshot.Group(pair.Key) ?? pair.Key))
        {
            // Все пары группы за вычетом пар с одним эталонным ID записи.
            var wrong = Pairs(group.Count()) - group.GroupBy(pair => pair.Value).Sum(recording => Pairs(recording.Count()));
            if (wrong == 0)
                continue;

            mixed++;
            errors += wrong;
        }

        return new GroupingErrors(mixed, errors);
    }

    private static long Pairs(long size) => size * (size - 1) / 2;
}
