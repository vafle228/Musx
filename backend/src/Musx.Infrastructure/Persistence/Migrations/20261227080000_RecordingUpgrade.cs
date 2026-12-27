using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227080000_RecordingUpgrade")]
public sealed class RecordingUpgrade : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- Ранжирование без учётных записей и истории слушателей. Новое задание обгоняет старое
            -- не более чем на 30 секунд, даже при непрерывном потоке коротких песен.
            CREATE INDEX jobs_priority ON recognition.jobs
                (((queued_at AT TIME ZONE 'UTC') - priority * interval '10 seconds'),revision)
                WHERE state IN ('ready','running');
            CREATE PROCEDURE recognition.register_version(version_name text) LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(34001,1);
                IF EXISTS(SELECT FROM recognition.modes WHERE algorithm=version_name) THEN
                    RETURN;
                END IF;
                INSERT INTO recognition.modes(algorithm,scenario)
                SELECT version_name,scenario FROM recognition.scenarios;
                WITH earlier AS (
                    SELECT revision,max(CASE outcome WHEN 'conflict' THEN 3
                        WHEN 'unknown' THEN 2 WHEN 'insufficient' THEN 2 ELSE 0 END) AS ranking
                    FROM recognition.live, LATERAL unnest(ARRAY[first_revision,second_revision]) AS ids(revision)
                    GROUP BY revision
                )
                UPDATE recognition.jobs j SET state='ready',generation=generation+1,lease=NULL,
                    queued_at=now(),due=now(),error=NULL,attempts=0,
                    priority=greatest(coalesce(e.ranking,0),CASE WHEN EXISTS(SELECT FROM recognition.fingerprints f
                        WHERE f.revision=c.revision) THEN 1 ELSE 0 END)
                FROM recognition.contents c LEFT JOIN earlier e USING(revision)
                WHERE c.revision=j.revision;
                INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
                    VALUES('worker','observe',version_name,'*','Начало перепроверки новой версией');
            END $$;

            -- Удаление старых отпечатков — отдельный шаг после проверки перехода.
            CREATE PROCEDURE recognition.retire_fingerprints(previous text, replacement text) LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(34001,1);
                IF previous=replacement OR EXISTS(SELECT FROM recognition.modes WHERE algorithm=previous AND mode<>'off')
                    OR NOT EXISTS(SELECT FROM recognition.modes WHERE algorithm=replacement AND mode='active') THEN
                    RAISE EXCEPTION 'Переход не подтверждён';
                END IF;
                WITH spans AS (
                    SELECT revision,range_agg(int4range(start_ms,end_ms)) AS periods
                    FROM recognition.fingerprints WHERE algorithm=replacement GROUP BY revision
                )
                DELETE FROM recognition.fingerprints old USING spans s WHERE old.algorithm=previous
                    AND old.revision=s.revision AND s.periods @> int4range(old.start_ms,old.end_ms);
                INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
                    VALUES(current_user,'retire',previous,'*','Проверенные участки заменены версией '||replacement);
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP PROCEDURE recognition.register_version, recognition.retire_fingerprints;
            DROP INDEX recognition.jobs_priority;
            """);
}
