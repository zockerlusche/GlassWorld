"""A1818 decide v19 (TL #44535, measurement D3712): English verbs the noun list counts as nouns
and body parts are general words; a thing the inhabitant does not know is still refused, in both
languages alike."""

from __future__ import annotations

from pathlib import Path

from glassworld_ai.grounding import settings_words, stem, unknown_nouns
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog

REPO = Path(__file__).resolve().parents[2]
NOUNS = TextCatalog.load(REPO / "content" / "i18n").nouns("en")
V19 = load_prompt(REPO / "prompts", "decider/decide", 19).settings
V18 = load_prompt(REPO / "prompts", "decider/decide", 18).settings


def test_the_verbs_refused_in_d3712_pass_and_an_unknown_thing_is_still_refused() -> None:
    assert NOUNS is not None
    # As the service builds them (request_words): stems of the general words and named things.
    general = settings_words(V19, "general_words", "en")
    known = {stem(w) for w in [*general, "island", "night", "spring", "water"]}
    for sentence in (
        "Hm, what does this island look like?",
        "I wonder what this is for.",
        "Must rest before the night ends.",
        "That water looks good for my throat.",
    ):
        assert unknown_nouns(sentence, known, heads=True, nouns=NOUNS) == [], sentence
    assert unknown_nouns("I need to make a fire soon.", known, heads=True, nouns=NOUNS) == ["fire"]


def test_german_keeps_its_words_and_gains_only_body_parts() -> None:
    before = settings_words(V18, "general_words", "de")
    after = settings_words(V19, "general_words", "de")
    assert after[: len(before)] == before
    assert "Kehle" in after and "Schutz" not in after
    assert "shelter" not in settings_words(V19, "general_words", "en")
