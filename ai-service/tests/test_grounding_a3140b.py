"""A3140 follow-up (GWTL #52415): in talk v7 the answer line may repeat a word the other has just
said ('Haselnuss? Was ist das?' - learning by asking, no knowledge comes of it), and decide v25 /
talk v7 accept a few other words for a thing of this world from the data ('Quelle' for spring
water). Released versions read as measured."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest
from test_dialogue import GUARD, JOB_DATA

from glassworld_ai.dialogue import parse_dialogue
from glassworld_ai.grounding import (
    general_words,
    noun_list,
    request_words,
    stem,
    thing_aliases,
    unknown_nouns,
    word_rules,
    world_things,
)
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
PROMPTS = REPO / "prompts"
V24 = load_prompt(PROMPTS, "decider/decide", 24).settings
V25 = load_prompt(PROMPTS, "decider/decide", 25).settings
TALK6 = load_prompt(PROMPTS, "dialogue/talk", 6).settings
TALK7 = load_prompt(PROMPTS, "dialogue/talk", 7).settings


def _turn(speaker: str, text: str, act: str = "tell") -> dict[str, Any]:
    return {"speaker": speaker, "text": text, "act": act, "expression": None}


def _answer(*turns: dict[str, Any]) -> str:
    return json.dumps({"turns": list(turns)}, ensure_ascii=False)


def _unknown(text: str, settings: dict[str, Any], locale: str, sees: list[str]) -> list[str]:
    request = {"display_locale": locale, "perception": {"seen": sees}}
    words = request_words(
        request,
        TEXTS,
        locale,
        general_words(settings, locale, TEXTS),
        thing_aliases(settings, TEXTS, locale),
    )
    return unknown_nouns(
        text,
        words,
        heads=True,
        nouns=noun_list(TEXTS, locale),
        rules=word_rules(settings, TEXTS, locale),
    )


@pytest.mark.parametrize("locale", ["de", "en"])
def test_every_alias_belongs_to_a_thing_and_names_no_other_thing(locale: str) -> None:
    aliases = TEXTS.aliases[locale]
    assert aliases and sum(len(v) for v in aliases.values()) <= 20  # kept small
    things = world_things(TEXTS, locale)
    nouns = noun_list(TEXTS, locale)
    for type_id, others in aliases.items():
        if type_id.startswith("property."):  # A3139: a property's category word ('Gefäß')
            name = TEXTS.get(locale, f"vocab.{type_id}")
        else:
            name = TEXTS.thing(locale, type_id)
        assert name is not None, type_id
        own = {stem(w) for w in name.split()}
        for word in others:
            base = nouns.base(word) if nouns is not None else word
            assert stem(base) not in things - own, (type_id, word)


def test_released_versions_read_as_measured() -> None:
    for settings in (V24, TALK6):
        assert thing_aliases(settings, TEXTS, "de") is None
    for settings in (V25, TALK7):
        aliases = thing_aliases(settings, TEXTS, "de")
        assert aliases and not any(k.startswith("property.") for k in aliases)  # A3139: v26/v8


@pytest.mark.parametrize(
    ("text", "locale"),
    [
        ("Die Quelle wäre gut, um mich zu wärmen.", "de"),
        ("Ich sitze am Fluss und schaue.", "de"),
        ("The stream is cold today.", "en"),
    ],
)
def test_another_word_for_a_thing_it_may_name_passes_from_v25(text: str, locale: str) -> None:
    assert _unknown(text, V24, locale, ["spring_water"]) != []
    assert _unknown(text, V25, locale, ["spring_water"]) == []
    # The alias counts only for a thing the speaker may name.
    assert _unknown(text, V25, locale, ["stone"]) != []


def _job_where_only_a_knows_the_hazelnut() -> GenerationJob:
    data = json.loads(json.dumps(JOB_DATA))
    data["payload"]["dialogue"]["speakers"][0]["inhabitant"]["knowledge"].append(
        {
            "subject": {"kind": "type", "id": "hazelnut"},
            "property": "edible",
            "value": True,
            "confidence": 0.9,
            "source": "experienced",
            "told_by": None,
            "tick": 5,
        }
    )
    return GenerationJob.model_validate(data)


def test_talk_v7_lets_the_answer_line_repeat_a_word_just_heard() -> None:
    job = _job_where_only_a_knows_the_hazelnut()
    raw = _answer(
        _turn("a", "Joro, die Haselnuss mag ich."),
        _turn("b", "Eine Haselnuss? Was ist das?", "ask"),
        _turn("a", "Etwas Gutes, glaube ich.", "answer"),
    )
    result6, notes6 = parse_dialogue(raw, job, GUARD, TEXTS, TALK6)
    assert len(result6["turns"]) == 1 and "unknown: Haselnuss" in notes6[0]
    result7, notes7 = parse_dialogue(raw, job, GUARD, TEXTS, TALK7)
    assert notes7 == [] and len(result7["turns"]) == 3


def test_only_the_line_right_before_counts_as_heard() -> None:
    job = _job_where_only_a_knows_the_hazelnut()
    raw = _answer(
        _turn("a", "Joro, die Haselnuss mag ich."),
        _turn("b", "Schön, das freut mich."),
        _turn("a", "Ja, es ist ein guter Tag."),
        _turn("b", "Ich suche morgen die Haselnuss."),
    )
    result, notes = parse_dialogue(raw, job, GUARD, TEXTS, TALK7)
    assert len(result["turns"]) == 3 and "unknown: Haselnuss" in notes[0]
