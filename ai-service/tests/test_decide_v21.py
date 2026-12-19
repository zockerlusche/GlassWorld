"""A3088 decide v21 (GWTL #51413): what the core writes into the request since 16.12. is shown -
outlines and sounds beyond sight, people out of sight, places by how they felt, the animals in
sight and the family occasions - each as a plain description, never as a hint what to do (R32)."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

from glassworld_ai.decider.context import build_values
from glassworld_ai.grounding import request_words, settings_words, stem
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts" / "examples" / "valid"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V20 = load_prompt(REPO / "prompts", "decider/decide", 20)
V21 = load_prompt(REPO / "prompts", "decider/decide", 21)


def _data(case: str) -> dict[str, Any]:
    return json.loads((EXAMPLES / f"decision-request.{case}.json").read_text("utf-8"))


def _user(data: dict[str, Any], template: Any = V21) -> str:
    request = DecisionRequest.model_validate(data)
    return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user


def test_the_animals_in_sight_are_shown_without_a_word_for_their_kind() -> None:
    data = _data("animals-in-sight")
    text = _user(data)
    block = text[text.index("## Animals you see") : text.index("## Further away")]
    assert block.count("an animal you have no word for") == len(data["perception"]["animals"])
    assert "to the northeast: it is calm where it is" in block
    assert "to the west: it is moving away from someone" in block
    # No species id or real-world name reaches the model (D763: no knowledge from elsewhere).
    for animal in data["perception"]["animals"]:
        assert animal["species"] not in text.lower()


def test_further_away_shows_outlines_people_and_places_as_they_are() -> None:
    text = _user(_data("b5-cold-wet-night"))
    block = text[text.index("## Further away") : text.index("## Options")]
    assert "- the outline of something about your size, about 20 m to the south" in block
    assert "- someone you hardly know [inh-0002]: last seen about 3 hours ago, to the west" in block
    assert "- a place about 15 m to the north: you stayed dry there in the rain" in block
    # R32 (B2584): no hint what to do with a place or an outline.
    for hint in ("go ", "should", "better", "shelter", "warm up"):
        assert hint not in block


def test_a_known_person_out_of_sight_is_described_by_how_one_feels_about_them() -> None:
    data = _data("b5-cold-wet-night")
    other = data["perception"]["remembered_inhabitants"][0]["id"]
    data["inhabitant"]["relationships"] = [
        {"other": other, "affection": 0.9, "trust": 0.5, "respect": 0.5}
    ]
    assert f"someone you like much and trust some [{other}]" in _user(data)


def test_a_request_without_the_new_fields_reads_as_in_v20() -> None:
    data = _data("hungry-berries")
    assert "## Animals you see" not in _user(data)
    assert "## Further away" not in _user(data)
    assert _user(data) == _user(data, V20)


def test_a_proposal_names_the_asker_and_says_both_answers_are_fine() -> None:
    data = _data("hungry-berries")
    data["occasion"] = "partnership_proposed"
    data["proposal"] = {"proposer": "inh-0002", "known_name": "Joro"}
    text = _user(data)
    assert '"Joro" asks you to stay together for good, as partners.' in text
    assert "You may say yes or no - both are fine." in text

    unnamed = copy.deepcopy(data)
    unnamed["occasion"] = "child_wished"
    unnamed["proposal"] = {"proposer": "inh-0002", "known_name": None}
    assert "The one who asked, your partner, wishes for a child with you." in _user(unnamed)

    # Without the proposal the occasion line is left out rather than guessed.
    del unnamed["proposal"]
    assert "## Right now" not in _user(unnamed)


def test_the_askers_name_and_the_new_general_words_pass_the_thought_check() -> None:
    data = _data("hungry-berries")
    data["occasion"] = "partnership_proposed"
    data["proposal"] = {"proposer": "inh-0002", "known_name": "Joro"}
    words = request_words(data, TEXTS, "de", settings_words(V21.settings, "general_words", "de"))
    for word in ("Joro", "Tier", "Geräusch", "Umriss", "Ort", "Partner", "Kind"):
        assert stem(word) in words, word
    english = settings_words(V21.settings, "general_words", "en")
    assert {"animal", "sound", "outline", "place", "partner", "child"} <= set(english)


def test_v21_keeps_every_general_word_of_v20() -> None:
    for locale in ("de", "en"):
        before = settings_words(V20.settings, "general_words", locale)
        after = settings_words(V21.settings, "general_words", locale)
        assert set(before) <= set(after)
