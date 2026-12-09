"""A2842 (D3723 B9): the general words as one shared file - each new prompt version accepts every
word its predecessor accepted (the shared list, its own additions), plus only the derived English
base forms."""

from __future__ import annotations

from pathlib import Path

import pytest

from glassworld_ai.grounding import general_words, settings_words, stem
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
NEW = [
    ("decider/decide", 20, 19),
    ("conversation/reply", 10, 9),
    ("review/night", 7, 6),
    ("chronicle/day", 4, 3),
    ("dialogue/talk", 5, 4),
    ("milestone/sentence", 4, 3),
]


def _settings(name: str, version: int) -> dict[str, object]:
    return load_prompt(REPO / "prompts", name, version).settings


@pytest.mark.parametrize(("name", "new", "old"), NEW)
@pytest.mark.parametrize("locale", ["de", "en"])
def test_the_new_version_accepts_exactly_the_words_of_its_predecessor(
    name: str, new: int, old: int, locale: str
) -> None:
    listed = settings_words(_settings(name, old), "general_words", locale)
    before = {stem(w) for w in listed}
    after = {stem(w) for w in general_words(_settings(name, new), locale, TEXTS)}
    # Nothing is lost; what is new is only the base form the check derives of a listed word
    # ('feet' -> 'foot': listed before, but never accepted in the decider's compound mode).
    assert before <= after, sorted(before - after)[:20]
    nouns = TEXTS.nouns(locale)
    derived: set[str] = {stem(nouns.base(w)) for w in listed} if nouns is not None else set()
    assert after - before <= derived, sorted(after - before - derived)[:20]


@pytest.mark.parametrize(("name", "new", "old"), NEW)
def test_a_version_without_the_shared_list_keeps_exactly_its_own(
    name: str, new: int, old: int
) -> None:
    for locale in ("de", "en"):
        settings = _settings(name, old)
        assert general_words(settings, locale, TEXTS) == settings_words(
            settings, "general_words", locale
        )


def test_the_shared_list_is_loaded_and_lists_no_derived_base_forms() -> None:
    assert "Tag" in TEXTS.shared_words["de"] and "day" in TEXTS.shared_words["en"]
    nouns = TEXTS.nouns("en")
    assert nouns is not None
    # 'doe' is what the check makes of 'does': derived, never listed.
    assert "does" in general_words(_settings("decider/decide", 20), "en", TEXTS)
    assert "doe" not in TEXTS.shared_words["en"]
    assert "doe" in general_words(_settings("decider/decide", 20), "en", TEXTS)
