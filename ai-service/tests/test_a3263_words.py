"""A3263 PR (A) (GWTL #55678, D4767): the words a reply may use without naming a thing - data, rules
and the speaker's own name, all inactive until a prompt version switches them on (reply v18).

- 'everyday' (content/language/general_words.json): everyday and nature words, whole words only,
  never the name of a kind of thing of this world (grounding.everyday_words).
- 'after_determiner': English words that are also an adjective or verb are a noun only right after
  a determiner or a number (grounding.determiner_nouns).
- speaker.name (contract, filled by the core): with [settings] own_name_known it is a known word,
  and so is the name the inhabitant gives the voice in the same answer (B2535); it is never taken
  as the voice's name, whatever the version.
"""

from __future__ import annotations

import json
import re
from dataclasses import replace
from pathlib import Path
from typing import Any

import pytest
from test_told_check import Model, _talk  # pyright: ignore[reportPrivateUsage]

from glassworld_ai import voice_testset
from glassworld_ai.conversation import grounding_check
from glassworld_ai.grounding import everyday_words, fold, stem, unknown_nouns, word_rules
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_contracts.models.conversation_request_schema import ConversationRequest

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
UNKNOWN = REPO / "ai-service/testsets/conversation/voice.unknown.v1.json"


def _request(case_id: str, **speaker: Any) -> ConversationRequest:
    """A case of the unknown set as the core sends it - nulls kept: a required, nullable field
    (knowledge told_by) would be lost with exclude_none - and a name for the voice already."""
    testset = voice_testset.load_voice_set(UNKNOWN)
    case = next(c for c in testset.cases if c.id == case_id)
    data = voice_testset.request_for(testset, case, 0).model_dump(mode="json")
    data["speaker"]["relation_to_player"].update(called="Klopfer", called_heard=False)
    data["speaker"].update(speaker)
    return ConversationRequest.model_validate(data)


V17 = load_prompt(PROMPTS, "conversation/reply", 17)
ON = {"everyday_words": True, "determiner_nouns": True}


def _with(template: PromptTemplate, grounding: dict[str, Any], **more: Any) -> PromptTemplate:
    table = {**template.settings.get("grounding", {}), **grounding}
    return replace(template, settings={**template.settings, "grounding": table, **more})


def _kind_words(locale: str) -> set[str]:
    return {
        stem(w)
        for key, text in TEXTS.texts[locale].items()
        if key.startswith("vocab.object.")
        for w in re.findall(r"[^\W\d_]+", text)
    }


@pytest.mark.parametrize("locale", ["de", "en"])
def test_no_everyday_word_is_or_is_part_of_the_name_of_a_kind_of_thing(locale: str) -> None:
    """GWTL #55678: Erde (earth) and Rinde (bark) are kinds of this world - they stay out; so do
    words of a kind's name (Gras of 'Trockenes Gras', Pilz of 'Brauner Pilz')."""
    words = TEXTS.everyday_words[locale]
    assert words and len(set(map(fold, words))) == len(words)
    assert sorted(w for w in words if stem(w) in _kind_words(locale)) == []


def test_things_one_could_take_eat_or_use_are_not_everyday_words() -> None:
    """W1737 stays: what the measurement found invented (pots, fire, sparks) never passes."""
    every = {fold(w) for loc in ("de", "en") for w in TEXTS.everyday_words[loc]}
    for word in ("Feuer", "Funken", "Töpfe", "Topf", "fire", "pots", "cups", "bowls", "tubes"):
        assert fold(word) not in every


def test_everyday_words_count_only_as_the_whole_word() -> None:
    exact = everyday_words(_with(V17, ON).settings, TEXTS, "de")
    found = unknown_nouns(
        "Die Pflanze hat Blätter und Wurzeln, keine Blattsuppe und keine Bodenplatte.",
        set(),
        exact=exact,
    )
    assert found == ["Blattsuppe", "Bodenplatte"]


