using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Musx.Core.Catalog;
using Musx.Core.Playback;
using Npgsql;

namespace Musx.Infrastructure.Persistence.Catalog;

public sealed class CatalogStore
{
    private const string Columns = """
        p.track_id AS "TrackId", p.title AS "Title", p.artist AS "Artist", p.kind AS "Kind",
        p.duration_ms AS "DurationMs", p.cover AS "Cover", p.channel AS "Channel",
        p.format AS "Format", p.intro_ms AS "IntroMs", p.official AS "Official", p.version AS "Version"
        """;

    private const string Search = """
        WITH matches AS (
            SELECT track_id, lower(title) = lower(@term) OR lower(artist) = lower(@term) AS exact
            FROM catalog.publications
            WHERE lower(artist || ' ' || title) LIKE lower(@pattern)
            UNION ALL
            SELECT track_id, lower(name) = lower(@term)
            FROM catalog.publications, unnest(previous) AS name
            WHERE cardinality(previous) > 0 AND lower(name) LIKE lower(@pattern)
            UNION ALL
            SELECT t.track_id, lower(n.name) = lower(@term)
            FROM catalog.artists a
            JOIN catalog.credits c ON c.artist_id = a.id
            JOIN catalog.recordings r ON r.id = c.recording_id
            JOIN catalog.publications t ON t.track_id = r.origin
            CROSS JOIN unnest(a.aliases || ARRAY[a.name]) AS n(name)
            WHERE lower(n.name) LIKE lower(@pattern)
        ), candidates AS (
            SELECT DISTINCT ON (p.provider, p.recording_id) p.track_id, p.provider, p.recording_id, m.exact,
                lower(p.artist) LIKE lower(@pattern) OR lower(p.title) LIKE lower(@pattern) AS current_match
            FROM (SELECT track_id, bool_or(exact) AS exact FROM matches GROUP BY track_id) m
            JOIN catalog.visible p ON p.track_id = m.track_id
            WHERE @provider = '' OR p.provider = @provider
            ORDER BY p.provider, p.recording_id, m.exact DESC, current_match DESC, p.track_id
        ), options AS (
            -- Запись может быть доступна на YouTube под другим названием.
            SELECT c.*, @yandexConnected OR c.provider = 'youtube' OR (@provider = '' AND EXISTS (
                SELECT 1 FROM catalog.visible alt
                WHERE alt.recording_id = c.recording_id AND alt.provider = 'youtube'
            )) AS available
            FROM candidates c
        ), ranked AS (
            SELECT *, row_number() OVER (PARTITION BY provider
                ORDER BY available DESC, exact DESC, current_match DESC, track_id) AS position
            FROM options
        )
        SELECT
        """ + " " + Columns + """
        , m.exact AS "Exact"
        FROM ranked m JOIN catalog.publications p ON p.track_id = m.track_id
        WHERE m.position <= @count
        ORDER BY m.available DESC, m.exact DESC, m.current_match DESC, p.track_id
        """;

    private readonly AppDbContext database;

    public CatalogStore(AppDbContext database)
    {
        this.database = database;
    }

    public Task<Publication[]> SearchAsync(string term, int count, string? provider, CancellationToken cancellationToken,
        bool yandexConnected = true)
    {
        var escaped = term.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");

        return database.Database.SqlQueryRaw<Publication>(Search,
            new NpgsqlParameter("term", term), new NpgsqlParameter("pattern", $"%{escaped}%"),
            new NpgsqlParameter("provider", provider ?? ""), new NpgsqlParameter("count", count),
            new NpgsqlParameter("yandexConnected", yandexConnected))
            .ToArrayAsync(cancellationToken);
    }

    public Task<Publication[]> PublicationsAsync(string[] ids, CancellationToken cancellationToken) =>
        database.Database.SqlQueryRaw<Publication>(
            "SELECT " + Columns + ", false AS \"Exact\" FROM catalog.visible p WHERE p.track_id = ANY(@ids)",
            new NpgsqlParameter("ids", ids)).ToArrayAsync(cancellationToken);

    public async Task<CatalogSnapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        // Один снимок PostgreSQL. Читаем решения и исключения, не весь каталог.
        var rows = await database.Database.SqlQueryRaw<CatalogRule>("""
            SELECT d.first_id AS "Left", d.second_id AS "Right", d.decision AS "Decision"
            FROM catalog.effective_decisions d
            JOIN catalog.visible a ON a.track_id = d.first_id
            JOIN catalog.visible b ON b.track_id = d.second_id
            UNION ALL SELECT track_id, NULL, 'hidden' FROM catalog.closures
            UNION ALL SELECT track_id, NULL, 'review' FROM catalog.publications WHERE review_at IS NOT NULL
            """).ToArrayAsync(cancellationToken);

