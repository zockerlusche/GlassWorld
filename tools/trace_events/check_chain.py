"""Check the cause chain of every family and life event in a run trace.

A1390 PR5, Bogen 34 R29, acceptance A2: every event of R29 must point to its causes - the
decider's requests it rests on (both consents for a partnership and a child), the core's check
that let it happen, and the random stream with the value drawn. The run trace
(``<world>/trace/day-NNNN.jsonl``, older days ``.jsonl.gz``; written by the game and
``headless --trace``) carries the causes on each event line and the decider's answers as ``ai``
lines with their request ids.

    python tools/trace_events/check_chain.py DIR

DIR is the world folder or its trace folder. Exit code 0: every event has a complete chain;
1: at least one has not (each is listed); 2: no trace found. R29 kinds the run did not
produce are listed as not yet produced.
"""

from __future__ import annotations

import argparse
import gzip
import json
import sys
from collections import Counter
from collections.abc import Iterator
from pathlib import Path
from typing import Any, cast

# The events of Bogen 34 R29, by the kind the core reports (partnership_formed = partnered,
# birth = born, quarrel = quarrelled, death = died, burial = buried).
R29_KINDS = (
    "partnered",
    "partnership_ended",
    "child_expected",
    "born",
    "named",
    "stage_changed",
    "quarrelled",
    "reconciled",
    "died",
    "buried",
    "custom_created",
    "settlement_founded",
    "land_revealed",
    "voyage",
    "arrival",
)

# Both consents (R7/R8): two requests - each a decider's answer in the trace, or the routine.
TWO_CONSENTS = ("partnered", "child_expected")
# A draw from a named stream decides it.
DRAWN = ("child_expected", "born")
ROUTINE = "routine"


def trace_folder(path: Path) -> Path | None:
    for candidate in (path, path / "trace"):
        if candidate.is_dir() and any(candidate.glob("day-*.jsonl*")):
            return candidate
    return None


def lines(folder: Path) -> Iterator[dict[str, Any]]:
    for file in sorted(folder.glob("day-*.jsonl*")):
        opener = gzip.open if file.suffix == ".gz" else open
        with opener(file, "rt", encoding="utf-8") as handle:
            for raw in handle:
                raw = raw.strip()
                if raw:
                    yield json.loads(raw)


def problems_of(
    event: dict[str, Any], answered: set[str], expected: set[tuple[frozenset[str], int]]
) -> list[str]:
    """What is missing in the chain of one event (empty = complete)."""
    kind = event.get("kind")
    raw = event.get("causes")
    if not isinstance(raw, dict):
        return ["no causes"]
    causes = cast(dict[str, Any], raw)
    found: list[str] = []
    ids = [str(i) for i in cast(list[Any], causes.get("request_ids") or [])]
    if not causes.get("check"):
        found.append("no core check")
    if kind in TWO_CONSENTS and len(ids) != 2:
        found.append(f"{len(ids)} consents instead of 2")
    if kind == "partnership_ended" and len(ids) != 1:
        found.append(f"{len(ids)} requests instead of 1")
    for request_id in ids:
        if request_id != ROUTINE and request_id not in answered:
            found.append(f"request {request_id} has no answer in the trace")
    if kind in DRAWN and (not causes.get("stream") or causes.get("drawn") is None):
        found.append("no stream or drawn value")
    if kind == "born":
        source = str(causes.get("from_event") or "")
        try:
            head, since = source.split("@")
            pair = frozenset(head.split(":", 1)[1].split("|"))
            if (pair, int(since)) not in expected:
                found.append(f"no child_expected for {source}")
        except (ValueError, IndexError):
            found.append(f"from_event '{source}' unreadable")
    return found


def check(folder: Path) -> tuple[Counter[str], list[str]]:
    """Counts of the R29 events and the problems (one line per event without a complete chain)."""
    all_lines = list(lines(folder))
    answered = {
        str(x["request_id"])
        for x in all_lines
        if x.get("t") == "ai" and x.get("kind") == "Response" and x.get("request_id")
    }
    events = [x for x in all_lines if x.get("t") == "event" and x.get("kind") in R29_KINDS]
    expected = {
        (frozenset({str(e.get("who")), str(e.get("target"))}), int(e.get("tick", -1)))
        for e in events
        if e.get("kind") == "child_expected"
    }
    counts: Counter[str] = Counter(str(e["kind"]) for e in events)
    problems: list[str] = []
    for event in events:
        for problem in problems_of(event, answered, expected):
            problems.append(
                f"tick {event.get('tick')} {event.get('kind')} {event.get('who')}: {problem}"
            )
    return counts, problems


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Check the cause chain of every R29 event in a run trace (A2)."
    )
    parser.add_argument("dir", type=Path)
    options = parser.parse_args(argv)
    folder = trace_folder(options.dir)
    if folder is None:
        print(f"TRACE_EVENTS_FAIL: no trace in {options.dir}")
        return 2
    counts, problems = check(folder)
    total = sum(counts.values())
    for kind in R29_KINDS:
        print(f"{kind}: {counts[kind]}" if counts[kind] else f"{kind}: noch nicht erzeugt")
    for problem in problems:
        print(f"  INCOMPLETE {problem}")
    print(f"{total} Ereignisse, {len(problems)} ohne vollstaendige Kette")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
