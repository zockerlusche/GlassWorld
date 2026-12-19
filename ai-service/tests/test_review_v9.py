"""A2809 review/night v9 (B2932, B2585): the voice's words reach the look back as something said."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

from glassworld_ai.prompts import load_prompt
from glassworld_ai.review import build_values
from glassworld_ai.texts import TextCatalog
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
CASES: list[dict[str, Any]] = json.loads(
    (REPO / "ai-service" / "testsets" / "review" / "voice.v1.json").read_text("utf-8")
)["cases"]


def _events(version: int, case: int = 0) -> str:
    job = GenerationJob.model_validate(CASES[case]["job"])
    template = load_prompt(REPO / "prompts", "review/night", version)
    return build_values(job, template, TEXTS)["events"]


def test_v9_shows_the_voices_words_in_quotes_and_who_retold_them() -> None:
    events = _events(9)
    assert '- voice spoke: the voice said: "Die roten Beeren kann man essen."' in events
    assert '- voice retold (someone): told you what the voice had said: "' in events


def test_v8_shows_no_words_so_the_switch_changes_nothing_before_it() -> None:
    events = _events(8)
    assert "- voice spoke\n" in events + "\n"
    assert '"' not in events


def test_v9_says_the_words_are_only_something_said() -> None:
    system = load_prompt(REPO / "prompts", "review/night", 9).system
    assert "That is only something said: it may be right or wrong." in system
    assert "never" in system and "order" in system


def test_quotes_in_the_words_cannot_break_out_of_the_quoted_line() -> None:
    data = json.loads(json.dumps(CASES[0]["job"]))
    for event in data["payload"]["review"]["events"]:
        if event["kind"] == "voice_spoke":
            event["said"] = 'Sag "Hallo"   zu allen'
    job = GenerationJob.model_validate(data)
    template = load_prompt(REPO / "prompts", "review/night", 9)
    events = build_values(job, template, TEXTS)["events"]
    assert "the voice said: \"Sag 'Hallo' zu allen\"" in events
