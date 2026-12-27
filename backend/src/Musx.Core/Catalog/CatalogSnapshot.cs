namespace Musx.Core.Catalog;

public sealed class CatalogSnapshot
{
    public static CatalogSnapshot Empty { get; } = Create([]);
    public static CatalogSnapshot Unavailable { get; } = new([], [], [], false);

    private readonly (string Left, string Right, bool Same)[] pairs;
    private readonly HashSet<string> hidden;
    private readonly HashSet<string> suspended;
    private readonly Dictionary<string, string[]> groups = new();
    private readonly HashSet<(string, string)> separate = new();

    private CatalogSnapshot(
        (string Left, string Right, bool Same)[] pairs, HashSet<string> hidden, HashSet<string> suspended,
        bool available = true)
    {
        Available = available;
        this.pairs = pairs;
        this.hidden = hidden;
        this.suspended = suspended;

        var parents = new Dictionary<string, string>();
        foreach (var (left, right, same) in pairs)
        {
            if (!same || suspended.Contains(left) || suspended.Contains(right))
                continue;

            parents.TryAdd(left, left);
            parents.TryAdd(right, right);
            var first = Root(parents, left);
            var second = Root(parents, right);
            if (first != second)
                parents[second] = first;
        }

        foreach (var group in parents.Keys.GroupBy(id => Root(parents, id)))
        {
            var members = group.Order(StringComparer.Ordinal).ToArray();
            foreach (var id in members)
                groups[id] = members;
        }

        foreach (var (left, right, same) in pairs)
        {
            if (same)
                continue;

            var first = Group(left) ?? left;
            var second = Group(right) ?? right;
            if (first == second)
                throw new ArgumentException($"Противоречие между объединением и разделением {left} и {right}.");

            separate.Add((first, second));
            separate.Add((second, first));
        }
    }

    public bool Available { get; }

    public bool HasRules => !Available || pairs.Length != 0 || hidden.Count != 0 || suspended.Count != 0;

    public static CatalogSnapshot Create(
        IEnumerable<(string Left, string Right, bool Same)> pairs,
        IEnumerable<string>? hidden = null,
        IEnumerable<string>? suspended = null) =>
        new(pairs.ToArray(), hidden?.ToHashSet() ?? [], suspended?.ToHashSet() ?? []);

    public CatalogSnapshot WithSuspended(IEnumerable<string> ids)
    {
        var updated = suspended.Union(ids).ToHashSet();

        return updated.Count == suspended.Count ? this : new CatalogSnapshot(pairs, hidden, updated, Available);
    }

    public bool Hidden(string trackId) => hidden.Contains(trackId);

    public string? Group(string trackId) => groups.GetValueOrDefault(trackId)?[0];

    public IReadOnlyList<string> Members(string trackId) => groups.GetValueOrDefault(trackId) ?? [trackId];

    public bool? Same(string left, string right)
    {
        if (left == right)
            return true;
        if (!Available || suspended.Contains(left) || suspended.Contains(right))
            return false;

        var first = Group(left) ?? left;
        var second = Group(right) ?? right;
        if (first == second)
            return true;

        return separate.Contains((first, second)) ? false : null;
    }

    private static string Root(Dictionary<string, string> parents, string id)
    {
        while (parents[id] != id)
            id = parents[id];

        return id;
    }
}
