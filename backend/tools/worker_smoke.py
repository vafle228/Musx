"""Run on a disposable Docker Compose project with synthetic audio only.

    python backend/tools/worker_smoke.py

The script builds local API and Worker images, applies migrations to its own empty
PostgreSQL volume and removes that project's containers and volume on exit.
"""

import argparse
from email.utils import formatdate
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time
import urllib.error
import urllib.request


ROOT = Path(__file__).resolve().parents[2]
PROJECT = "mx035audio-" + secrets.token_hex(6)
TOKEN = secrets.token_hex(24)
ENV = {
    **os.environ,
    "MUSX_IMAGE_PREFIX": "mx035audio",
    "MUSX_VERSION": "smoke",
    "MUSX_ANALYZE_YOUTUBE": "true",
    "MUSX_ANALYZE_YANDEX": "false",
    "MUSX_ANALYSIS_SECRET": TOKEN,
    "MUSX_ANALYSIS_LOAD": "1",
    "MUSX_WORKER_CPUS": "1",
    "POSTGRES_PORT": "0",
    "POSTGRES_DB": "smoke",
    "POSTGRES_USER": "smoke",
    "POSTGRES_PASSWORD": secrets.token_hex(24),
}


def compose(*args, capture=False, timeout=90):
    command = [
        "docker", "compose", "--project-name", PROJECT, "--env-file", ".env.example",
        "-f", "compose.yaml", "-f", "compose.override.yaml", "-f", str(overlay), *args,
    ]
    return subprocess.run(command, cwd=ROOT, env=ENV, check=True, timeout=timeout,
                          stdout=subprocess.PIPE if capture else None).stdout


def sql(query):
    return compose("exec", "-T", "postgres", "psql", "-U", "smoke", "-d", "smoke",
                   "-XAtq", "-v", "ON_ERROR_STOP=1", "-c", query, capture=True).decode().strip()


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def wait_for(predicate, message):
    deadline = time.monotonic() + 35
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.5)
    raise TimeoutError(message)


def worker_url():
    # Docker may assign another ephemeral port on restart.
    return "http://" + compose("port", "worker", "8080", capture=True).decode().strip()


def health():
    try:
        with urllib.request.urlopen(worker_url() + "/health", timeout=2) as response:
            return response.status == 200
    except (OSError, urllib.error.URLError):
        return False


class WorkerClient:
    def __init__(self):
        self.url = worker_url()
        self.revisions = json.loads(sql("SELECT json_object_agg(track_id,revision) FROM recognition.contents"))
        # Use the Docker clock. Reusing the connection details keeps the whole batch within the audio TTL.
        self.offset = float(sql("SELECT extract(epoch FROM clock_timestamp())")) - time.monotonic()

    def post(self, track, start, content, expected=202, ttl=60):
        deadline = time.monotonic() + self.offset + ttl
        request = urllib.request.Request(
            f"{self.url}/fragments/{self.revisions[track]}/{start}?trackId={track}",
            data=content, headers={"Authorization": "Bearer " + TOKEN, "Content-Type": "audio/mpeg",
                                   "Expires": formatdate(deadline, usegmt=True)},
        )
        try:
            with urllib.request.urlopen(request, timeout=10) as response:
                status = response.status
        except urllib.error.HTTPError as error:
            status = error.code
        check(status == expected, f"{track} expected HTTP {expected}, got {status}")



def idle():
    state = sql("SELECT string_agg(state, ',') FROM recognition.jobs")
    check("failed" not in state, "Analysis failed")
    return bool(state) and all(item == "waiting" for item in state.split(","))


def coverage():
    return json.loads(sql("""
        SELECT json_object_agg(track_id, coalesce(covered_ms,0))
        FROM recognition.contents LEFT JOIN recognition.coverage USING(revision)
    """))


def probe(frequency, seconds=8):
    signal = f"aevalsrc=sin(2*PI*({frequency}+30*t)*t)*(0.3+0.2*sin(5*t)):s=44100"
    return compose("exec", "-T", "worker", "ffmpeg", "-hide_banner", "-loglevel", "error",
                   "-f", "lavfi", "-i", signal, "-t", str(seconds), "-ac", "2", "-c:a", "libmp3lame",
                   "-b:a", "128k", "-f", "mp3", "pipe:1", capture=True)


