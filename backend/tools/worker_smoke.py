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


def post(track, start, content, expected=202, ttl=60):
    revision = sql(f"SELECT revision FROM recognition.contents WHERE track_id='{track}'")
    now = int(sql("SELECT extract(epoch FROM clock_timestamp())::bigint"))
    request = urllib.request.Request(
        f"{worker_url()}/fragments/{revision}/{start}?trackId={track}",
        data=content, headers={"Authorization": "Bearer " + TOKEN, "Content-Type": "audio/mpeg",
                               "Expires": formatdate(now + ttl, usegmt=True)},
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
    return state == "waiting,waiting,waiting"


def coverage():
    return json.loads(sql("""
        SELECT json_object_agg(track_id, coalesce(covered_ms,0))
        FROM recognition.contents LEFT JOIN recognition.coverage USING(revision)
    """))


def probe(frequency):
    signal = f"aevalsrc=sin(2*PI*({frequency}+30*t)*t)*(0.3+0.2*sin(5*t)):s=44100"
    return compose("exec", "-T", "worker", "ffmpeg", "-hide_banner", "-loglevel", "error",
                   "-f", "lavfi", "-i", signal, "-t", "8", "-ac", "2", "-c:a", "libmp3lame",
                   "-b:a", "128k", "-f", "mp3", "pipe:1", capture=True)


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


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--local-tag", help="Use existing mx035audio-api and mx035audio-worker images instead of building")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as directory:
        overlay = Path(directory) / "worker-port.yaml"
        overlay.write_text('services:\n  worker:\n    ports: ["127.0.0.1::8080"]\n', encoding="utf-8")
        if args.local_tag:
            ENV["MUSX_VERSION"] = args.local_tag
        else:
            compose("build", "api", "worker", timeout=1800)
        try:
            compose("up", "-d", "--no-build", "worker", timeout=180)
            run()
        except Exception:
            compose("logs", "--tail", "60", "worker", "migrate")
            print(sql("SELECT state, attempts, error FROM recognition.jobs"))
            raise
        finally:
            compose("down", "--volumes")
