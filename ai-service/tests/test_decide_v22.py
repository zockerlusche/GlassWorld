"""Decide v22 (A3118, TH171): the occasion unknown_feeling says only that something new was
felt and where."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

ROOT = Path(__file__).resolve().parents[2]
CASES = ROOT / "ai-service" / "testsets" / "decider" / "a3118.v1.json"
OTHER_SETS = [
    ROOT / "ai-service" / "testsets" / "decider" / name
    for name in ("a3088.v1.json", "cases.v1.json")
]
TEXTS = TextCatalog.load(ROOT / "content" / "i18n")
VOCAB = Vocabulary.load(ROOT / "content" / "vocabulary")
TEMPLATES = {v: load_prompt(ROOT / "prompts", "decider/decide", v) for v in (21, 22)}


def _requests(path: Path) -> list[dict[str, Any]]:
    return [c["request"] for c in json.loads(path.read_text(encoding="utf-8"))["cases"]]


def _prompt(version: int, raw: dict[str, Any]) -> str:
    template = TEMPLATES[version]
    return template.render(
        build_values(DecisionRequest.model_validate(raw), template, VOCAB, 6000, TEXTS)
    ).user


@pytest.mark.parametrize("raw", _requests(CASES), ids=lambda r: r["request_id"][-4:])
def test_v22_says_something_new_was_felt_and_where_never_what(raw: dict[str, Any]) -> None:
    text = _prompt(22, raw)
    assert "that you had never felt before" in text
    part = raw["feeling"].get("body_part")
    assert (f"felt something in your {part} that" in text) == (part is not None)
    # never its name: neither in the occasion line nor in the body section (GWTL: no 'that is pain')
    assert "pain" not in text.lower()


def test_v21_has_no_words_for_it_and_names_the_condition() -> None:
    raw = _requests(CASES)[0]
    text = _prompt(21, raw)
    assert "never felt before" not in text
    assert "pain in the arm" in text


def test_the_body_section_names_other_conditions_as_before() -> None:
    raw = json.loads(json.dumps(_requests(CASES)[0]))
    raw["inhabitant"]["conditions"].append(
        {"condition": "cold", "severity": 0.5, "since_tick": 1, "body_part": "hand"}
    )
    text = _prompt(22, raw)
    assert "something you have never felt before in the arm" in text
    assert "clearly cold in the hand" in text


@pytest.mark.parametrize("path", OTHER_SETS, ids=lambda p: p.name)
def test_without_the_occasion_v22_shows_what_v21_shows(path: Path) -> None:
    for raw in _requests(path):
        assert _prompt(21, raw) == _prompt(22, raw), raw["request_id"]