def check_load():
    # Optional on a quiet machine. Linux reports all CPUs, but the container is limited to one.
    wait_for(health, "Worker did not become healthy")
    part = probe(450)
    wait_for(lambda: sql("SELECT NOT paused FROM recognition.worker") == "t", "Baseline exceeds load limit")
    compose("exec", "-d", "worker", "timeout", "15s", "ffmpeg", "-nostdin", "-loglevel", "error",
            "-f", "lavfi", "-i", "anullsrc", "-threads", "1", "-filter_threads", "1", "-f", "null", "-")
    wait_for(lambda: sql("SELECT paused FROM recognition.worker") == "t", "Load did not trigger a pause")
    sql("""
        WITH r AS (INSERT INTO catalog.recordings(origin) VALUES ('load-track') RETURNING *)
        INSERT INTO catalog.publications(track_id, recording_id, title, artist, duration_ms,
            kind, observed_at, public_at)
        SELECT origin, id, origin, 'Load test', 8000, 'music', now(), now() FROM r
    """)
    client = WorkerClient()
    client.post("load-track", 0, part)
    wait_for(lambda: sql("""
        SELECT paused AND heartbeat>queued_at AND state='ready' AND lease IS NULL
            AND attempts=0 AND processed=0 AND NOT EXISTS(SELECT FROM recognition.fingerprints)
        FROM recognition.worker CROSS JOIN recognition.jobs
    """) == "t", "The worker did not leave the new fragment queued during overload")
    print("Under load: paused, ready, no lease, no attempts, no fingerprints", flush=True)
    wait_for(idle, "Worker did not resume after load returned to normal")
    check(sql("SELECT NOT paused AND processed=1 FROM recognition.worker") == "t", "Unexpected resumption")
    check(coverage()["load-track"] == 8000, "Worker lost audio while paused")
    print("After load: resumed, processed once, 8000 ms covered", flush=True)


def check_mix():
    # The fingerprint insertion order is observed only in this disposable database.
    sql("""
        WITH r AS (
            INSERT INTO catalog.recordings(origin) VALUES ('long-mix'), ('short') RETURNING *
        )
        INSERT INTO catalog.publications(track_id, recording_id, title, artist, duration_ms,
            kind, observed_at, public_at)
        SELECT origin, id, origin, 'Load test', CASE origin WHEN 'long-mix' THEN 1200000 ELSE 8000 END,
            CASE origin WHEN 'long-mix' THEN 'mix' ELSE 'music' END, now(), now() FROM r;
        CREATE TABLE analysis_order (seq bigint GENERATED ALWAYS AS IDENTITY, track text, start_ms int);
        CREATE FUNCTION log_fragment() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO analysis_order(track,start_ms)
            SELECT track_id,NEW.start_ms FROM recognition.contents WHERE revision=NEW.revision;
            RETURN NEW;
        END $$;
        CREATE TRIGGER observe_insert AFTER INSERT ON recognition.fingerprints
            FOR EACH ROW EXECUTE FUNCTION log_fragment()
    """)
    wait_for(idle, "Mix metadata jobs did not finish")
    part = probe(450, 25)
    short = probe(220)
    client = WorkerClient()
    for start in range(0, 600000, 25000):
        client.post("long-mix", start, part)
    wait_for(idle, "First half of the mix did not finish")
    halfway = coverage()
    check(600000 <= halfway["long-mix"] < 600200, "First half of the mix is incomplete")

    compose("restart", "worker")
    wait_for(health, "Worker did not restart during the mix")
    check(coverage() == halfway, "Mix coverage changed during restart")
    client = WorkerClient()
    client.post("long-mix", 0, part)
    wait_for(idle, "Replay of first mix fragment did not finish")
    check(coverage() == halfway, "Replay changed the mix coverage")

    # Hold both test leases while uploading so the worker must choose between two ready jobs.
    sql("""
        UPDATE recognition.jobs j SET state='running',lease=gen_random_uuid(),due=now()+interval '5 minutes',
            queued_at=now()-CASE c.track_id WHEN 'long-mix' THEN interval '2 seconds' ELSE interval '1 second' END
        FROM recognition.contents c WHERE c.revision=j.revision AND c.track_id IN ('long-mix','short')
    """)
    for start in range(600000, 1200000, 25000):
        client.post("long-mix", start, part)
    client.post("short", 0, short)
    sql("""
        UPDATE recognition.jobs j SET state='ready',lease=NULL,due=now()
        FROM recognition.contents c WHERE c.revision=j.revision AND c.track_id IN ('long-mix','short')
    """)
    wait_for(idle, "Worker failed to drain both jobs")
    final = coverage()
    check(final["long-mix"] == 1200000 and final["short"] == 8000, "Incomplete final coverage")
    order = sql("SELECT track || '/' || start_ms FROM analysis_order ORDER BY seq").splitlines()
    expected = [f"long-mix/{start}" for start in range(0, 1200000, 25000)]
    expected.insert(25, "short/0")
    check(order == expected, f"Incorrect processing order or duplicate fragment: {order}")
    print("Mix in ms", halfway["long-mix"], "->", final["long-mix"], "processing order", order[24:27], flush=True)


