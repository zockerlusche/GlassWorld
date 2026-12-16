"""A1390 PR5 (A2): the cause-chain check of the run trace."""

from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import check_chain as check


def write_day(folder: Path, rows: list[dict[str, object]]) -> Path:
    trace = folder / "trace"
    trace.mkdir(parents=True, exist_ok=True)
    (trace / "day-0001.jsonl").write_text(
        "\n".join(json.dumps(r) for r in rows) + "\n", encoding="utf-8"
    )
    return folder


def ai(request_id: str) -> dict[str, object]:
    return {"t": "ai", "tick": 1, "log": "decision", "kind": "Response", "request_id": request_id}


def event(
    kind: str, tick: int, who: str, target: str | None, causes: dict[str, object] | None
) -> dict[str, object]:
    row: dict[str, object] = {"t": "event", "tick": tick, "kind": kind, "who": who}
    if target is not None:
        row["target"] = target
    if causes is not None:
        row["causes"] = causes
    return row


COMPLETE = [
    ai("r1"),
    ai("r2"),
    ai("r3"),
    event(
        "partnered",
        10,
        "inh-000001",
        "inh-000002",
        {"request_ids": ["r1", "r2"], "check": "may_partner"},
    ),
    event(
        "child_expected",
        20,
        "inh-000001",
        "inh-000002",
        {
            "request_ids": ["routine", "r3"],
            "check": "may_wish_child",
            "stream": "family/conception/a|b",
            "drawn": 120,
        },
    ),
    event(
        "born",
        60,
        "inh-000003",
        "inh-000001",
        {
            "request_ids": [],
            "check": "expecting_due",
            "stream": "family/birth",
            "drawn": 1,
            "from_event": "child_expected:inh-000001|inh-000002@20",
        },
    ),
    event("stage_changed", 61, "inh-000003", None, {"request_ids": [], "check": "age"}),
    event("action_finished", 62, "inh-000001", None, None),
]


def test_a_complete_chain_passes_and_unproduced_kinds_are_named(tmp_path: Path, capsys) -> None:
    write_day(tmp_path, COMPLETE)
    assert check.main([str(tmp_path)]) == 0
    out = capsys.readouterr().out
    assert "4 Ereignisse, 0 ohne vollstaendige Kette" in out
    assert "died: noch nicht erzeugt" in out
    assert "partnered: 1" in out


def test_a_missing_consent_an_unanswered_request_or_a_lost_expectation_fail(
    tmp_path: Path, capsys
) -> None:
    broken = [r for r in COMPLETE if r.get("request_id") != "r2"]
    broken = [
        {
            **r,
            "causes": {"request_ids": ["r3"], "check": "may_wish_child", "stream": "s", "drawn": 1},
        }
        if r.get("kind") == "child_expected"
        else r
        for r in broken
    ]
    broken.append(
        event(
            "born",
            90,
            "inh-000004",
            "inh-000001",
            {
                "request_ids": [],
                "check": "expecting_due",
                "stream": "family/birth",
                "drawn": 0,
                "from_event": "child_expected:inh-000001|inh-000002@77",
            },
        )
    )
    broken.append(event("partnership_ended", 95, "inh-000001", "inh-000002", None))
    write_day(tmp_path, broken)
    assert check.main([str(tmp_path)]) == 1
    out = capsys.readouterr().out
    assert "request r2 has no answer in the trace" in out
    assert "1 consents instead of 2" in out
    assert "no child_expected for child_expected:inh-000001|inh-000002@77" in out
    assert "partnership_ended inh-000001: no causes" in out


def test_no_trace_is_said(tmp_path: Path, capsys) -> None:
    assert check.main([str(tmp_path)]) == 2
    assert "no trace" in capsys.readouterr().out
