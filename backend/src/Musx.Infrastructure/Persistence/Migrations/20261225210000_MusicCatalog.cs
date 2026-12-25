using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

// Каталог читается через SQL, модель личных данных AppDbContext не меняется.
[DbContext(typeof(AppDbContext))]
[Migration("20261225210000_MusicCatalog")]
public sealed class MusicCatalog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE SCHEMA catalog;
            CREATE EXTENSION IF NOT EXISTS pg_trgm;

            CREATE TABLE catalog.artists (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                name text NOT NULL,
                aliases text[] NOT NULL DEFAULT '{}'
            );
            CREATE TABLE catalog.artist_ids (
                artist_id uuid NOT NULL REFERENCES catalog.artists,
                provider text NOT NULL,
                native_id text NOT NULL,
                PRIMARY KEY (provider, native_id)
            );
            CREATE TABLE catalog.projects (
                artist_id uuid NOT NULL REFERENCES catalog.artists,
                project_id uuid NOT NULL REFERENCES catalog.artists,
                PRIMARY KEY (artist_id, project_id),
                CHECK (artist_id <> project_id)
            );
            CREATE TABLE catalog.works (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                title text NOT NULL
            );
            CREATE TABLE catalog.recordings (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                origin text NOT NULL UNIQUE,
                genres text[] NOT NULL DEFAULT '{}',
                treatments text[] NOT NULL DEFAULT '{}'
            );
            CREATE TABLE catalog.recording_works (
                recording_id uuid NOT NULL REFERENCES catalog.recordings,
                work_id uuid NOT NULL REFERENCES catalog.works,
                PRIMARY KEY (recording_id, work_id)
            );
            CREATE TABLE catalog.originals (
                recording_id uuid NOT NULL REFERENCES catalog.recordings,
                original_id uuid NOT NULL REFERENCES catalog.recordings,
                PRIMARY KEY (recording_id, original_id),
                CHECK (recording_id <> original_id)
            );
            CREATE TABLE catalog.credits (
                artist_id uuid NOT NULL REFERENCES catalog.artists,
                recording_id uuid REFERENCES catalog.recordings,
                work_id uuid REFERENCES catalog.works,
                role text NOT NULL,
                position integer NOT NULL CHECK (position > 0),
                CHECK (num_nonnulls(recording_id, work_id) = 1),
                CHECK (CASE WHEN work_id IS NULL THEN role IN ('main','guest','producer','remixer')
                            ELSE role IN ('composer','lyricist') END),
                UNIQUE NULLS NOT DISTINCT (recording_id, work_id, role, position)
            );
            CREATE INDEX credits_artist ON catalog.credits (artist_id, recording_id);

            CREATE TABLE catalog.publications (
                track_id text PRIMARY KEY,
                provider text GENERATED ALWAYS AS
                    (CASE WHEN left(track_id, 3) = 'ym:' THEN 'yandex' ELSE 'youtube' END) STORED,
                native_id text GENERATED ALWAYS AS
                    (CASE WHEN left(track_id, 3) = 'ym:' THEN substr(track_id, 4) ELSE track_id END) STORED,
                recording_id uuid NOT NULL REFERENCES catalog.recordings,
                title text NOT NULL,
                previous text[] NOT NULL DEFAULT '{}',
                artist text NOT NULL,
                channel text,
                cover text,
                version text,
                duration_ms bigint NOT NULL CHECK (duration_ms > 0),
                kind text NOT NULL CHECK (kind IN ('music', 'mix')),
                format text NOT NULL DEFAULT 'audio' CHECK (format IN ('audio','video')),
                intro_ms integer NOT NULL DEFAULT 0 CHECK (intro_ms >= 0),
                official boolean NOT NULL DEFAULT false,
                observed_at timestamptz NOT NULL,
                public_at timestamptz,
                review_at timestamptz,
                UNIQUE (provider, native_id)
            );
            CREATE INDEX publications_recording ON catalog.publications (recording_id);
            CREATE INDEX publications_review ON catalog.publications (track_id) WHERE review_at IS NOT NULL;
            CREATE INDEX publications_search ON catalog.publications
                USING gin ((lower(artist || ' ' || title)) gin_trgm_ops);
            CREATE INDEX publications_previous ON catalog.publications (track_id) WHERE cardinality(previous) > 0;
            CREATE TABLE catalog.closures (
                track_id text PRIMARY KEY,
                closed_at timestamptz NOT NULL
            );
            CREATE VIEW catalog.visible AS
                SELECT p.* FROM catalog.publications p
                WHERE NOT EXISTS (SELECT 1 FROM catalog.closures c WHERE c.track_id = p.track_id);

            CREATE TABLE catalog.releases (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                title text NOT NULL,
                kind text NOT NULL CHECK (kind IN ('single','ep','album','live','compilation')),
                cover text,
                released_on date,
                edition_of uuid REFERENCES catalog.releases,
                provider text,
                native_id text,
                UNIQUE (provider, native_id)
            );
            CREATE TABLE catalog.positions (
                release_id uuid NOT NULL REFERENCES catalog.releases,
                disc integer NOT NULL CHECK (disc > 0),
                position integer NOT NULL CHECK (position > 0),
                track_id text NOT NULL REFERENCES catalog.publications,
                PRIMARY KEY (release_id, disc, position)
            );

            -- Проверенную пару разрешено загрузить до появления публичных карточек.
            CREATE TABLE catalog.decisions (
                first_id text NOT NULL,
                second_id text NOT NULL,
                decision text NOT NULL CHECK (decision IN ('same','different','possible','review')),
                decided_at timestamptz NOT NULL,
                reason text NOT NULL,
                source text NOT NULL,
                PRIMARY KEY (first_id, second_id, decided_at),
                CHECK (first_id COLLATE "C" < second_id COLLATE "C")
            );
            CREATE INDEX decisions_second ON catalog.decisions (second_id);
            CREATE VIEW catalog.latest AS
                SELECT DISTINCT ON (first_id, second_id) * FROM catalog.decisions
                ORDER BY first_id, second_id, decided_at DESC;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP VIEW catalog.latest, catalog.visible;
            DROP TABLE catalog.decisions, catalog.positions, catalog.releases, catalog.closures,
                catalog.publications, catalog.credits, catalog.originals, catalog.recording_works,
                catalog.recordings, catalog.works, catalog.projects, catalog.artist_ids, catalog.artists;
            DROP SCHEMA catalog;
            """);
}
