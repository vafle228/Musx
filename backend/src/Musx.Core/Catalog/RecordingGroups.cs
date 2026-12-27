namespace Musx.Core.Catalog;

// Ручные группы неделимы. Для каждого запрета разрезаем все пути между его сторонами,
// включая обходные. Связи с равноудалёнными публикациями откладываем с обеих сторон.
public static class RecordingGroups
{
    public static HashSet<Guid> Conflicts(
        IReadOnlyCollection<(string Left, string Right, bool Same)> manual,
        IEnumerable<(Guid Id, string Left, string Right, bool Same)> automatic)
    {
        var fixedGroups = CatalogSnapshot.Create(manual);
        var proposals = automatic.ToArray();
        var pairs = proposals.Select(pair => (pair.Id, Left: fixedGroups.Group(pair.Left) ?? pair.Left,
            Right: fixedGroups.Group(pair.Right) ?? pair.Right, pair.Same)).ToArray();
        var blocked = manual.Where(pair => !pair.Same)
            .Select(pair => (Left: fixedGroups.Group(pair.Left) ?? pair.Left, Right: fixedGroups.Group(pair.Right) ?? pair.Right))
            .Concat(pairs.Where(pair => !pair.Same && pair.Left != pair.Right).Select(pair => (pair.Left, pair.Right)));
        var conflicts = pairs.Where(pair => !pair.Same && pair.Left == pair.Right).Select(pair => pair.Id).ToHashSet();
        SeparateGroups(pairs, blocked, conflicts, CatalogSnapshot.Empty);
        if (manual.Any(pair => pair.Same))
        {
            // Сворачивание только одной ручной группы укорачивает путь в её сторону.
            // Проверяем также расстояния до самих публикаций, чтобы это не решало судьбу спорной копии.
            var expanded = proposals.Concat(manual.Select(pair => (Guid.Empty, pair.Left, pair.Right, pair.Same)));
            var bans = manual.Where(pair => !pair.Same).Select(pair => (pair.Left, pair.Right))
                .Concat(proposals.Where(pair => !pair.Same && !conflicts.Contains(pair.Id)).Select(pair => (pair.Left, pair.Right)));
            SeparateGroups(expanded, bans, conflicts, fixedGroups);
        }

        return conflicts;
    }

    private static void SeparateGroups(IEnumerable<(Guid Id, string Left, string Right, bool Same)> pairs,
        IEnumerable<(string Left, string Right)> blocked, HashSet<Guid> conflicts, CatalogSnapshot fixedGroups)
    {
        var links = pairs.Where(pair => pair.Same && pair.Left != pair.Right)
            .SelectMany(pair => new[] { (From: pair.Left, To: pair.Right, pair.Id), (From: pair.Right, To: pair.Left, pair.Id) })
            .ToLookup(edge => edge.From, edge => (edge.To, edge.Id));

        // Все расстояния считаем по одному графу. Порядок поступления пар на ответ не влияет.
        foreach (var (left, right) in blocked.Distinct())
        {
            if (!links.Contains(left) || !links.Contains(right))
                continue;

            var first = Distances(left, links);
            if (!first.ContainsKey(right))
                continue;

            var second = Distances(right, links);
            var sides = first.Keys.GroupBy(id => fixedGroups.Group(id) ?? id)
                .ToDictionary(group => group.Key, group => group.Min(id => first[id]).CompareTo(group.Min(id => second[id])));
            foreach (var from in first.Keys)
            {
                var side = sides[fixedGroups.Group(from) ?? from];
                foreach (var (to, id) in links[from])
                {
                    if (side != sides[fixedGroups.Group(to) ?? to])
                        conflicts.Add(id);
                }
            }
        }

    }

    private static Dictionary<string, int> Distances(string start, ILookup<string, (string To, Guid Id)> links)
    {
        var distances = new Dictionary<string, int> { [start] = 0 };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var from))
        {
            foreach (var (to, _) in links[from])
            {
                if (distances.TryAdd(to, distances[from] + 1))
                    queue.Enqueue(to);
            }
        }

        return distances;
    }
}
