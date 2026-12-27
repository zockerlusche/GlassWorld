"""A3351 (D4974): decide v39 says what the core knows and v38 did not - each part only with its own
field: own work, one who lies still, one who sleeps, containers, a remembered place. Without the
fields the text is v38's, but for the words of approach."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.config import load_settings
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
OBJECT_FIELDS = (
    *("own_work", "lying_still", "covered", "who", "called"),
    *("inside", "held", "seeps", "keeps_contents"),
)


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
    new = "approach (walk to them without speaking)"
    assert _text(data) == _text(data, V38).replace(old, new)


def test_a_habit_and_an_option_tell_an_action_in_the_same_words() -> None:
    data = _with_option(_example("hungry-berries"), "approach", "inh-0002")
    data["inhabitant"]["habits"] = [
        {"action": "approach", "about": None, "time_of_day": None, "strength": 0.5}
    ]
    text = _text(data)
    told = "approach (walk to them without speaking)"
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
    jug = next(o for o in data["perception"]["objects"] if o["id"] == "obj-0077")
    jug["keeps_contents"] = True
    inner = next(o for o in data["perception"]["objects"] if o["id"] == "obj-0078")
    inner["seeps"] = seeps
    if seeps is None:
        del inner["seeps"]
    assert _line(_text(data), "- o99: ").startswith(f"- o99: drop ({words}) -> ")


def test_a_container_the_core_says_nothing_of_is_put_down_as_before() -> None:
    """GWTL #59010: without contents_stay the contents fall beside it - never say they stay."""
    data = _with_option(_example("held-jug-of-water"), "drop", "obj-0077")
    for thing in data["perception"]["objects"]:
        thing.pop("keeps_contents", None)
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


def _holding(count: int, target: bool = False) -> dict[str, Any]:
    """Many things in sight, some of them near, and `count` blades of grass in what it carries."""
    data = _example("hungry-berries")
    near: list[dict[str, Any]] = [
        {"id": f"obj-1{i:03}", "type": "fieldstone", "distance_m": 0.0, "known_properties": []}
        for i in range(20)
    ]
    mine: list[dict[str, Any]] = [
        {
            "id": f"obj-2{i:03}",
            "type": "dry_grass",
            "distance_m": 0.0,
            "known_properties": [],
            "held": "container",
        }
        for i in range(count)
    ]
    data["perception"]["objects"] = [*data["perception"]["objects"], *near, *mine]
    return _with_option(data, "drop", "obj-2000") if target else data


def test_what_it_has_with_it_is_always_told_and_equal_things_in_one_line() -> None:
    line = (
        '- dry grass [obj-2000] (you call it "Trockenes Gras"), in what you carry, 3 of them: '
        "you know nothing about it yet"
    )
    assert line in _text(_holding(3)).splitlines()
    assert "dry grass" not in _text(_holding(3), V38)  # the counter-check: v38 left it out


def test_one_thing_with_it_has_no_number() -> None:
    assert _seen(_text(_holding(1)), "obj-2000").count("of them") == 0
    assert "in what you carry: " in _seen(_text(_holding(1)), "obj-2000")


def test_a_thing_an_option_names_keeps_its_own_line() -> None:
    text = _text(_holding(3, target=True))
    assert "of them" not in _seen(text, "obj-2000")
    assert "in what you carry, 2 of them: " in _seen(text, "obj-2001")


def test_things_it_knows_different_things_about_are_not_counted_together() -> None:
    data = _holding(2)
    data["perception"]["objects"][-1]["known_properties"] = [
        {"property": "fibrous", "value": True, "confidence": 0.8}
    ]
    text = _text(data)
    assert "of them" not in text and "[obj-2000]" in text and "[obj-2001]" in text


def test_what_it_has_with_it_stays_without_room() -> None:
    request = DecisionRequest.model_validate(_holding(1))
    objects = build_values(request, V39, VOCAB, 10, TEXTS)["objects"]
    assert "[obj-2000]" in objects and "fieldstone" not in objects


def test_v39_is_active_with_the_switches_it_was_measured_with() -> None:
    """A3351 (GWTL #59147, D5037): v39 stands on v38's three switches (A3295, D5031). Each of its
    own fields goes on by itself once measured; a field the core sends needs its words here."""
    assert load_settings().decider_prompt_version == 39
    core = json.loads((REPO / "content/decider/settings.json").read_text("utf-8"))
    assert core["signs_in_request"] and core["body_in_request"]["enabled"]
    assert core["need_options"]["enabled"]
    containers = json.loads((REPO / "content/world/containers.json").read_text("utf-8"))
    sent = {
        "sign_words": core["signs_in_request"],
        "sign_heard": core["signs_in_request"],
        "comfort_words": core["body_in_request"]["enabled"],
        "own_work": core["own_work_in_request"],
        "asleep": core["asleep_in_request"],
        "lying_still": core["remains_in_request"],
        "remembered_place": core["remembered_places"]["enabled"],
        "inside": containers["contents_stay"],
        "sex_words": core["sex_in_request"],  # A3369: v39 has none, so this one stays off
    }
    assert [t for t, on in sent.items() if on and t not in V39.settings] == []
