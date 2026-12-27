using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227070000_RecordingTrials")]
public sealed class RecordingTrials : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE recognition.trial_families (
                trial uuid REFERENCES recognition.trials, family text,
                PRIMARY KEY(trial,family)
            );
            CREATE INDEX sampled_family ON recognition.trial_families(family);

            -- Только оператор БД задаёт план и список семейств. Веб-клиент не может выдать себе допуск.
            CREATE PROCEDURE recognition.plan_trial(version_name text, test_case text, decision_kind text,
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

            CREATE PROCEDURE recognition.record_regression(trial_id uuid, report text, mixed_groups int, wrong_pairs bigint,
                mandatory_passed boolean) LANGUAGE plpgsql AS $$
            DECLARE
                reviewed recognition.trials;
            BEGIN
                PERFORM pg_advisory_xact_lock(34001,1);
                IF nullif(trim(report),'') IS NULL OR mixed_groups IS NULL OR wrong_pairs IS NULL
                    OR mixed_groups<0 OR wrong_pairs<0 OR mandatory_passed IS NULL THEN
                    RAISE EXCEPTION 'Нужен отчёт об обязательных сценариях и составе групп';
                END IF;
                SELECT * INTO STRICT reviewed FROM recognition.trials WHERE id=trial_id AND current;
                IF reviewed.regression_report IS NOT NULL THEN
                    RAISE EXCEPTION 'Проверка уже зарегистрирована';
                END IF;
                IF mandatory_passed AND mixed_groups=0 AND wrong_pairs=0 THEN
                    UPDATE recognition.trials SET regression_report=report WHERE id=trial_id;
                ELSE
                    -- Обязательные сценарии проверяют версию целиком. Повторный допуск требует нового контроля.
                    UPDATE recognition.trials SET current=false WHERE algorithm=reviewed.algorithm AND current;
                    UPDATE recognition.modes SET mode='observe',allowed=ARRAY[]::text[]
                        WHERE algorithm=reviewed.algorithm AND mode='active';
                END IF;
                INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
                    VALUES(current_user,'regression',reviewed.algorithm,reviewed.scenario,
                        reviewed.kind||' · '||report||' · '||mandatory_passed||' · '||mixed_groups||' / '||wrong_pairs);
            END $$;

            CREATE FUNCTION recognition.recheck() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                ids uuid[];
            BEGIN
                IF TG_TABLE_NAME='links' THEN
                    ids := CASE TG_OP WHEN 'DELETE' THEN ARRAY[OLD.a,OLD.b]
                        WHEN 'UPDATE' THEN ARRAY[OLD.a,OLD.b,NEW.a,NEW.b]
                        ELSE ARRAY[NEW.a,NEW.b] END;
                ELSE
                    ids := ARRAY[NEW.revision];
                END IF;
                UPDATE recognition.jobs SET generation=generation+1,attempts=0,error=NULL,
                    state=CASE WHEN state='running' THEN state ELSE 'ready' END,
                    due=CASE WHEN state='running' THEN due ELSE now() END
                WHERE revision=ANY(ids);
                RETURN NULL;
            END $$;
            CREATE TRIGGER recheck_id AFTER UPDATE OF external_id ON recognition.contents
                FOR EACH ROW EXECUTE FUNCTION recognition.recheck();
            CREATE TRIGGER recheck_link AFTER INSERT OR UPDATE OR DELETE ON recognition.links
                FOR EACH ROW EXECUTE FUNCTION recognition.recheck();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP PROCEDURE recognition.plan_trial, recognition.record_regression;
            DROP TABLE recognition.trial_families;
            DROP TRIGGER recheck_link ON recognition.links;
            DROP TRIGGER recheck_id ON recognition.contents;
            DROP FUNCTION recognition.recheck();
            """);
}