def run():
    wait_for(health, "Worker did not become healthy")
    check(sql("SELECT to_regprocedure('recognition.register_version(text)') IS NOT NULL") == "t",
          "RecordingUpgrade migration was not applied")
    sql("""
        WITH r AS (
            INSERT INTO catalog.recordings(origin)
            VALUES ('smoke-a'), ('smoke-b'), ('ym:123') RETURNING *
        )
        INSERT INTO catalog.publications(track_id, recording_id, title, artist, duration_ms,
            kind, observed_at, public_at)
        SELECT origin, id, origin, 'Synthetic', 16000, 'music', now(), now() FROM r
    """)
    wait_for(idle, "Initial metadata jobs did not finish")
    post = WorkerClient().post
    first = probe(300)
    post("ym:123", 0, first, expected=401)
    post("smoke-a", 0, first, expected=429, ttl=-1)
    check(coverage()["smoke-a"] == 0, "Expired fragment acquired coverage")
    for track in ("smoke-a", "smoke-b"):
        post(track, 0, first)
    wait_for(idle, "First fragment jobs did not finish")
    initial = coverage()
    check(initial["ym:123"] == 0, "Disabled source acquired coverage")
    check(8000 <= initial["smoke-a"] <= 8200, "First fragment duration is wrong")
    check(initial["smoke-a"] == initial["smoke-b"], "Coverage differs between copies")
    print("First pass in ms", initial, flush=True)

    compose("stop", "worker")
    # Reproduce a lease left behind by a stopped process without waiting two minutes.
    sql("""
        UPDATE recognition.jobs SET state='running', lease=gen_random_uuid(), due=now()-interval '1 second'
        WHERE revision=(SELECT revision FROM recognition.contents WHERE track_id='smoke-a')
    """)
    compose("start", "worker")
    wait_for(health, "Worker did not recover after restart")
    wait_for(idle, "Expired job lease was not recovered")
    check(coverage() == initial, "Worker lost progress after restart")
    post = WorkerClient().post
    post("smoke-a", 0, first)
    wait_for(idle, "Duplicate delivery did not finish")
    check(coverage() == initial, "Duplicate delivery changed coverage")
    second = probe(800)
    for track in ("smoke-a", "smoke-b"):
        post(track, 8000, second)
    wait_for(idle, "Second fragment jobs did not finish")

    final = coverage()
    check(final["ym:123"] == 0, "Disabled source acquired coverage after restart")
    check(final["smoke-a"] == 16000, "Final duration is wrong")
    check(final["smoke-a"] == final["smoke-b"], "Copies did not resume from the same point")
    check(sql("SELECT count(*) FROM recognition.fingerprints") == "4", "Unexpected fingerprint count")
    prediction = sql("""
        SELECT outcome FROM recognition.predictions
        WHERE first_id='smoke-a' AND second_id='smoke-b' AND current
    """)
    check(prediction == "same", f"Unexpected prediction {prediction!r}")
    check(sql("SELECT count(*) FROM catalog.decisions") == "0", "Observation wrote a manual decision")
    check(sql("SELECT count(*) FROM catalog.recognition_decisions") == "0", "Observation applied a prediction")
    recordings = sql("SELECT count(DISTINCT recording_id) FROM catalog.visible")
    check(recordings == "3", "Observation changed recording groups")
    print("After restart in ms", final, "prediction", prediction, "distinct recordings", recordings, flush=True)
    check_mix()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--local-tag", help="Use existing mx035audio-api and mx035audio-worker images instead of building")
    parser.add_argument("--check-load", type=float, metavar="LIMIT",
                        help="Run only the 15-second, one-CPU overload check at this Linux load fraction")
    args = parser.parse_args()
    if args.check_load is not None:
        if not 0 < args.check_load <= 1:
            parser.error("Load limit must be greater than zero and at most one")
        ENV["MUSX_ANALYSIS_LOAD"] = str(args.check_load)
    with tempfile.TemporaryDirectory() as directory:
        overlay = Path(directory) / "worker-port.yaml"
        overlay.write_text('services:\n  worker:\n    ports: ["127.0.0.1::8080"]\n', encoding="utf-8")
        if args.local_tag:
            ENV["MUSX_VERSION"] = args.local_tag
        else:
            compose("build", "api", "worker", timeout=1800)
        try:
            compose("up", "-d", "--no-build", "worker", timeout=180)
            if args.check_load is None:
                run()
            else:
                check_load()
        except Exception:
            compose("logs", "--tail", "60", "worker", "migrate")
            print(sql("SELECT state, attempts, error FROM recognition.jobs"))
            raise
        finally:
            compose("down", "--volumes")
