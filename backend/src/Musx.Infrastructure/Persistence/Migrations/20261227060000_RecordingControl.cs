using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227060000_RecordingControl")]
public sealed class RecordingControl : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- Допуск одного вида обработки не распространяется на остальные или на сочетание признаков.
            CREATE VIEW recognition.scenarios AS
            SELECT kind||'/'||platform AS scenario
            FROM unnest(ARRAY['music','mix','version','remix','remaster','live','cover','acoustic',
                'slowed','sped','nightcore','reverb','boosted','spatial','mashup','edit','clean','combined']) kind
            CROSS JOIN unnest(ARRAY['youtube','yandex','cross']) platform;
            INSERT INTO recognition.modes(algorithm,scenario)
            SELECT 'stereo-1',scenario FROM recognition.scenarios ON CONFLICT DO NOTHING;

            CREATE TABLE recognition.exposures (
                first_id text, second_id text, reviewer uuid,
                seen_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                PRIMARY KEY(first_id, second_id, reviewer)
            );
            CREATE TABLE recognition.labels (
                prediction uuid REFERENCES recognition.predictions,
                reviewer uuid, answer text NOT NULL CHECK(answer IN
                    ('same','different','derivedA','derivedB','work','unknown')),
                treatment text, comment text,
                independent boolean NOT NULL,
                saved_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                PRIMARY KEY(prediction,reviewer)
            );
            -- Ответ сам по себе никогда не открывает допуск. Семейства фиксируются до случайного отбора.
            CREATE TABLE recognition.families (
                track_id text PRIMARY KEY,
                family text NOT NULL,
                dataset text NOT NULL CHECK(dataset IN ('training','control','regression')),
                UNIQUE(track_id,family,dataset)
            );
            CREATE TABLE recognition.alerts (
                algorithm text, scenario text,
                max_merges integer NOT NULL DEFAULT 50 CHECK(max_merges>0),
                max_members integer NOT NULL DEFAULT 20 CHECK(max_members>1),
                max_conflicts integer NOT NULL DEFAULT 3 CHECK(max_conflicts>0),
                max_errors integer NOT NULL DEFAULT 2 CHECK(max_errors>0),
                PRIMARY KEY(algorithm,scenario),
                FOREIGN KEY(algorithm,scenario) REFERENCES recognition.modes
            );
            CREATE TABLE recognition.contradictions (
                id uuid PRIMARY KEY REFERENCES recognition.predictions,
                at timestamptz NOT NULL DEFAULT clock_timestamp()
            );
            CREATE TABLE recognition.trials (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                algorithm text NOT NULL, scenario text NOT NULL,
                kind text NOT NULL CHECK(kind IN ('same','different','source')),
                planned integer NOT NULL CHECK(planned BETWEEN 1 AND 100000),
                created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                evaluate_at timestamptz NOT NULL CHECK(evaluate_at > created_at),
                regression_report text,
                current boolean NOT NULL DEFAULT true,
                FOREIGN KEY(algorithm,scenario) REFERENCES recognition.modes
            );
            CREATE UNIQUE INDEX current_trial ON recognition.trials(algorithm,scenario,kind) WHERE current;
            CREATE TABLE recognition.sample (
                trial uuid REFERENCES recognition.trials, prediction uuid REFERENCES recognition.predictions,
                family text NOT NULL, PRIMARY KEY(trial,prediction), UNIQUE(trial,family)
            );
            CREATE TABLE recognition.reference_copies (
                algorithm text NOT NULL, scenario text NOT NULL,
                first_revision uuid NOT NULL, second_revision uuid NOT NULL, sufficient boolean NOT NULL,
                PRIMARY KEY(algorithm,scenario,first_revision,second_revision)
            );
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE recognition.alerts, recognition.contradictions,
                recognition.reference_copies, recognition.sample, recognition.trials,
                recognition.families, recognition.labels, recognition.exposures;
            DROP VIEW recognition.scenarios;
            """);
}
