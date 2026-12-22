"""A3140 (D4544, A3136 measurement): the world check of the bubbles reads more like a person -
directions and abstract words (shared data, never a thing of this world), a verb used as a noun
after 'zum'/'beim', and a compound known only by its first or last part. Only the new prompt
versions switch it on (decide v24, talk v6); every released version reads as it was measured."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import httpx
import pytest
from test_dialogue import GOOD, GUARD, JOB
from test_thoughts import REQUEST

from conftest import make_app, post
from glassworld_ai.calllog import CallLog
from glassworld_ai.config import Settings
from glassworld_ai.decider.backends import ModelSettings, OllamaDecider
from glassworld_ai.dialogue import parse_dialogue
from glassworld_ai.grounding import (
    general_words,
    noun_list,
    stem,
    unknown_nouns,
    word_rules,
    world_things,
)
from glassworld_ai.llm.ollama import OllamaClient
from glassworld_ai.prompts import load_prompt
from glassworld_ai.queue import ModelQueue
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
PROMPTS = REPO / "prompts"
V23 = load_prompt(PROMPTS, "decider/decide", 23).settings
V24 = load_prompt(PROMPTS, "decider/decide", 24).settings
TALK5 = load_prompt(PROMPTS, "dialogue/talk", 5).settings
TALK6 = load_prompt(PROMPTS, "dialogue/talk", 6).settings


def _turn(speaker: str, text: str, act: str = "tell") -> dict[str, Any]:
    return {"speaker": speaker, "text": text, "act": act, "expression": None}


def _answer(*turns: dict[str, Any]) -> str:
    return json.dumps({"turns": list(turns)}, ensure_ascii=False)


def _decider(settings: Settings, content: str, version: int) -> Any:
    """The decider with a model that always answers `content` (as test_thoughts)."""

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"message": {"role": "assistant", "content": content}})

    decider = OllamaDecider(
        client=OllamaClient(
            "http://ollama.test",
            "qwen3.5:9b",
            httpx.AsyncClient(transport=httpx.MockTransport(handler)),
            keep_alive="5m",
        ),
        queue=ModelQueue(8),
        template=load_prompt(settings.prompts_dir, "decider/decide", version),
        vocab=Vocabulary.load(settings.content_dir / "vocabulary"),
        settings=ModelSettings(temperature=0.7, num_ctx=8192, char_budget=6000, max_retries=0),
        log=CallLog(settings.log_dir / "decider.jsonl"),
        texts=TextCatalog.load(settings.content_dir / "i18n"),
    )
    return make_app(settings, decider=decider)


def _unknown(
    text: str, settings: dict[str, object], locale: str, known: tuple[str, ...] = ()
) -> list[str]:
    words = {stem(w) for w in general_words(settings, locale, TEXTS)} | {stem(k) for k in known}
    return unknown_nouns(
        text,
        words,
        heads=True,
        nouns=noun_list(TEXTS, locale),
        rules=word_rules(settings, TEXTS, locale),
    )


@pytest.mark.parametrize("locale", ["de", "en"])
def test_no_abstract_word_is_a_thing_of_this_world(locale: str) -> None:
    """'keine Dinge' (A3140): the list may hold directions and abstract words only - a name of a
    thing of this world would let an inhabitant say what it never met."""
    things = world_things(TEXTS, locale)
    nouns = noun_list(TEXTS, locale)
    listed = TEXTS.abstract_words[locale]
    assert len(listed) >= 20
    for word in listed:
        base = nouns.base(word) if nouns is not None else word
        assert stem(word) not in things and stem(base) not in things, word


def test_released_versions_read_as_measured() -> None:
    for settings in (V23, TALK5, load_prompt(PROMPTS, "review/night", 11).settings):
        assert word_rules(settings, TEXTS, "de") is None
        assert "Osten" not in general_words(settings, "de", TEXTS)
    assert word_rules(V24, TEXTS, "de") is not None and word_rules(TALK6, TEXTS, "de") is not None


@pytest.mark.parametrize(
    ("text", "word"),
    [
        ("Was liegt dort fern im Osten?", "Osten"),
        ("Na so was, ein bisschen Tanz!", "Tanz"),
        ("Kann der Dornenstrauch Schutz bieten?", "Schutz"),
        ("Ich dreh mich im Kreis und lache.", "Kreis"),
        ("Vielleicht wird aus den Bäumen etwas Schönes.", "Schönes"),
    ],
)
def test_directions_and_abstract_words_pass_from_v24(text: str, word: str) -> None:
    known = ("Dornenstrauch", "Baum")
    assert word in _unknown(text, V23, "de", known)
    assert _unknown(text, V24, "de", known) == []


def test_english_directions_and_abstract_words_pass_from_v24() -> None:
    text = "What lies far to the east? A little dance, then I rest in the shadow."
    assert set(_unknown(text, V23, "en")) >= {"east", "shadow"}
    assert _unknown(text, V24, "en") == []


@pytest.mark.parametrize(
    "text",
    [
        "Das Quellwasser ist nicht zum Trinken.",
        "Jetzt habe ich etwas zum Sammeln.",
        "Ich suche einen trockenen Ort zum Warten.",
        "Beim Wandern wird mir warm.",
    ],
)
def test_a_verb_used_as_a_noun_after_zum_names_no_thing(text: str) -> None:
    known = ("Quellwasser",)
    assert _unknown(text, V23, "de", known) != []
    assert _unknown(text, V24, "de", known) == []


def test_a_thing_of_this_world_after_zum_is_still_judged() -> None:
    # A thing of this world the speaker never met. A3215: 'Brunnen' became 'Wasserloch', which
    # is made of known words ('Wasser') and passes as 'Feuerstein' does with 'Stein'.
    assert stem("Duftkraut") in world_things(TEXTS, "de")
    assert _unknown("Ich gehe jetzt zum Duftkraut.", V24, "de") == ["Duftkraut"]
    # Without 'zum'/'beim' a verb used as a noun is judged as before.
    assert _unknown("Das Schnitzen macht mir Freude.", V24, "de") == ["Schnitzen"]


def test_a_compound_is_known_by_its_first_or_last_part_never_from_inside() -> None:
    # A3136 measurement: 'Flachs' passed v5 because the general word 'Lachen' (stem 'lach') sits
    # inside it - the speaker never met flax.
    assert stem("Lachen") == "lach"
    assert _unknown("Wir bauen ein Haus mit Flachs.", TALK5, "de") == []
    assert _unknown("Wir bauen ein Haus mit Flachs.", TALK6, "de") == ["Flachs"]
    # A real compound still counts: its other part is a word of its own.
    assert _unknown("Ich finde eine Steinaxt und einen Feuerstein.", V24, "de", ("Stein",)) == []
    # The first part of a known compound is still not known (W1937).
    assert _unknown("Ich mache gleich Feuer.", V24, "de", ("Feuerstein",)) == ["Feuer"]


@pytest.mark.parametrize(
    ("text", "known", "locale"),
    [
        ("Ich sehe viele Beeren.", "Rote Beere", "de"),
        ("Willst du Blaubeeren essen?", "Blaubeere", "de"),
        ("Die Nüsse sind hart.", "Haselnuss", "de"),
        ("Die Muscheln glänzen.", "Muschel", "de"),
        ("I see some berries.", "red berry", "en"),
        ("The shells are shiny.", "shell", "en"),
    ],
)
def test_the_plural_of_a_known_thing_is_known(text: str, known: str, locale: str) -> None:
    words = tuple(known.split())
    assert _unknown(text, V24, locale, words) == []


def test_v24_shows_a_thought_v23_left_out(settings: Settings) -> None:
    thought = "Was liegt dort fern im Osten?"
    answer = json.dumps(
        {"rationale": "x", "option_id": "o1", "expression": None, "thought": thought}
    )
    for version, shown in ((23, False), (24, True)):
        app = _decider(settings, answer, version=version)
        body = post(app, "/decide", REQUEST).json()
        assert body["option_id"] == "o1"
        said = body["thought"]["text"] if body["thought"] else None
        assert (said == thought) is shown, version


def test_talk_v6_keeps_a_turn_v5_ended_the_talk_at() -> None:
    raw = _answer(GOOD[0], _turn("b", "Ja, im Osten ist es heute ruhig."))
    _, notes5 = parse_dialogue(raw, JOB, GUARD, TEXTS, TALK5)
    assert any("unknown: Osten" in n for n in notes5)
    result, notes6 = parse_dialogue(raw, JOB, GUARD, TEXTS, TALK6)
    assert notes6 == [] and len(result["turns"]) == 2
