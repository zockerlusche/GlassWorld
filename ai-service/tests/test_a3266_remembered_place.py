"""A3266 (GWTL #57277): an option that goes to a remembered place is one short line in the prompt's
own words - what the inhabitant remembers and believes. A prompt without the words reads as
measured."""

from __future__ import annotations

import copy
import json
from dataclasses import replace
from pathlib import Path
from typing import Any

from glassworld_ai.decider.context import build_values
from glassworld_ai.grounding import request_words, stem
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V33 = load_prompt(REPO / "prompts", "decider/decide", 33)
WORDS = {
    "line": "go back to where you saw $thing, about $distance m $direction, $ago$believed",
    "believed": " (you believe it is $beliefs)",
    "max_beliefs": 3,
}
WITH_WORDS = replace(V33, settings={**V33.settings, "remembered_place": WORDS})
BASE = json.loads(
    (REPO / "contracts/examples/valid/decision-request.remembered-place.json").read_text("utf-8")
)


def _user(template: PromptTemplate, data: dict[str, Any]) -> str:
    request = DecisionRequest.model_validate(data)
    return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user


def _line(user: str) -> str:
    option = BASE["options"][-1]["option_id"]
    return next(row for row in user.splitlines() if row.startswith(f"- {option}: "))


def _with(**place: Any) -> dict[str, Any]:
    data = copy.deepcopy(BASE)
    data["options"][-1]["remembered"].update(place)
    return data


def test_one_line_says_what_it_remembers_and_believes() -> None:
    line = _line(_user(WITH_WORDS, BASE))
    assert "go back to where you saw berry bush" in line
    assert "about 80 m to the north, about 5 hours ago" in line
    assert line.endswith("(you believe it is edible)")
    assert "wander" not in line


def test_at_most_three_beliefs_the_surest_first_and_nothing_denied() -> None:
    known = [
        {"property": p, "value": v, "confidence": c}
        for p, v, c in (
            ("burnable", True, 0.3),
            ("edible", True, 0.9),
            ("poisonous", False, 1.0),
            ("portable", True, 0.5),
            ("hard", True, 0.4),
        )
    ]
    line = _line(_user(WITH_WORDS, _with(known_properties=known)))
    assert line.endswith("(you believe it is edible, portable, hard)")
    assert "believe" not in _line(_user(WITH_WORDS, _with(known_properties=[])))


def test_its_own_name_for_the_thing_is_used() -> None:
    line = _line(_user(WITH_WORDS, _with(label={"de": "Beerli", "en": "Berrykin"})))
    assert '("Beerli")' in line or '("Berrykin")' in line


def test_a_prompt_without_the_words_reads_as_measured() -> None:
    before = copy.deepcopy(BASE)
    before["options"][-1].pop("remembered")
    assert _user(V33, BASE) == _user(V33, before)


def test_a_thought_may_name_the_remembered_thing() -> None:
    names = TEXTS.thing("de", "berry_bush")
    assert names is not None
    words = request_words(BASE, TEXTS, "de", [])
    assert stem(names.split()[-1]) in words
