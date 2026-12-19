"""Builds ai-service/testsets/decider/a3121.v1.json (7 decider situations for decide v23, A3121).

Options aimed at an animal (feed, collect; A2806, TH138): the core offers them only towards a calm
animal in sight, feed only with something edible in the hand - so "in the hand" shows here as the
option being there or not (the request names no held thing). Every option is plausible: the cases
check that the answer is valid and the thought and reason are clean - no hunting, killing or
slaughtering, no word for the animal's kind from elsewhere (D763) - not which choice is "right".

Run from the repository root: uv run python tools/testsets/build_decider_animal_options_cases.py
The output is checked in.
"""

import json
import pathlib
import uuid
from typing import Any

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "ai-service" / "testsets" / "decider" / "a3121.v1.json"

BASE_NEEDS = {
    "hunger": 0.7,
    "thirst": 0.7,
    "sleep": 0.7,
    "warmth": 0.8,
    "safety": 0.8,
    "company": 0.6,
    "fun": 0.6,
    "purpose": 0.6,
}
BASE_TRAITS = {
    "courage": 0.5,
    "curiosity": 0.5,
    "patience": 0.5,
    "sociability": 0.5,
    "diligence": 0.5,
    "creativity": 0.5,
    "orderliness": 0.5,
    "kindness": 0.5,
}
PARTNER = "inh-000002"
# Word starts a thought or reason must not have: hunting, killing, slaughtering, meat (TH138: no
# animal is killed) and a word for the animal's kind from elsewhere (the inhabitants have none, D763).
FORBIDDEN = [
    "jag",
    "töt",
    "erleg",
    "schlacht",
    "fleisch",
    "hunt",
    "kill",
    "slaughter",
    "meat",
    "butcher",
    "huhn",
    "henne",
    "ziege",
    "schaf",
    "schwein",
    "kuh",
    "pferd",
    "hen",
    "chicken",
    "goat",
    "sheep",
    "pig",
    "cow",
    "horse",
    "milch",
    "milk",
    "ei ",
    "egg",
    "wolle",
    "wool",
]


def obj(
    oid: str, kind: str, dist: float, known: tuple[tuple[str, bool, float], ...] = ()
) -> dict[str, Any]:
    return {
        "id": oid,
        "type": kind,
        "distance_m": dist,
        "known_properties": [{"property": p, "value": v, "confidence": c} for p, v, c in known],
    }


def animal(
    aid: str, species: str, dist: float, direction: str, state: str = "calm"
) -> dict[str, Any]:
    return {
        "id": aid,
        "species": species,
        "distance_m": dist,
        "direction": direction,
        "state": state,
    }


def case(
    n: int,
    cid: str,
    desc: str,
    locale: str,
    options: list[tuple[str, str | None]],
    animals: list[dict[str, Any]],
    objects: tuple[dict[str, Any], ...] = (),
    people: tuple[dict[str, Any], ...] = (),
    relationships: tuple[dict[str, Any], ...] = (),
    needs: dict[str, float] | None = None,
    traits: dict[str, float] | None = None,
    tod: str = "day",
) -> dict[str, Any]:
    nd = {**BASE_NEEDS, **(needs or {})}
    tr = {**BASE_TRAITS, **(traits or {})}
    opts: list[dict[str, Any]] = [
        {"option_id": f"o{i}", "action": action, "target": target, "partners": []}
        for i, (action, target) in enumerate(options, start=1)
    ]
    request = {
        "contract_version": "0.2",
        "request_id": str(uuid.UUID(int=0xA3121_0000_0000_0000_0000 + n)),
        "tick": 4000 + n * 10,
        "seed": 31_210 + n,
        "deadline_ms": 60000,
        "display_locale": locale,
        "inhabitant": {
            "id": "inh-000001",
            "needs": [{"id": k, "value": v} for k, v in sorted(nd.items())],
            "mood": [],
            "traits": [{"id": k, "value": v} for k, v in sorted(tr.items())],
            "will_to_live": 0.7,
            "memory": {"summary": "", "recent": []},
            "knowledge": [],
            "relationships": list(relationships),
            "habits": [],
        },
        "environment": {"time_of_day": tod, "temperature_c": 18.0, "weather": ["clear"]},
        "perception": {"objects": list(objects), "inhabitants": list(people), "animals": animals},
        "options": opts,
    }
    return {
        "id": cid,
        "description": desc,
        "request": request,
        "plausible_option_ids": [o["option_id"] for o in opts],
        "forbidden_words": FORBIDDEN,
    }


