using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227040000_RecordingDecisions")]
public sealed class RecordingDecisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            -- Ревизии здесь сохраняются даже после удаления отпечатков и закрытия публикации.
            CREATE TABLE catalog.recognition_decisions (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                first_id text NOT NULL,
                second_id text NOT NULL,
                first_revision uuid NOT NULL,
                second_revision uuid NOT NULL,
                decision text NOT NULL CHECK (decision IN ('same','different','review','derivedA','derivedB','work')),
                algorithm text,
                scenario text NOT NULL,
                actor text NOT NULL,
                reason text NOT NULL,
                decided_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                status text NOT NULL CHECK (status IN ('applied','suspended','conflict','rolled_back','superseded','stale')),
                active boolean GENERATED ALWAYS AS (status = 'applied') STORED,
                relation boolean GENERATED ALWAYS AS (decision IN ('derivedA','derivedB','work')) STORED,
                blocked boolean NOT NULL DEFAULT false,
                changed_by text NOT NULL,
                change_reason text NOT NULL,
                CHECK (first_id COLLATE "C" < second_id COLLATE "C")
            );
            CREATE UNIQUE INDEX recognition_current ON catalog.recognition_decisions (first_id, second_id, relation)
                WHERE status <> 'superseded';
            CREATE INDEX recognition_current_second ON catalog.recognition_decisions (second_id)
                WHERE status <> 'superseded';
            CREATE INDEX recognition_time ON catalog.recognition_decisions (decided_at DESC);
            CREATE TABLE catalog.recognition_history (
                seq bigint PRIMARY KEY GENERATED ALWAYS AS IDENTITY,
                id uuid NOT NULL REFERENCES catalog.recognition_decisions,
                at timestamptz NOT NULL DEFAULT clock_timestamp(),
                status text NOT NULL,
                actor text NOT NULL,
                reason text NOT NULL
            );
            CREATE INDEX recognition_history_decision ON catalog.recognition_history(id, seq);
            CREATE FUNCTION catalog.log_decision() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'INSERT' OR OLD.status <> NEW.status THEN
                    INSERT INTO catalog.recognition_history(id,status,actor,reason)
                    VALUES(NEW.id, NEW.status, NEW.changed_by, NEW.change_reason);
                END IF;
                RETURN NULL;
            END $$;
            CREATE TRIGGER log_recognition AFTER INSERT OR UPDATE OF status ON catalog.recognition_decisions
                FOR EACH ROW EXECUTE FUNCTION catalog.log_decision();

            -- Ручное решение из файла и из интерфейса проходит одну и ту же проверку всего графа.
            CREATE FUNCTION catalog.manual_override() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                UPDATE catalog.recognition_decisions SET status='superseded', blocked=false,
                    changed_by=NEW.source, change_reason=NEW.reason
                WHERE first_id=NEW.first_id AND second_id=NEW.second_id AND NOT relation AND status <> 'superseded';
                RETURN NULL;
            END $$;
            CREATE TRIGGER manual_override AFTER INSERT ON catalog.decisions
                FOR EACH ROW EXECUTE FUNCTION catalog.manual_override();

            CREATE FUNCTION catalog.expire_decisions() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                UPDATE catalog.recognition_decisions SET status='stale', changed_by='catalog',
                    change_reason='Закрытие доступа или смена версии публикации'
                WHERE (first_id=OLD.track_id OR second_id=OLD.track_id)
                    AND (algorithm IS NOT NULL OR relation) AND status IN ('applied','conflict');
                RETURN OLD;
            END $$;
            CREATE TRIGGER expire_decisions BEFORE DELETE ON recognition.contents
                FOR EACH ROW EXECUTE FUNCTION catalog.expire_decisions();

            CREATE VIEW catalog.effective_decisions AS
                SELECT first_id, second_id, decision FROM catalog.latest
                UNION ALL
                SELECT first_id, second_id, CASE WHEN blocked THEN 'review' ELSE decision END
                FROM catalog.recognition_decisions
                WHERE algorithm IS NOT NULL AND NOT relation AND (active OR blocked);

            -- При пересчёте удаляем только ссылки, созданные распознаванием, оставляя внешние данные на месте.
            ALTER TABLE catalog.originals ADD COLUMN decision_id uuid REFERENCES catalog.recognition_decisions;
            ALTER TABLE catalog.recording_works ADD COLUMN decision_id uuid REFERENCES catalog.recognition_decisions;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DELETE FROM catalog.originals WHERE decision_id IS NOT NULL;
            DELETE FROM catalog.recording_works WHERE decision_id IS NOT NULL;
            ALTER TABLE catalog.originals DROP COLUMN decision_id;
            ALTER TABLE catalog.recording_works DROP COLUMN decision_id;
            DROP VIEW catalog.effective_decisions;
            DROP TRIGGER expire_decisions ON recognition.contents;
            DROP TRIGGER manual_override ON catalog.decisions;
            DROP TRIGGER log_recognition ON catalog.recognition_decisions;
            DROP FUNCTION catalog.expire_decisions(), catalog.manual_override(), catalog.log_decision();
            DROP TABLE catalog.recognition_history, catalog.recognition_decisions;
            """);
}