        return CatalogSnapshot.Create(
            rows.Where(row => row.Right != null).Select(row => (row.Left, row.Right!, row.Decision == "same")),
            rows.Where(row => row.Decision == "hidden").Select(row => row.Left),
            rows.Where(row => row.Right == null && row.Decision == "review").Select(row => row.Left));
    }

    public async Task ObserveAsync(IEnumerable<Observation> observations, CancellationToken cancellationToken)
    {
        var groups = observations.GroupBy(item => item.Card.TrackId).ToArray();
        if (groups.Length == 0)
            return;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);

        // В одном UPSERT каждый ID встречается один раз. Повторные карточки применяем по времени,
        // чтобы сохранить прежние названия и заметить изменения между поиском и воспроизведением.
        var batches = groups.SelectMany(group => group.OrderBy(item => item.ObservedAt)
                .ThenByDescending(item => item.Public).Index())
            .GroupBy(entry => entry.Index, entry => entry.Item);
        foreach (var batch in batches)
            await ApplyBatchAsync(batch.ToArray(), cancellationToken);

        await RefreshGroupsAsync(groups.Select(group => group.Key).ToArray(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task ApplyBatchAsync(Observation[] batch, CancellationToken cancellationToken)
    {
        // При повторном открытии сверяем метаданные и с закрытой версией.
        var ids = batch.Select(item => item.Card.TrackId).ToArray();
        var previous = await database.Database.SqlQueryRaw<Publication>(
            "SELECT " + Columns + ", false AS \"Exact\" FROM catalog.publications p WHERE p.track_id = ANY(@ids)",
            new NpgsqlParameter("ids", ids)).ToArrayAsync(cancellationToken);
        var known = previous.ToDictionary(card => card.TrackId);
        var changes = batch.Where(item => item.Public || known.ContainsKey(item.Card.TrackId))
            .Select(item => ToUpdate(item, known.GetValueOrDefault(item.Card.TrackId))).ToArray();

        if (changes.Length != 0)
        {
            var json = JsonSerializer.Serialize(changes);
            await database.Database.ExecuteSqlAsync($"""
                DELETE FROM catalog.closures c
                USING jsonb_to_recordset({json}::jsonb) AS x(id text, observed timestamptz, confirmed boolean)
                WHERE c.track_id = x.id AND x.confirmed AND x.observed > c.closed_at;

                INSERT INTO catalog.recordings(origin)
                SELECT x.id FROM jsonb_to_recordset({json}::jsonb) AS x(id text)
                WHERE NOT EXISTS (SELECT 1 FROM catalog.closures c WHERE c.track_id = x.id)
                ON CONFLICT DO NOTHING;

                INSERT INTO catalog.publications AS p
                    (track_id, recording_id, title, artist, kind, duration_ms, channel, cover,
                     format, intro_ms, official, observed_at, review_at, version)
                SELECT x.id, r.id, x.title, x.artist, x.kind, x.duration, x.channel, x.cover,
                       x.format, x.intro, x.official, x.observed, x.review, x.version
                FROM jsonb_to_recordset({json}::jsonb) AS x(
                    id text, title text, artist text, kind text, duration bigint, channel text,
                    cover text, format text, intro int, official boolean, observed timestamptz, review timestamptz, version text)
                JOIN catalog.recordings r ON r.origin = x.id
                WHERE NOT EXISTS (SELECT 1 FROM catalog.closures c WHERE c.track_id = x.id)
                ON CONFLICT (track_id) DO UPDATE SET
                    previous = CASE WHEN p.title = excluded.title OR p.title = ANY(p.previous)
                               THEN p.previous ELSE array_append(p.previous, p.title) END,
                    title = excluded.title, artist = excluded.artist, kind = excluded.kind,
                    duration_ms = excluded.duration_ms, channel = coalesce(excluded.channel, p.channel),
                    cover = coalesce(excluded.cover, p.cover), observed_at = excluded.observed_at,
                    version = coalesce(excluded.version, p.version),
                    review_at = coalesce(excluded.review_at, p.review_at)
                WHERE excluded.observed_at > p.observed_at;

                UPDATE catalog.publications p SET public_at = x.observed
                FROM jsonb_to_recordset({json}::jsonb) AS x(id text, observed timestamptz, confirmed boolean)
                WHERE p.track_id = x.id AND x.confirmed AND (p.public_at IS NULL OR p.public_at < x.observed)
                  AND NOT EXISTS (SELECT 1 FROM catalog.closures c WHERE c.track_id = p.track_id)
                """, cancellationToken);

            await PublicationDetailsWriter.SaveAsync(database, batch, cancellationToken);
        }
    }

    public Task CloseAsync(string id, DateTimeOffset observedAt, CancellationToken cancellationToken) =>
        CloseManyAsync([id], observedAt, cancellationToken);

    public async Task CloseManyAsync(string[] ids, DateTimeOffset observedAt, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
            return;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.closures AS c (track_id, closed_at)
            SELECT DISTINCT i.id, {observedAt} FROM unnest({ids}) AS i(id)
            WHERE NOT EXISTS
                (SELECT 1 FROM catalog.publications WHERE track_id = i.id AND public_at > {observedAt})
            ON CONFLICT (track_id) DO UPDATE SET closed_at = greatest(c.closed_at, excluded.closed_at)
            """, cancellationToken);
        await RefreshGroupsAsync(ids, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Обновление карточек, закрытие доступа и проверка файла не могут обгонять друг друга на разных хостах.
    internal Task LockAsync(CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(34001, 1)", cancellationToken);

    internal Task ReleaseReviewAsync(string[] ids, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync($"""
            UPDATE catalog.publications p SET review_at=NULL
            WHERE p.track_id=ANY({ids}) AND p.review_at IS NOT NULL AND NOT EXISTS (
                SELECT FROM catalog.latest d WHERE (d.first_id=p.track_id OR d.second_id=p.track_id)
                AND d.decided_at <= p.review_at)
            """, cancellationToken);

    public async Task RefreshGroupsAsync(string[] ids, CancellationToken cancellationToken)
    {
        var any = await database.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM catalog.decisions WHERE first_id = ANY({ids}) OR second_id = ANY({ids})
                UNION ALL SELECT FROM catalog.recognition_decisions
                WHERE status <> 'superseded' AND (first_id = ANY({ids}) OR second_id = ANY({ids}))) AS "Value"
            """).SingleAsync(cancellationToken);
        if (!any)
            return;

        await RecordingProjection.ResolveAsync(database, cancellationToken);

        // При разделении восстанавливаем исходные ID и связанные с ними сведения о версии.
        var snapshot = await SnapshotAsync(cancellationToken);
        var affected = await database.Database.SqlQueryRaw<string>("""
            SELECT first_id FROM catalog.latest UNION SELECT second_id FROM catalog.latest
            UNION SELECT first_id FROM catalog.recognition_decisions WHERE status <> 'superseded' AND NOT relation
            UNION SELECT second_id FROM catalog.recognition_decisions WHERE status <> 'superseded' AND NOT relation
            """).ToArrayAsync(cancellationToken);
        var origins = affected.Select(id => snapshot.Group(id) ?? id).ToArray();
        await database.Database.ExecuteSqlAsync($"""
            UPDATE catalog.publications p SET recording_id = r.id
            FROM unnest({affected}, {origins}) AS g(id, origin)
            JOIN catalog.recordings r ON r.origin = g.origin
            WHERE p.track_id = g.id AND p.recording_id <> r.id
            """, cancellationToken);
        await RecordingProjection.UpdateRelationsAsync(database, cancellationToken);
    }

    public static bool Changed(Publication previous, Publication current) =>
        !string.Equals(WaveCandidate.NormalizeArtist(previous.Artist), WaveCandidate.NormalizeArtist(current.Artist),
            StringComparison.OrdinalIgnoreCase) && !SameUploader(previous, current)
        || Math.Abs(previous.DurationMs - current.DurationMs) > Math.Max(10_000, previous.DurationMs / 10)
        || RecordingVersion.Changed(previous.Title, current.Title, previous.Version, current.Version);

    private static bool SameUploader(Publication previous, Publication current) =>
        previous.Channel != null && string.Equals(previous.Channel, current.Channel, StringComparison.OrdinalIgnoreCase)
        && (IsChannelLabel(previous) || IsChannelLabel(current));

    private static bool IsChannelLabel(Publication card) =>
        string.Equals(card.Artist, card.Channel, StringComparison.OrdinalIgnoreCase);

    private static object ToUpdate(Observation item, Publication? previous)
    {
        var card = item.Card with { Version = item.Details?.Version ?? item.Card.Version };

        return new
        {
            id = card.TrackId,
            title = card.Title,
            artist = previous != null && IsChannelLabel(card) && SameUploader(previous, card)
                ? previous.Artist : card.Artist,
            kind = card.Kind == TrackKinds.Uncertain ? previous?.Kind : card.Kind,
            duration = card.DurationMs,
            channel = card.Channel,
            cover = card.Cover,
            format = card.Format,
            intro = card.IntroMs,
            official = card.Official,
            version = card.Version,
            observed = item.ObservedAt,
            confirmed = item.Public,
            review = previous != null && Changed(previous, card) ? item.ObservedAt : (DateTimeOffset?)null
        };
    }
}