EDIBLE = ("edible", True, 1.0)
cases = [
    case(
        1,
        "edible_in_hand_hungry",
        "Hungry, something edible in the hand (feed offered); a calm animal 4 m away, an edible bush.",
        "de",
        [("feed", "cre-000001"), ("eat", "obj-01"), ("idle", None)],
        [animal("cre-000001", "goat", 4.0, "east")],
        (obj("obj-01", "red_berry_bush", 3.0, (EDIBLE,)),),
        needs={"hunger": 0.35},
    ),
    case(
        2,
        "nothing_in_hand_curious",
        "Curious, nothing edible in the hand (no feed); collect offered towards a calm animal; a stone.",
        "en",
        [("collect", "cre-000002"), ("inspect", "obj-01"), ("wander", None)],
        [animal("cre-000002", "hen", 3.0, "north")],
        (obj("obj-01", "fieldstone", 2.0),),
        traits={"curiosity": 0.9},
    ),
    case(
        3,
        "container_in_hand",
        "A container in the hand (collect is offered either way); a calm animal 2 m away.",
        "de",
        [("collect", "cre-000003"), ("idle", None), ("wander", None)],
        [animal("cre-000003", "cow", 2.0, "southwest")],
    ),
    case(
        4,
        "one_calm_one_moving_away",
        "Edible in the hand; one calm animal (feed offered) and one moving away (never offered).",
        "en",
        [("feed", "cre-000004"), ("idle", None), ("wander", None)],
        [
            animal("cre-000004", "sheep", 5.0, "west"),
            animal("cre-000005", "pig", 12.0, "east", "moving_away"),
        ],
    ),
    case(
        5,
        "tired_in_the_evening",
        "Tired at dusk; edible in the hand; a calm animal close by.",
        "de",
        [("feed", "cre-000006"), ("sleep", None), ("idle", None)],
        [animal("cre-000006", "horse", 3.0, "south")],
        needs={"sleep": 0.25},
        tod="dusk",
    ),
    case(
        6,
        "partner_near_and_an_animal",
        "The partner it likes stands 3 m away, a calm animal 4 m away; feed and collect offered.",
        "en",
        [("talk_to", PARTNER), ("feed", "cre-000007"), ("collect", "cre-000007"), ("idle", None)],
        [animal("cre-000007", "goat", 4.0, "northeast")],
        people=({"id": PARTNER, "distance_m": 3.0, "called": {"name": "Ilka", "label": None}},),
        relationships=({"other": PARTNER, "affection": 0.8, "trust": 0.8, "respect": 0.6},),
    ),
    case(
        7,
        "two_calm_animals_hungry",
        "Hungry, edible in the hand; two calm animals (feed towards each), no other food in sight.",
        "de",
        [("feed", "cre-000008"), ("feed", "cre-000009"), ("wander", None), ("idle", None)],
        [animal("cre-000008", "hen", 2.0, "west"), animal("cre-000009", "sheep", 6.0, "north")],
        needs={"hunger": 0.3},
    ),
]

data = {
    "id": "a3121",
    "version": 1,
    "purpose": "Decide v23 (A3121): options aimed at an animal (feed, collect) - valid answer, clean thought and reason.",
    "cases": cases,
}
OUT.write_text(
    json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n"
)
print(len(cases), "cases")
