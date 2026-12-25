using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Musx.Infrastructure.Persistence.Catalog;

internal static class PublicationDetailsWriter
{
    // Внешние данные относятся к исходной публикации. После разделения они останутся у своей записи.
    public static async Task SaveAsync(AppDbContext database, Observation[] batch, CancellationToken cancellationToken)
    {
        var items = batch.Where(item => item.Public && item.Details != null).ToArray();
        if (items.Length == 0)
            return;

        var artists = JsonSerializer.Serialize(items.SelectMany(item => item.Details!.Artists.Select((artist, index) => new
        {
            track = item.Card.TrackId,
            observed = item.ObservedAt,
            provider = "yandex",
            native = artist.Id,
            name = artist.Name,
            position = index + 1
        })));
        var releases = JsonSerializer.Serialize(items.SelectMany(item => item.Details!.Positions.Select(album => new
        {
            track = item.Card.TrackId,
            observed = item.ObservedAt,
            provider = "yandex",
            native = album.Id,
            title = album.Title,
            kind = album.Kind,
            cover = album.Cover,
            released = album.Date,
            disc = album.Disc,
            position = album.Position
        })));

        await database.Database.ExecuteSqlAsync($"""
            WITH incoming AS (
                SELECT x.*, r.id AS recording
                FROM jsonb_to_recordset({artists}::jsonb) AS x(track text, observed timestamptz,
                    provider text, native text, name text, position int)
                JOIN catalog.visible p ON p.track_id = x.track AND p.observed_at = x.observed
                JOIN catalog.recordings r ON r.origin = x.track
            ), removed AS (
                -- Отсутствие списка исполнителей в неполной карточке не отменяет известные роли.
                DELETE FROM catalog.credits old
                USING (SELECT recording, max(position) AS last_position FROM incoming GROUP BY recording) lineup
                WHERE old.recording_id = lineup.recording AND old.role = 'main'
                    AND old.position > lineup.last_position
            ), identities AS MATERIALIZED (
                SELECT DISTINCT ON (i.native) i.native, i.name, gen_random_uuid() AS id
                FROM incoming i LEFT JOIN catalog.artist_ids known
                    ON known.provider = i.provider AND known.native_id = i.native
                WHERE i.native IS NOT NULL AND known.artist_id IS NULL
                ORDER BY i.native, i.observed DESC
            ), credits AS MATERIALIZED (
                SELECT i.recording, i.position, i.name,
                    coalesce(k.artist_id, n.id, a.id, gen_random_uuid()) AS artist_id
                FROM incoming i
                LEFT JOIN catalog.artist_ids k ON k.provider = i.provider AND k.native_id = i.native
                LEFT JOIN identities n ON n.native = i.native
                LEFT JOIN catalog.credits old ON old.recording_id = i.recording
                    AND old.role = 'main' AND old.position = i.position
                LEFT JOIN catalog.artists a ON a.id = old.artist_id AND a.name = i.name
            ), added AS (
                INSERT INTO catalog.artists(id, name)
                SELECT DISTINCT ON (artist_id) artist_id, name FROM credits
                ON CONFLICT DO NOTHING RETURNING id
            ), assigned AS (
                INSERT INTO catalog.artist_ids (artist_id, provider, native_id)
                SELECT n.id, 'yandex', n.native FROM identities n JOIN added a ON n.id = a.id
            )
            INSERT INTO catalog.credits (artist_id, recording_id, role, position)
            SELECT artist_id, recording, 'main', position FROM credits
            ON CONFLICT (recording_id, work_id, role, position) DO UPDATE SET artist_id = excluded.artist_id;

            WITH incoming AS (
                SELECT x.* FROM jsonb_to_recordset({releases}::jsonb) AS x(track text, observed timestamptz,
                    provider text, native text, title text, kind text, cover text, released date, disc int, position int)
                JOIN catalog.visible p ON p.track_id = x.track AND p.observed_at = x.observed
            ), editions AS (
                INSERT INTO catalog.releases (provider, native_id, title, kind, cover, released_on)
                SELECT DISTINCT ON (provider, native) provider, native, title, kind, cover, released
                FROM incoming ORDER BY provider, native, observed DESC
                ON CONFLICT (provider, native_id) DO UPDATE SET title = excluded.title, kind = excluded.kind,
                    cover = coalesce(excluded.cover, catalog.releases.cover),
                    released_on = coalesce(excluded.released_on, catalog.releases.released_on)
                RETURNING provider, native_id, id
            )
            INSERT INTO catalog.positions (release_id, disc, position, track_id)
            SELECT DISTINCT ON (e.id, i.disc, i.position) e.id, i.disc, i.position, i.track
            FROM incoming i JOIN editions e ON e.provider = i.provider AND e.native_id = i.native
            ORDER BY e.id, i.disc, i.position, i.observed DESC
            ON CONFLICT (release_id, disc, position) DO UPDATE SET track_id = excluded.track_id
            """, cancellationToken);
    }
}
