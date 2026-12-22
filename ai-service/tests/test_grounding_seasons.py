"""A3205 (GWTL #54336 no. 1, #54350): the seasons and the times of day are world words, known
to every inhabitant without asking a model. Their texts are time.season.* and time.phase.*;
the check used to look for vocab.season.* only, which never existed (the times of day were
known already through vocab.time_of_day.*; the test keeps them known)."""

from __future__ import annotations

from pathlib import Path

import pytest

from glassworld_ai.grounding import GENERAL_KEYS, request_words, stem, unknown_nouns
from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
SEASONS = ("spring", "summer", "autumn", "winter")
PHASES = ("dawn", "day", "dusk", "night")


@pytest.mark.parametrize("locale", ["de", "en"])
@pytest.mark.parametrize("season", SEASONS)
def test_every_season_is_a_known_word(locale: str, season: str) -> None:
    name = TEXTS.texts[locale][f"time.season.{season}"]
    words = request_words({}, TEXTS, locale, [])
    assert stem(name) in words
    assert unknown_nouns(f"Bald kommt der {name} zu uns.", words) == []


@pytest.mark.parametrize("locale", ["de", "en"])
@pytest.mark.parametrize("phase", PHASES)
def test_every_time_of_day_is_a_known_word(locale: str, phase: str) -> None:
    name = TEXTS.texts[locale][f"time.phase.{phase}"]
    assert stem(name) in request_words({}, TEXTS, locale, [])


def test_every_general_key_has_texts_in_both_languages() -> None:
    for prefix in GENERAL_KEYS:
        for locale in ("de", "en"):
            assert any(key.startswith(prefix) for key in TEXTS.texts[locale]), (prefix, locale)


def test_a_word_of_another_kind_stays_unknown() -> None:
    words = request_words({}, TEXTS, "de", [])
    assert unknown_nouns("Bald kommt der Computer zu uns.", words) == ["Computer"]


def test_every_world_word_of_the_wordkind_test_set_is_known() -> None:
    """Cases marked 'world' are left out of the word-kind measurement: the check must know them."""
    import json

    data = json.loads(
        (REPO / "ai-service/testsets/wordkind/a3205.v1.json").read_text(encoding="utf-8")
    )
    world = [c for c in data["cases"] if c.get("world")]
    assert world
    for case in world:
        assert case["world"] in TEXTS.texts[case["locale"]]
        assert stem(case["word"]) in request_words({}, TEXTS, case["locale"], []), case["id"]
