using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227030000_RecordingFingerprints")]
public sealed class RecordingFingerprints : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE recognition.fingerprints (
                revision uuid REFERENCES recognition.contents(revision) ON DELETE CASCADE,
                algorithm text NOT NULL,
                start_ms integer NOT NULL CHECK (start_ms>=0),
                end_ms integer NOT NULL CHECK (end_ms>start_ms),
                keys integer[] NOT NULL,
                data bytea NOT NULL,
                PRIMARY KEY(revision, algorithm, start_ms, end_ms)
            );
            CREATE INDEX fingerprints_keys ON recognition.fingerprints USING gin(keys);
            CREATE VIEW recognition.coverage AS
            SELECT revision, algorithm, sum(upper(part)-lower(part))::bigint AS covered_ms
            FROM (SELECT revision, algorithm, unnest(range_agg(int4range(start_ms,end_ms))) AS part
                  FROM recognition.fingerprints GROUP BY revision,algorithm) ranges GROUP BY revision,algorithm;
            CREATE INDEX recording_title ON catalog.publications USING gin(lower(title) gin_trgm_ops);
            -- Индекс нужен и для прежнего названия, и для короткой строки с длинной пометкой о клипе.
            CREATE FUNCTION recognition.names(title text, previous text[], artist text)
                RETURNS text[] IMMUTABLE PARALLEL SAFE LANGUAGE sql AS $$
                WITH cleaned AS (
                    SELECT trim(regexp_replace(lower(name),'[^[:alnum:]]+',' ','g')) AS name,
                        trim(regexp_replace(lower(artist),'[^[:alnum:]]+',' ','g')) AS performer
                    FROM unnest(previous || ARRAY[title]) name
                ), stripped AS (
                    SELECT regexp_replace(name,' (4k upgrade|official music video|official video|official audio|music video|audio)$','') AS name,
                        performer FROM cleaned
                )
                SELECT ARRAY(SELECT name FROM stripped WHERE name<>''
                    UNION SELECT substr(name,length(performer)+2) FROM stripped WHERE starts_with(name,performer||' ')
                    UNION SELECT left(name,-length(performer)-1) FROM stripped
                        WHERE right(name,length(performer)+1)=' '||performer)
            $$;
            CREATE INDEX recording_previous ON catalog.publications USING gin(recognition.names(title,previous,artist));

            CREATE TABLE recognition.modes (
                algorithm text NOT NULL,
                scenario text NOT NULL,
                mode text NOT NULL DEFAULT 'observe' CHECK(mode IN ('off','observe','active')),
                allowed text[] NOT NULL DEFAULT '{}',
                PRIMARY KEY (algorithm,scenario),
                CHECK (allowed <@ ARRAY['same','different','source'] AND
                    (mode='active')=(cardinality(allowed)>0))
            );
            INSERT INTO recognition.modes(algorithm,scenario)
            SELECT 'stereo-1',kind||'/'||platform
            FROM unnest(ARRAY['music','mix','version']) kind
            CROSS JOIN unnest(ARRAY['youtube','yandex','cross']) platform;
            CREATE TABLE recognition.events (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                at timestamptz NOT NULL DEFAULT clock_timestamp(),
                actor text NOT NULL, action text NOT NULL,
                algorithm text, scenario text NOT NULL, reason text NOT NULL
            );
            CREATE TABLE recognition.predictions (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                first_id text NOT NULL, second_id text NOT NULL,
                first_revision uuid NOT NULL, second_revision uuid NOT NULL,
                algorithm text NOT NULL, scenario text NOT NULL,
                outcome text NOT NULL CHECK(outcome IN
                    ('same','different','derivedA','derivedB','unknown','conflict','insufficient')),
                confidence double precision NOT NULL CHECK(confidence BETWEEN 0 AND 1),
                reason text NOT NULL,
                checked_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                current boolean NOT NULL DEFAULT true,
                CHECK(first_id COLLATE "C" < second_id COLLATE "C"),
                FOREIGN KEY(algorithm,scenario) REFERENCES recognition.modes
            );
            CREATE UNIQUE INDEX current_prediction ON recognition.predictions(first_revision,second_revision,algorithm)
                WHERE current;
            CREATE INDEX predictions_second ON recognition.predictions(second_revision,algorithm) WHERE current;
            CREATE VIEW recognition.live AS
                SELECT p.* FROM recognition.predictions p
                JOIN recognition.contents a ON a.revision=p.first_revision AND a.track_id=p.first_id
                JOIN recognition.contents b ON b.revision=p.second_revision AND b.track_id=p.second_id
                WHERE current;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP VIEW recognition.live, recognition.coverage;
            DROP TABLE recognition.predictions, recognition.events, recognition.modes, recognition.fingerprints;
            DROP INDEX catalog.recording_title, catalog.recording_previous;
            DROP FUNCTION recognition.names;
            """);
}