def _english(template: PromptTemplate, text: str) -> list[str]:
    check = grounding_check(_request("unknown-reed-en"), template, TEXTS, ())
    assert check is not None
    return check(text, None)


def test_english_everyday_words_are_judged_by_their_base_form() -> None:
    assert _english(_with(V17, ON), "The plants have leaves and roots.") == []


def test_an_adjective_or_verb_is_a_noun_only_after_a_determiner() -> None:
    on = _with(V17, ON)
    assert "green" not in _english(on, "I see a big green leaf.")
    assert "sounds" not in _english(on, "It sounds good.")
    assert "green" in _english(on, "I like the green.")
    assert _english(on, "I heard a sound.") == ["sound"]  # after a determiner a noun again
    assert _english(on, "I heard 2 sounds.") == ["sounds"]  # after a number too
    assert _english(on, "I see the green leaf.") == []  # a noun follows: an adjective
    assert _english(on, "I saw 3 green leaves.") == []
    assert _english(on, "The green, the leaf.") == ["green"]  # a comma ends the phrase
    assert _english(on, "the sound of water") == ["sound"]
    assert "green" in _english(V17, "I see a big green leaf.")  # v17 reads as measured
    assert word_rules(V17.settings, TEXTS, "en") is None


def test_no_prompt_but_reply_v18_switches_the_new_rules_on() -> None:
    """Inactive (GWTL #55678 PR A); reply v18 (PR B) switches them on, measured first; reply v19
    (A3275) is built on v18 and keeps them."""
    for path in PROMPTS.rglob("*.toml"):
        if path.name in ("reply.v18.toml", "reply.v19.toml"):
            continue
        text = path.read_text(encoding="utf-8")
        for key in ("everyday_words", "determiner_nouns", "own_name_known"):
            assert key not in text, f"{path.name}: {key}"


def test_without_the_switches_the_reply_check_reads_as_measured() -> None:
    request = _request("unknown-spring_water-de", name="Tavi")
    check = grounding_check(request, V17, TEXTS, ())
    assert check is not None
    assert check("Ich bin Tavi und sehe eine Pflanze.", None) == ["Tavi", "Pflanze"]


def test_with_the_switches_its_own_name_the_given_name_and_everyday_words_pass() -> None:
    request = _request("unknown-spring_water-de", name="Tavi")
    template = _with(V17, ON, own_name_known=True)
    check = grounding_check(request, template, TEXTS, ())
    assert check is not None
    assert check("Ich bin Tavi und sehe eine Pflanze.", None) == []
    assert check("Ich nenne dich Pfeifer.", "Pfeifer") == []  # B2535: its own idea
    assert check("Ich nenne dich Pfeifer.", None) == ["Pfeifer"]
    assert check("Ich bin Leda.", None) == ["Leda"]  # an invented name stays out


def _nameless(**speaker: Any) -> ConversationRequest:
    data = _request("unknown-spring_water-de", **speaker).model_dump(mode="json")
    data["speaker"]["relation_to_player"].pop("called", None)
    data["speaker"]["relation_to_player"].pop("called_heard", None)
    return ConversationRequest.model_validate(data)


def _naming(name: str) -> str:
    return json.dumps(
        {
            "outcome": "reply",
            "reply": "Hallo.",
            "expression": "wave",
            "rationale": "t",
            "player_name": name,
        }
    )


@pytest.mark.parametrize(
    ("proposed", "kept"), [("Tavi", None), ("tavi", None), ("Klopfer", "Klopfer")]
)
def test_its_own_name_is_never_the_voices_name(
    tmp_path: Path, proposed: str, kept: str | None
) -> None:
    """GWTL #55678 Fund 2: 'Ich bin Nele' + player_name Nele - it took itself for the player."""
    dumped = _talk(tmp_path, Model([_naming(proposed)]), _nameless(name="Tavi"))
    assert dumped["player_name"] == kept
