"""A3136: the bubble count reads the notes on what was left out and rechecks what was shown."""

from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path
from types import ModuleType

ROOT = Path(__file__).resolve().parents[2]


def _module() -> ModuleType:
    spec = importlib.util.spec_from_file_location("bubbles", Path(__file__).with_name("bubbles.py"))
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules["bubbles"] = module  # dataclasses look their module up while the class is built
    spec.loader.exec_module(module)
    return module


bubbles = _module()


def _write(path: Path, rows: list[dict[str, object]]) -> None:
    path.write_text(
        "".join(json.dumps(r, ensure_ascii=False) + "\n" for r in rows), encoding="utf-8"
    )


def _decision(request_id: str, thought: str, detail: str | None = None) -> dict[str, object]:
    request = {
        "request_id": request_id,
        "display_locale": "de",
        "inhabitant": {"id": "inh-000001", "name": "Elin"},
    }
    return {
        "role": "decider",
        "request_id": request_id,
        "outcome": "ok",
        "raw_output": json.dumps({"option_id": "o1", "thought": thought}),
        "request": request,
        "detail": detail,
    }


def test_left_out_sentences_are_counted_with_the_words_and_shown_ones_rechecked(
    tmp_path: Path,
) -> None:
    _write(
        tmp_path / "decider.1.jsonl",  # an older rolled part is read too
        [_decision("r1", "Ich ruhe mich aus.")],
    )
    _write(
        tmp_path / "decider.jsonl",
        [
            _decision(
                "r2",
                "Vielleicht macht dieser Stein Feuer.",
                "thought left out (unknown: Feuer): Vielleicht macht dieser Stein Feuer.",
            ),
            _decision("r3", "Ich heiße Elin.", "thought left out (repeat): Ich heiße Elin."),
            _decision(
                "r4", "Ich trinke einen Kaffee."
            ),  # shown, but nothing lets Elin name a coffee
            {"role": "decider", "request_id": "r5", "outcome": "invalid", "raw_output": "kaputt"},
        ],
    )
    out = tmp_path / "bubbles.md"

    assert bubbles.main([str(tmp_path), "--out", str(out), "--content", str(ROOT / "content")]) == 0

    tally = bubbles.tally_decider(
        bubbles.records(tmp_path, "decider"),
        bubbles.Recheck(bubbles.TextCatalog.load(ROOT / "content" / "i18n")),
    )
    assert (tally.generated, tally.shown, tally.left_unknown) == (4, 2, 1)
    assert tally.left_other["repeat"] == 1
    assert tally.unknown_words["Feuer"] == 1
    assert tally.rechecked == 2
    assert [text for _, text in tally.recheck_flagged] == ["Ich trinke einen Kaffee."]
    report = out.read_text(encoding="utf-8")
    assert "- Feuer (1x): Vielleicht macht dieser Stein Feuer." in report
    assert "Kaffee" in report


def test_a_talk_ended_early_counts_the_line_left_out_and_not_the_rest(tmp_path: Path) -> None:
    turns = [
        {"speaker": "a", "text": "Hallo.", "act": "greet", "expression": None},
        {"speaker": "b", "text": "Ich lese ein Buch.", "act": "tell", "expression": None},
        {"speaker": "a", "text": "Schön.", "act": "agree", "expression": None},
    ]
    _write(
        tmp_path / "dialogue.jsonl",
        [
            {
                "role": "dialogue",
                "outcome": "ok",
                "raw_output": json.dumps({"turns": turns}),
                "detail": "talk ends before turn 2 (unknown: Buch): Ich lese ein Buch.",
            }
        ],
    )
    recheck = bubbles.Recheck(bubbles.TextCatalog.load(ROOT / "content" / "i18n"))

    tally = bubbles.tally_dialogue(bubbles.records(tmp_path, "dialogue"), recheck)

    assert (tally.generated, tally.shown, tally.left_unknown) == (3, 1, 1)
    assert tally.left_other["after a line left out"] == 1
    assert tally.unknown_words["Buch"] == 1


def test_no_bubbles_is_exit_1(tmp_path: Path) -> None:
    assert bubbles.main([str(tmp_path), "--out", str(tmp_path / "r.md")]) == 1


def test_a_reason_with_brackets_inside_is_read_whole() -> None:
    note = "talk ends before turn 3 (a name it never learned (Dara)): Hallo Dara."

    assert bubbles._reason(note) == "a name it never learned (Dara)"
    assert bubbles._reason("thought left out (repeat): Ich heiße Elin.") == "repeat"


def _night(request_id: str, dream: str, detail: str | None = None) -> dict[str, object]:
    request = {
        "request_id": request_id,
        "display_locale": "de",
        "inhabitant": {"id": "inh-000001", "name": "Elin"},
    }
    return {
        "role": "review",
        "request_id": request_id,
        "outcome": "ok",
        "prompt_version": "review/night.v12",
        "raw_output": json.dumps({"summary": "s", "dream": {"text": dream, "tone": "calm"}}),
        "request": request,
        "detail": detail,
    }


def test_the_dreams_are_counted_from_the_review_log_with_a_second_try(tmp_path: Path) -> None:
    # A3139: the dream of each night, left out by the review's checks or shown and checked again;
    # a second try (review v12) is one more dream written.
    _write(
        tmp_path / "review.jsonl",
        [
            _night("n1", "Ich ruhe mich aus."),
            _night(
                "n2", "Ich baue ein Regal.", "dream left out (unknown: Regal): Ich baue ein Regal."
            ),
            _night("n2", "Ich ruhe mich wieder aus.", "dream again"),
            _night("n3", "Ich sehe Gold.", "dream left out (unknown: Gold): Ich sehe Gold."),
            {"role": "review", "request_id": "n4", "outcome": "invalid", "raw_output": "kaputt"},
        ],
    )
    recheck = bubbles.Recheck(bubbles.TextCatalog.load(ROOT / "content" / "i18n"))

    tally = bubbles.tally_review_dream(bubbles.records(tmp_path, "review"), recheck)

    assert (tally.generated, tally.shown, tally.left_unknown) == (4, 2, 2)
    assert tally.unknown_words["Regal"] == 1 and tally.unknown_words["Gold"] == 1
    assert tally.rechecked == 2
    out = tmp_path / "bubbles.md"
    assert bubbles.main([str(tmp_path), "--out", str(out), "--content", str(ROOT / "content")]) == 0
    assert "dream (review)" in out.read_text(encoding="utf-8")
