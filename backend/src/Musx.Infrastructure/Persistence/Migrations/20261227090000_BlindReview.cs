using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227090000_BlindReview")]
public sealed class BlindReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- Дополнение кодера за концом записи не компенсирует пропуски внутри неё.
            CREATE OR REPLACE VIEW recognition.coverage AS
            SELECT revision, algorithm,
                sum(greatest(0,least(upper(part),p.duration_ms)-lower(part)))::bigint AS covered_ms
            FROM (SELECT revision, algorithm, unnest(range_agg(int4range(start_ms,end_ms))) AS part
                  FROM recognition.fingerprints GROUP BY revision,algorithm) ranges
            JOIN recognition.contents USING(revision) JOIN catalog.publications p USING(track_id)
            GROUP BY revision,algorithm;

            CREATE INDEX prediction_pair ON recognition.predictions(first_id,second_id);

            -- Обновление уверенности или исхода не должно менять запланированный контроль.
            -- После смены ревизии старую пару уже нельзя проверять по новой фонограмме.
            CREATE VIEW recognition.review_queue AS
            WITH pinned AS (
                SELECT DISTINCT s.prediction FROM recognition.sample s
                JOIN recognition.trials t ON t.id=s.trial
                WHERE t.current AND t.evaluate_at>now()
            ), samples AS (
                SELECT p.* FROM pinned s JOIN recognition.predictions p ON p.id=s.prediction
                JOIN recognition.contents a ON a.revision=p.first_revision AND a.track_id=p.first_id
                JOIN recognition.contents b ON b.revision=p.second_revision AND b.track_id=p.second_id
                WHERE NOT a.content_changed AND NOT b.content_changed
            )
            SELECT s.*,true AS pinned,true AS blind FROM samples s
            UNION ALL
            SELECT p.*,false,NOT EXISTS(SELECT FROM samples s
                WHERE s.first_revision=p.first_revision AND s.second_revision=p.second_revision)
            FROM recognition.predictions p
            JOIN recognition.contents a ON a.revision=p.first_revision AND a.track_id=p.first_id
            JOIN recognition.contents b ON b.revision=p.second_revision AND b.track_id=p.second_id
            WHERE p.current AND NOT EXISTS(SELECT FROM pinned s WHERE s.prediction=p.id)
                AND (p.outcome='conflict' OR NOT a.content_changed AND NOT b.content_changed);

            CREATE OR REPLACE PROCEDURE recognition.plan_trial(version_name text, test_case text, decision_kind text,
                sample_size int, deadline timestamptz) LANGUAGE plpgsql AS $$
            DECLARE
                trial_id uuid;
                selected_count int := 0;
                item record;
            BEGIN
                PERFORM pg_advisory_xact_lock(34001,1);
                IF NOT EXISTS(SELECT FROM recognition.modes WHERE algorithm=version_name AND scenario=test_case
                        AND mode='observe')
                   OR EXISTS(SELECT FROM recognition.trials WHERE algorithm=version_name AND scenario=test_case
                        AND kind=decision_kind AND current AND evaluate_at>now()) THEN
                    RAISE EXCEPTION 'Предыдущий контроль ещё идёт или сценарий не в наблюдении';
                END IF;
                IF EXISTS(SELECT FROM recognition.families GROUP BY family HAVING count(DISTINCT dataset)>1) THEN
                    RAISE EXCEPTION 'Варианты одного произведения оказались в разных наборах';
                END IF;

                UPDATE recognition.trials SET current=false WHERE algorithm=version_name AND scenario=test_case
                    AND kind=decision_kind AND current;
                INSERT INTO recognition.trials(algorithm,scenario,kind,planned,evaluate_at)
                    VALUES(version_name,test_case,decision_kind,sample_size,deadline) RETURNING id INTO trial_id;

                -- У ошибочного объединения могут быть два разных семейства. В выборке занимаем оба.
                FOR item IN
                    SELECT a.family AS first_family,b.family AS second_family,p.id
                    FROM recognition.review_queue p
                    JOIN recognition.families a ON a.track_id=p.first_id
                    JOIN recognition.families b ON b.track_id=p.second_id AND b.dataset='control'
                    WHERE p.current AND p.blind AND p.algorithm=version_name AND p.scenario=test_case AND a.dataset='control'
                      AND CASE decision_kind
                          WHEN 'same' THEN outcome='same'
                          WHEN 'different' THEN outcome IN ('different','derivedA','derivedB')
                          WHEN 'source' THEN outcome IN ('derivedA','derivedB') ELSE false END
                      AND NOT EXISTS(SELECT FROM recognition.exposures e
                          WHERE e.first_id=p.first_id AND e.second_id=p.second_id)
                      AND NOT EXISTS(SELECT FROM recognition.labels l JOIN recognition.predictions prior ON prior.id=l.prediction
                          WHERE prior.first_id=p.first_id AND prior.second_id=p.second_id)
                      AND NOT EXISTS(SELECT FROM recognition.trial_families s JOIN recognition.trials t ON t.id=s.trial
                          WHERE s.family IN (a.family,b.family) AND (t.kind=decision_kind OR t.algorithm<>version_name))
                    ORDER BY random()
                LOOP
                    CONTINUE WHEN EXISTS(SELECT FROM recognition.trial_families
                        WHERE trial=trial_id AND family IN (item.first_family,item.second_family));
                    INSERT INTO recognition.sample(trial,prediction,family) VALUES(trial_id,item.id,item.first_family);
                    INSERT INTO recognition.trial_families(trial,family)
                        SELECT DISTINCT trial_id, unnest(ARRAY[item.first_family,item.second_family]);
                    selected_count := selected_count + 1;
                    EXIT WHEN selected_count=sample_size;
                END LOOP;
                IF selected_count<>sample_size THEN
                    RAISE EXCEPTION 'Недостаточно независимых семейств для запланированной выборки';
                END IF;
                INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
                    VALUES(current_user,'plan',version_name,test_case,decision_kind||' · '||sample_size||' · '||deadline);
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE OR REPLACE PROCEDURE recognition.plan_trial(version_name text, test_case text, decision_kind text,
                sample_size int, deadline timestamptz) LANGUAGE plpgsql AS $$
            DECLARE
                trial_id uuid;
                selected_count int := 0;
                item record;
            BEGIN
                PERFORM pg_advisory_xact_lock(34001,1);
                IF NOT EXISTS(SELECT FROM recognition.modes WHERE algorithm=version_name AND scenario=test_case
                        AND mode='observe')
                   OR EXISTS(SELECT FROM recognition.trials WHERE algorithm=version_name AND scenario=test_case
                        AND kind=decision_kind AND current AND evaluate_at>now()) THEN
                    RAISE EXCEPTION 'Предыдущий контроль ещё идёт или сценарий не в наблюдении';
                END IF;
                IF EXISTS(SELECT FROM recognition.families GROUP BY family HAVING count(DISTINCT dataset)>1) THEN
                    RAISE EXCEPTION 'Варианты одного произведения оказались в разных наборах';
                END IF;

                UPDATE recognition.trials SET current=false WHERE algorithm=version_name AND scenario=test_case
                    AND kind=decision_kind AND current;
                INSERT INTO recognition.trials(algorithm,scenario,kind,planned,evaluate_at)
                    VALUES(version_name,test_case,decision_kind,sample_size,deadline) RETURNING id INTO trial_id;

                -- У ошибочного объединения могут быть два разных семейства. В выборке занимаем оба.
                FOR item IN
                    SELECT a.family AS first_family,b.family AS second_family,p.id
                    FROM recognition.live p
                    JOIN recognition.families a ON a.track_id=p.first_id
                    JOIN recognition.families b ON b.track_id=p.second_id AND b.dataset='control'
                    WHERE p.algorithm=version_name AND p.scenario=test_case AND a.dataset='control'
                      AND CASE decision_kind
                          WHEN 'same' THEN outcome='same'
                          WHEN 'different' THEN outcome IN ('different','derivedA','derivedB')
                          WHEN 'source' THEN outcome IN ('derivedA','derivedB') ELSE false END
                      AND NOT EXISTS(SELECT FROM recognition.exposures e
                          WHERE e.first_id=p.first_id AND e.second_id=p.second_id)
                      AND NOT EXISTS(SELECT FROM recognition.labels l WHERE l.prediction=p.id)
                      AND NOT EXISTS(SELECT FROM recognition.trial_families s JOIN recognition.trials t ON t.id=s.trial
                          WHERE s.family IN (a.family,b.family) AND (t.kind=decision_kind OR t.algorithm<>version_name))
                    ORDER BY random()
                LOOP
                    CONTINUE WHEN EXISTS(SELECT FROM recognition.trial_families
                        WHERE trial=trial_id AND family IN (item.first_family,item.second_family));
                    INSERT INTO recognition.sample(trial,prediction,family) VALUES(trial_id,item.id,item.first_family);
                    INSERT INTO recognition.trial_families(trial,family)
                        SELECT DISTINCT trial_id, unnest(ARRAY[item.first_family,item.second_family]);
                    selected_count := selected_count + 1;
                    EXIT WHEN selected_count=sample_size;
                END LOOP;
                IF selected_count<>sample_size THEN
                    RAISE EXCEPTION 'Недостаточно независимых семейств для запланированной выборки';
                END IF;
                INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
                    VALUES(current_user,'plan',version_name,test_case,decision_kind||' · '||sample_size||' · '||deadline);
            END $$;

            DROP VIEW recognition.review_queue;
            DROP INDEX recognition.prediction_pair;

            CREATE OR REPLACE VIEW recognition.coverage AS
            SELECT revision, algorithm, sum(upper(part)-lower(part))::bigint AS covered_ms
            FROM (SELECT revision, algorithm, unnest(range_agg(int4range(start_ms,end_ms))) AS part
                  FROM recognition.fingerprints GROUP BY revision,algorithm) ranges GROUP BY revision,algorithm;
            """);
}
