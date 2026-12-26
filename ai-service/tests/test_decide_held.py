"""A3277 (D4803, GWTL #56559/#56582): a prompt with held_words tells what the inhabitant has with it
(distance 0 alone fits a thing at its feet too), one with an animal word never shows an animal kind
by its id (decide v34). Prompts without these tables read as measured."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

from glassworld_ai.config import load_settings
from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V33 = load_prompt(REPO / "prompts", "decider/decide", 33)
V34 = load_prompt(REPO / "prompts", "decider/decide", 34)
BASE = json.loads(
    (REPO / "contracts/examples/valid/decision-request.hungry-berries.json").read_text("utf-8")
)


def _user(template: PromptTemplate, data: dict[str, Any]) -> str:
    request = DecisionRequest.model_validate(data)
    return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user


def _with_things() -> dict[str, Any]:
    data = copy.deepcopy(BASE)
    data["perception"]["objects"] = [
        {"id": "obj-0001", "type": "shell", "distance_m": 0.0, "known_properties": []},
        {"id": "obj-0002", "type": "shell", "distance_m": 0.0, "known_properties": []},
        {"id": "obj-0003", "type": "shell", "distance_m": 0.0, "known_properties": []},
    ]
    data["perception"]["objects"][0]["held"] = "hand"
    data["perception"]["objects"][1]["held"] = "container"
    data["options"] = [
        {"option_id": f"o{n}", "action": "drop", "target": f"obj-000{n}", "partners": []}
        for n in (1, 2)
    ] + [{"option_id": "o3", "action": "inspect", "target": "obj-0003", "partners": []}]
    return data


def _line(user: str, ident: str) -> str:
    return next(row for row in user.splitlines() if row.startswith("- ") and f"[{ident}]" in row)


def test_what_it_has_with_it_is_told_in_the_prompts_words() -> None:
    user = _user(V34, _with_things())
    assert ", in your hand: " in _line(user, "obj-0001")
    assert ", in what you carry: " in _line(user, "obj-0002")
    assert ", 0.0 m away: " in _line(user, "obj-0003")  # at its feet, not with it


def test_a_prompt_without_the_words_reads_as_measured() -> None:
    data = _with_things()
    before = copy.deepcopy(data)
    for thing in before["perception"]["objects"]:
        thing.pop("held", None)
    assert _user(V33, data) == _user(V33, before)


def _remembering(kind: str) -> dict[str, Any]:
    data = copy.deepcopy(BASE)
    data["inhabitant"]["memory"]["recent"] = [
        {"tick": 1, "kind": "slept", "about": {"kind": "type", "id": kind}}
    ]
    return data


def test_an_animal_kind_in_a_memory_is_never_its_id() -> None:
    assert {"sheep", "deer", "birds"} <= VOCAB.animal_kinds
    assert "shell" not in VOCAB.animal_kinds
    told = _user(V34, _remembering("sheep"))
    assert "(an animal)" in told and "sheep" not in told
    assert "(an animal)" not in _user(V34, _remembering("shell"))  # a thing keeps its name
    assert "sheep" in _user(V33, _remembering("sheep"))  # v33 as measured


def test_v34_is_v33_with_the_two_word_tables() -> None:
    assert (V34.system, V34.user) == (V33.system, V33.user)
    old, new = dict(V33.settings), dict(V34.settings)
    assert set(new.pop("held_words")) == {"hand", "container"}
    animals = dict(new.pop("animals"))
    assert animals.pop("kind") and animals == old.pop("animals") and new == old


def test_without_held_things_v34_reads_as_v33() -> None:
    assert _user(V34, BASE) == _user(V33, BASE)


def test_v34_is_inactive_until_measured() -> None:
    assert load_settings().decider_prompt_version == 33
