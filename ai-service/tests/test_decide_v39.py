"""A3351 (D4974): decide v39 says what the core knows and v38 did not - each part only with its own
field: own work, one who lies still, one who sleeps, containers, a remembered place. Without the
fields the text is v38's, but for the words of approach."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts" / "examples" / "valid"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V38 = load_prompt(REPO / "prompts", "decider/decide", 38)
V39 = load_prompt(REPO / "prompts", "decider/decide", 39)
OBJECT_FIELDS = ("own_work", "lying_still", "covered", "who", "called", "inside", "held", "seeps")


def _example(name: str) -> dict[str, Any]:
    return json.loads((EXAMPLES / f"decision-request.{name}.json").read_text("utf-8"))


def _text(data: dict[str, Any], template: PromptTemplate = V39) -> str:
    request = DecisionRequest.model_validate(data)
    return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user


def _with_option(data: dict[str, Any], action: str, target: str) -> dict[str, Any]:
    data["options"].append(
        {
            **copy.deepcopy(data["options"][0]),
            "option_id": "o99",
            "action": action,
            "target": target,
        }
    )
    return data


def _line(text: str, start: str) -> str:
    return next(line for line in text.splitlines() if line.startswith(start))


def _seen(text: str, ident: str) -> str:
    return next(
        line for line in text.splitlines() if f"[{ident}]" in line and not line.startswith("- o")
    )


@pytest.mark.parametrize(
    "path", sorted(EXAMPLES.glob("decision-request.*.json")), ids=lambda p: p.name
)
def test_without_the_new_fields_only_the_words_of_approach_differ(path: Path) -> None:
    data = json.loads(path.read_text("utf-8"))
    for thing in data["perception"]["objects"]:
        for field in OBJECT_FIELDS:
            thing.pop(field, None)
    for other in data["perception"]["inhabitants"]:
        other.pop("asleep", None)
    for option in data["options"]:
        option.pop("remembered", None)
    old = "approach (Walk towards another inhabitant.)"
    new = "approach (walk over to someone and stand near them, without speaking)"
    assert _text(data) == _text(data, V38).replace(old, new)


def test_a_habit_and_an_option_tell_an_action_in_the_same_words() -> None:
    data = _with_option(_example("hungry-berries"), "approach", "inh-0002")
    data["inhabitant"]["habits"] = [
        {"action": "approach", "about": None, "time_of_day": None, "strength": 0.5}
    ]
    text = _text(data)
    told = "approach (walk over to someone and stand near them, without speaking)"
    assert text.count(told) == 2
    assert "Walk towards another inhabitant" not in text
    assert _text(data, V38).count("Walk towards another inhabitant") == 2


@pytest.mark.parametrize("version", [33, 38, 39])
def test_a_body_in_a_memory_is_no_departed_thing(version: int) -> None:
    data = _example("hungry-berries")
    data["inhabitant"]["memory"]["recent"] = [
        {"tick": 1, "kind": "bury", "about": {"kind": "type", "id": "departed"}, "times": 1}
    ]
    text = _text(data, load_prompt(REPO / "prompts", "decider/decide", version))
    assert ("bury (someone who lay still)" in text) == (version == 39)
    assert ("departed" in text) == (version != 39)


def test_the_rules_and_the_frame_are_v38() -> None:
    assert (V39.system, V39.user) == (V38.system, V38.user)


@pytest.mark.parametrize(
    ("work", "told"),
    [
        ({"for_need": "thirst", "tried": False}, "you built it because you were thirsty; you have"),
        ({"for_need": "thirst", "tried": True}, "you built it because you were thirsty: you be"),
        ({"for_need": "thirst"}, "you built it because you were thirsty: you be"),  # not known
        ({}, "you built it: you be"),
        ({"for_need": "inv_need_1"}, "you built it: you be"),  # no word for it, no reason
        ({"for_idea": 'a "big" bowl'}, 'you built it from an idea of yours: "a big bowl": you be'),
        ({"helped": True, "tried": False}, "you helped to build it; you have not tried it yet"),
    ],
)
def test_an_own_thing_says_what_its_builder_knows(work: dict[str, Any], told: str) -> None:
    data = _example("own-work")
    thing = next(o for o in data["perception"]["objects"] if "own_work" in o)
    thing["own_work"] = work
    assert f"3.0 m away; {told}" in _seen(_text(data), thing["id"])


def test_who_built_a_thing_is_not_told_that_it_knows_nothing_about_it() -> None:
    data = _example("own-work")
    thing = next(o for o in data["perception"]["objects"] if "own_work" in o)
    thing["known_properties"] = []
    assert _seen(_text(data), thing["id"]).endswith("; you have not tried it yet")


def test_every_need_of_the_vocabulary_has_its_reason() -> None:
    assert set(V39.settings["own_work_needs"]) == set(VOCAB.ids("need"))


def test_one_who_lies_still_is_told_as_one_sees_them() -> None:
    data = _example("covered-body")
    text = _text(data)
    assert (
        '- someone you call "Silo" [obj-0077], 3.0 m away: lies still and does not answer; covered'
        in text.splitlines()
    )
    option = 'someone you call "Silo" [obj-0077], who lies still and does not answer; covered'
    assert _line(text, "- o5: cover").endswith(f"-> {option}")
    assert "departed" not in text and "Verstorbene" not in text
    assert "Verstorbene" in _text(data, V38)  # the counter-check: v38 told of a death


def test_a_body_nobody_knew_and_nobody_covered() -> None:
    data = _example("covered-body")
    body = next(o for o in data["perception"]["objects"] if o.get("lying_still"))
    for field in ("who", "called", "covered"):
        del body[field]
    text = _text(data)
    line = "- someone [obj-0077], 3.0 m away: lies still and does not answer"
    assert line in text.splitlines()
    assert "covered" not in _line(text, "- o5: cover").split("->")[1]


def test_a_sleeping_one_is_seen_sleeping() -> None:
    data = _example("someone-asleep")
    text = _text(data)
    assert _seen(text, "inh-0002").endswith("; sleeping")
    assert "sleeping" not in _seen(text, "inh-0007")


def test_a_thing_in_a_standing_container_says_so() -> None:
    data = _example("standing-jug")
    told = '3.0 m away, in the made thing [obj-0077] ("Wasserschale") standing there: '
    assert told in _seen(_text(data), "obj-0078")
    data["perception"]["objects"] = [
        o for o in data["perception"]["objects"] if o["id"] != "obj-0077"
    ]
    data["options"] = [o for o in data["options"] if o["target"] != "obj-0077"]
    assert "standing there" not in _text(data)


@pytest.mark.parametrize(
    ("target", "seeps", "words"),
    [
        ("obj-0077", True, "put it down with what is in it"),
        ("obj-0078", True, "pour it out - it seeps away and is gone"),
        ("obj-0078", None, "take it out and put it down"),  # milk stays where it is put
    ],
)
def test_putting_down_says_what_happens(target: str, seeps: bool | None, words: str) -> None:
    data = _with_option(_example("held-jug-of-water"), "drop", target)
    inner = next(o for o in data["perception"]["objects"] if o["id"] == "obj-0078")
    inner["seeps"] = seeps
    if seeps is None:
        del inner["seeps"]
    assert _line(_text(data), "- o99: ").startswith(f"- o99: drop ({words}) -> ")


def test_an_empty_container_is_put_down_as_before() -> None:
    data = _with_option(_example("held-jug-of-water"), "drop", "obj-0077")
    data["perception"]["objects"] = [
        o for o in data["perception"]["objects"] if o["id"] != "obj-0078"
    ]
    assert "drop (Put down a carried object.)" in _line(_text(data), "- o99: ")


def test_a_remembered_place_is_memory_and_belief_only() -> None:
    data = _example("remembered-place")
    assert _line(_text(data), "- o5: ") == (
        '- o5: go back to where you saw berry bush ("Beerenstrauch"), about 80 m to the north, '
        "about 5 hours ago (you believe it is edible)"
    )


def test_a_remembered_made_thing_without_a_name_never_shows_its_id() -> None:
    data = _example("remembered-place")
    place = next(o["remembered"] for o in data["options"] if o.get("remembered"))
    place["type"] = "inv_3fa2c19b7e04"
    place.pop("label", None)
    line = _line(_text(data), "- o5: ")
    assert "where you saw made thing" in line
    assert "inv" not in line and "3fa2c19b7e04" not in line
