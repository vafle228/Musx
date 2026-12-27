using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227020000_RecordingQueue")]
public sealed class RecordingQueue : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE SCHEMA recognition;
            CREATE TABLE recognition.contents (
                track_id text PRIMARY KEY REFERENCES catalog.publications ON DELETE CASCADE,
                revision uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
                since timestamptz NOT NULL,
                content_changed boolean NOT NULL DEFAULT false,
                external_id text
            );
            CREATE INDEX contents_external ON recognition.contents(external_id) WHERE external_id IS NOT NULL;
            CREATE TABLE recognition.links (
                a uuid REFERENCES recognition.contents(revision) ON DELETE CASCADE,
                b uuid REFERENCES recognition.contents(revision) ON DELETE CASCADE,
                evidence text NOT NULL CHECK (length(trim(evidence)) > 0),
                PRIMARY KEY(a,b), CHECK (a <> b)
            );
            CREATE INDEX links_second ON recognition.links(b);

            CREATE TABLE recognition.jobs (
                revision uuid PRIMARY KEY REFERENCES recognition.contents(revision) ON DELETE CASCADE,
                generation bigint NOT NULL DEFAULT 1,
                cursor_revision uuid,
                cursor_generation bigint,
                state text NOT NULL DEFAULT 'ready' CHECK (state IN ('ready','waiting','failed','running')),
                queued_at timestamptz NOT NULL DEFAULT now(),
                due timestamptz NOT NULL DEFAULT now(),
                priority integer NOT NULL DEFAULT 0,
                lease uuid,
                attempts integer NOT NULL DEFAULT 0,
                error text
            );
            CREATE INDEX jobs_due ON recognition.jobs(due,queued_at) WHERE state IN ('ready','running');
            CREATE TABLE recognition.worker (
                singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),
                heartbeat timestamptz,
                paused boolean NOT NULL DEFAULT false,
                processed bigint NOT NULL DEFAULT 0,
                lost bigint NOT NULL DEFAULT 0,
                per_minute integer NOT NULL DEFAULT 0
            );
            INSERT INTO recognition.worker DEFAULT VALUES;

            -- Идентичность данных ограничена одним непрерывным периодом публичного доступа.
            CREATE FUNCTION recognition.on_card() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'UPDATE' AND NEW.review_at IS NOT NULL AND NEW.review_at IS DISTINCT FROM OLD.review_at THEN
                    DELETE FROM recognition.contents WHERE track_id=NEW.track_id;
                END IF;
                IF NEW.public_at IS NULL OR EXISTS(SELECT FROM catalog.closures WHERE track_id=NEW.track_id) THEN
                    RETURN NULL;
                END IF;
                INSERT INTO recognition.contents(track_id, since)
                VALUES (NEW.track_id, greatest(NEW.public_at, NEW.review_at, NEW.observed_at))
                ON CONFLICT DO NOTHING;
                IF FOUND OR (TG_OP='UPDATE' AND
                    (NEW.title,NEW.artist,NEW.version,NEW.duration_ms) IS DISTINCT FROM
                    (OLD.title,OLD.artist,OLD.version,OLD.duration_ms)) THEN
                    INSERT INTO recognition.jobs AS j(revision)
                    SELECT revision FROM recognition.contents WHERE track_id=NEW.track_id
                    ON CONFLICT(revision) DO UPDATE SET generation=j.generation+1, attempts=0, error=NULL,
                        state=CASE WHEN j.state='running' THEN 'running' ELSE 'ready' END,
                        due=CASE WHEN j.state='running' THEN j.due ELSE now() END;
                END IF;
                RETURN NULL;
            END $$;
            CREATE TRIGGER recognition_card AFTER INSERT OR UPDATE OF public_at, title, artist, duration_ms,
                version, review_at ON catalog.publications FOR EACH ROW EXECUTE FUNCTION recognition.on_card();
            CREATE FUNCTION recognition.on_close() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM recognition.contents WHERE track_id=NEW.track_id;
                RETURN NULL;
            END $$;
            CREATE TRIGGER recognition_close AFTER INSERT OR UPDATE ON catalog.closures
                FOR EACH ROW EXECUTE FUNCTION recognition.on_close();

            INSERT INTO recognition.contents(track_id,since)
            SELECT track_id,greatest(public_at,review_at,observed_at) FROM catalog.visible WHERE public_at IS NOT NULL;
            INSERT INTO recognition.jobs(revision) SELECT revision FROM recognition.contents;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TRIGGER recognition_card ON catalog.publications;
            DROP TRIGGER recognition_close ON catalog.closures;
            DROP SCHEMA recognition CASCADE;
            """);
}
