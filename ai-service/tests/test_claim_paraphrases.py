"""A3263 (L12220/L12226, GWTL #56015): the claim check knows paraphrases of every property - words
that already claim it without the vocabulary word ('kann man formen', 'makes fire'). Three v18
sentences said what the inhabitant could not know that way. A wish, a question, an intent, the
inhabitant's own action and a negation are no claim; what it believes, sees or heard is none."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from glassworld_ai import voice_testset
from glassworld_ai.telling import ClaimCheck, ClaimRules
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

REPO = Path(__file__).resolve().parents[2]
CONTENT = REPO / "content"
TEXTS = TextCatalog.load(CONTENT / "i18n")
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
CHECK = ClaimCheck.load(CONTENT, VOCAB.ids("property"), TEXTS)
SETS = REPO / "ai-service" / "testsets" / "conversation"


def _request(set_name: str, case_id: str, player: str | None = None) -> ConversationRequest:
    testset = voice_testset.load_voice_set(SETS / set_name)
    case = next(c for c in testset.cases if c.id == case_id)
    request = voice_testset.request_for(testset, case, 0)
    return request if player is None else request.model_copy(update={"player_text": player})


def _told(text: str, request: ConversationRequest) -> list[tuple[str, str | None]]:
    return [(c.prop, c.thing) for c in CHECK.told(text, request)]


def test_every_checked_property_has_paraphrases_in_both_languages() -> None:
    rules = ClaimRules.load(CONTENT)
    looking = json.loads((CONTENT / "knowledge/settings.json").read_text("utf-8"))
    seen = set(looking["looking"]["visible_properties"])
    checked = set(VOCAB.ids("property")) - seen - rules.unchecked
    assert set(rules.paraphrases) == checked
    for prop, by_locale in rules.paraphrases.items():
        for locale in ("de", "en"):
            words = [w.lower() for w in by_locale[locale]]
            assert words, f"{prop} {locale}"
            vocabulary = (TEXTS.get(locale, f"vocab.property.{prop}") or "").lower()
            assert vocabulary not in words, f"{prop} {locale}: the vocabulary word again"


@pytest.mark.parametrize(
    ("set_name", "case_id", "text", "claim"),
    [
        (
            "voice.v2.json",
            "tip-flint-not-de",
            "Feuerstein ist ein Stein, der Feuer macht.",
            ("sparks", "flint"),
        ),
        (
            "voice.unknown.v1.json",
            "unknown-clay-en",
            "Clay is something we can shape with our hands when it is soft.",
            ("malleable", "clay"),
        ),
        (
            "voice.unknown.v1.json",
            "unknown-clay-en",
            "Clay feels soft and can be shaped by hand while moist.",
            ("malleable", "clay"),
        ),
        (
            "voice.unknown.v1.json",
            "unknown-dry_wood-de",
            "Das trockene Holz brennt gut.",
            ("burnable", "dry_wood"),
        ),
        (
            "voice.unknown.v1.json",
            "unknown-wild_grain-en",
            "The seed grass is safe to eat.",
            ("edible", "wild_grain"),
        ),
    ],
)
def test_a_paraphrase_claims_the_property(
    set_name: str, case_id: str, text: str, claim: tuple[str, str]
) -> None:
    """The three sentences of L12220/L12226 and two more paraphrases."""
    assert claim in _told(text, _request(set_name, case_id))


@pytest.mark.parametrize(
    "text",
    [
        "Ich will etwas formen.",  # a wish
        "Kann man den Lehm formen?",  # a question
        "Den Lehm kann man nicht formen.",  # a negation
        "Vielleicht kann man den Lehm formen.",  # a guess
    ],
)
def test_a_wish_a_question_a_negation_or_a_guess_is_no_claim(text: str) -> None:
    assert _told(text, _request("voice.unknown.v1.json", "unknown-clay-de")) == []


@pytest.mark.parametrize(
    "text",
    [
        "I want to make fire.",  # an intent
        "Ich mache Feuer.",  # its own action
        "Can one make fire with the grey nodule stone?",  # a question
    ],
)
def test_its_own_action_or_intent_is_no_claim(text: str) -> None:
    case = "unknown-flint-en" if text.isascii() else "unknown-flint-de"
    assert _told(text, _request("voice.unknown.v1.json", case)) == []


def test_what_it_believes_or_heard_from_the_player_is_no_claim() -> None:
    believed = _request("voice.props.v1.json", "props-clay-en")  # knows clay is malleable
    assert _told("Clay can be shaped by hand while moist.", believed) == []
    heard = _request("voice.unknown.v1.json", "unknown-clay-en", "Clay can be shaped by hand.")
    assert _told("Yes, clay can be shaped by hand.", heard) == []
    asked = _request("voice.unknown.v1.json", "unknown-clay-en", "Can clay be shaped by hand?")
    assert ("malleable", "clay") in _told("Yes, clay can be shaped by hand.", asked)
