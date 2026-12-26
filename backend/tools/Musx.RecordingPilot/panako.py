"""Optional Linux comparison of the same synthetic A/B pairs with Panako 2.1."""
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time


def run(work, action, inputs):
    command = [
        "java", f"-Duser.home={work}", f"-Djava.io.tmpdir={work}",
        "--add-opens", "java.base/java.nio=ALL-UNNAMED",
        "--add-exports", "java.base/sun.nio.ch=ALL-UNNAMED",
        "-jar", "panako.jar", "STRATEGY=PANAKO", "AVAILABLE_PROCESSORS=1",
        "PANAKO_CACHE_TO_FILE=FALSE", "PANAKO_USE_CACHED_PRINTS=FALSE",
        f"PANAKO_LMDB_FOLDER={work}/db", action, *sorted(inputs)
    ]
    started = time.monotonic()
    result = subprocess.run(command, cwd=work, env=dict(os.environ, HOME=str(work), LC_ALL="C"),
                            text=True, capture_output=True, timeout=300)
    if result.returncode or "Exception" in result.stderr:
        raise RuntimeError(f"Panako {action} failed. Check JRE, FFmpeg and the input files.")
    print(f"{action} files={len(inputs)} seconds={time.monotonic() - started:.2f}")
    return list(csv.reader(result.stdout.splitlines(), delimiter=";"))


def matches(rows, queries):
    found = {}
    processed = set()
    for row in rows:
        if len(row) != 13 or not row[0].strip().isdigit():
            continue
        b = Path(row[2].strip()).name
        processed.add(b)
        if row[5].strip() == "null":
            continue
        a = Path(row[5].strip()).name
        found[a, b] = {
            "timeFactor": float(row[10].strip(" %")), "frequencyFactor": float(row[11].strip(" %")),
            "secondsWithMatch": float(row[12]), "score": int(row[9]),
            "spanA": float(row[8]) - float(row[7]), "spanB": float(row[4]) - float(row[3])
        }
    if processed != queries:
        raise ValueError("Incomplete Panako query output")
    return found


def compare(directory, jar):
    rows = json.loads((directory / "results.json").read_text(encoding="utf-8"))["Results"]
    pairs = {}
    for row in rows:
        pair = row["Pair"]
        if pair["HasAudioB"]:
            pairs[pair["Id"]] = tuple(f'{pair["Seed"]}-{pair[side]}.wav' for side in ("A", "B"))

    references = {a for a, b in pairs.values()}
    queries = {b for a, b in pairs.values()}
    with tempfile.TemporaryDirectory() as temp:
        work = Path(temp)
        shutil.copyfile(jar, work / "panako.jar")
        for name in references | queries:
            if not name.isascii() or not name.removesuffix(".wav").replace("-", "").isalnum():
                raise ValueError("Unexpected synthetic file name")
            shutil.copyfile(directory / "samples" / name, work / name)
        stored = run(work, "store", references)
        if {row[1].strip() for row in stored if len(row) == 5} != references:
            raise ValueError("Incomplete Panako index")
        found = matches(run(work, "query", queries), queries)

    details = []
    for row in rows:
        pair = row["Pair"]
        match = found.get(pairs.get(pair["Id"]))
        copy = bool(match and match["secondsWithMatch"] >= 0.9
                    and 0.98 <= match["timeFactor"] <= 1.02 and 0.98 <= match["frequencyFactor"] <= 1.02
                    and all(match["span" + side] * 1000 >= 0.8 * row[side]["DurationMs"] for side in ("A", "B")))
        details.append(dict(id=pair["Id"], match=match, copy=copy, expected=pair["Expected"],
                            eligible=pair["Eligible"]))
    print("hits", sum(d["match"] is not None for d in details),
          "eligible misses in selection", sum(d["eligible"] and not d["match"] for d in details),
          "correct", sum(d["copy"] and d["expected"] == "Copy" for d in details),
          "errors", sum(d["copy"] and d["expected"] not in ("Copy", "Unknown") for d in details))
    (directory / "panako.json").write_text(json.dumps(details, indent=2), encoding="utf-8")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("python3 panako.py <pilot-output> <Panako-2.1-all.jar>")
    compare(Path(sys.argv[1]), Path(sys.argv[2]))
