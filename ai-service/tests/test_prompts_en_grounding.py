"""A1818 (F5347, B3046): the prompt versions with English grounding judge English shown texts
like German ones - every noun must name something known, seen or general; the noun list finds
the English nouns."""

from __future__ import annotations

from pathlib import Path

import pytest

from glassworld_ai.grounding import checks_nouns, settings_words, unknown_nouns
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
NOUNS = TEXTS.nouns("en")

# (prompt, the version that judges English too, the version before it)
VERSIONS = [
    ("decider/decide", 18, 17),
    ("conversation/reply", 8, 7),
    ("review/night", 5, 4),
    ("chronicle/day", 2, 1),
    ("dialogue/talk", 3, 2),
    ("milestone/sentence", 2, 1),
]


@pytest.mark.parametrize(("name", "new", "old"), VERSIONS)
def test_the_new_version_judges_english_and_german_and_the_old_one_only_german(
    name: str, new: int, old: int
) -> None:
    fresh = load_prompt(REPO / "prompts", name, new).settings
    before = load_prompt(REPO / "prompts", name, old).settings
    assert checks_nouns(fresh, "en") and checks_nouns(fresh, "de")
    assert not checks_nouns(before, "en")
    general_en = settings_words(fresh, "general_words", "en")
    assert general_en and all(w == w.lower() for w in general_en)
    # The German list stays as it was; the English one covers it.
    german = settings_words(fresh, "general_words", "de")
    assert german == settings_words(before, "general_words", "de")
    assert len(general_en) >= len(set(german)) * 0.8


@pytest.mark.parametrize(("name", "new", "old"), VERSIONS)
def test_an_english_thought_is_judged_by_its_nouns(name: str, new: int, old: int) -> None:
    assert NOUNS is not None
    settings = load_prompt(REPO / "prompts", name, new).settings
    known = set(settings_words(settings, "general_words", "en")) | {"hazelnut", "water"}
    # A known thing and general words pass; a thing from elsewhere is refused.
    assert unknown_nouns("I found a hazelnut by the water today.", known, nouns=NOUNS) == []
    assert unknown_nouns("I want a bicycle.", known, nouns=NOUNS) == ["bicycle"]
    # Words the noun list counts as nouns but German does not judge (heute, zurueck, arbeiten) pass.
    assert unknown_nouns("Tomorrow I go back to work a bit.", known, nouns=NOUNS) == []
