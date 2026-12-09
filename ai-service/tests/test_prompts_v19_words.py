"""A1818 (TL #44565): the five other prompts with English grounding carry exactly the general
words decide v19 added (verbs the noun list counts as nouns, their base forms, body parts) - one
mechanism for all six."""

from __future__ import annotations

from pathlib import Path

import pytest

from glassworld_ai.grounding import settings_words
from glassworld_ai.prompts import load_prompt

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"


def _words(name: str, version: int, locale: str) -> list[str]:
    return settings_words(load_prompt(PROMPTS, name, version).settings, "general_words", locale)


@pytest.mark.parametrize(
    ("name", "new", "old"),
    [
        ("conversation/reply", 9, 8),
        ("review/night", 6, 5),
        ("chronicle/day", 3, 2),
        ("dialogue/talk", 4, 3),
        ("milestone/sentence", 3, 2),
    ],
)
def test_each_version_adds_exactly_the_words_of_decide_v19(name: str, new: int, old: int) -> None:
    for locale in ("en", "de"):
        added = set(_words("decider/decide", 19, locale)) - set(
            _words("decider/decide", 18, locale)
        )
        before, after = _words(name, old, locale), _words(name, new, locale)
        assert after[: len(before)] == before
        assert set(after) - set(before) == added - set(before)
    assert "does" in _words(name, new, "en") and "Kehle" in _words(name, new, "de")
