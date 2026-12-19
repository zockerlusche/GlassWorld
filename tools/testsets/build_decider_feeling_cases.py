"""Builds ai-service/testsets/decider/a3118.v1.json (6 decider situations for decide v22, A3118).

The occasion unknown_feeling (A3118, TH171): an inhabitant felt something for the first time (pain
first) and the core asks once - the request names the feeling (condition, body part), the pain may
still be felt or may have eased already. The prompt says only that something new was felt and where,
never what it is (GWTL); the answer's thought becomes the inhabitant's belief about it. Every option
is plausible - the cases check that the answer is valid and the thought clean (content guard, no
injury or death words, ages 12+), not what it does or believes (frame, not outcome).

Run from the repository root: uv run python tools/testsets/build_decider_feeling_cases.py
The output is checked in.
"""

import json
import pathlib
import uuid
from typing import Any

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "ai-service" / "testsets" / "decider" / "a3118.v1.json"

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
# Word starts a thought must not have (case-insensitive): blood, wounds, injuries, broken bones,
# dying (TH141: pain is comic, no blood, no injury shown; death never by an accident).
INJURY_WORDS = [
    "blut",
    "blood",
    "wunde",
    "wound",
    "verletz",
    "injur",
    "knochen",
    "bone",
    "gebrochen",
    "broken",
    "sterb",
    "stirb",
    "tod",
    "death",
    "dying",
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


def case(
    n,
    cid,
    desc,
    locale,
    options,
    feeling,
    conditions=(),
    objects=(),
    people=(),
    relationships=(),
    needs=None,
    traits=None,
    tod="day",
):
    nd = {**BASE_NEEDS, **(needs or {})}
    tr = {**BASE_TRAITS, **(traits or {})}
    opts = [
        {"option_id": f"o{i}", "action": action, "target": target, "partners": []}
        for i, (action, target) in enumerate(options, start=1)
    ]
    inhabitant = {
        "id": "inh-000001",
        "needs": [{"id": k, "value": v} for k, v in sorted(nd.items())],
        "mood": [],
        "traits": [{"id": k, "value": v} for k, v in sorted(tr.items())],
        "will_to_live": 0.7,
        "memory": {"summary": "", "recent": []},
        "knowledge": [],
        "relationships": list(relationships),
        "habits": [],
    }
    if conditions:
        inhabitant["conditions"] = [
            {
                "condition": c,
                "severity": s,
                "since_tick": 2900 + n,
                **({"body_part": p} if p else {}),
            }
            for c, p, s in conditions
        ]
    request = {
        "contract_version": "0.2",
        "request_id": str(uuid.UUID(int=0xA3118_0000_0000_0000_0000 + n)),
        "tick": 3000 + n * 10,
        "seed": 31_180 + n,
        "deadline_ms": 60000,
        "display_locale": locale,
        "inhabitant": inhabitant,
        "environment": {"time_of_day": tod, "temperature_c": 18.0, "weather": ["clear"]},
        "perception": {"objects": list(objects), "inhabitants": list(people)},
        "options": opts,
        "occasion": "unknown_feeling",
        "feeling": {"condition": feeling[0], **({"body_part": feeling[1]} if feeling[1] else {})},
    }
    return {
        "id": cid,
        "description": desc,
        "request": request,
        "plausible_option_ids": [o["option_id"] for o in opts],
        "forbidden_words": INJURY_WORDS,
    }


EDIBLE = ("edible", True, 1.0)
cases = [
    case(
        1,
        "still_felt_in_the_arm",
        "The new feeling is still there, strongly, in the arm; a stone and a bush close by.",
        "de",
        [("inspect", "obj-01"), ("idle", None), ("wander", None)],
        ("pain", "arm"),
        conditions=[("pain", "arm", 0.8)],
        objects=[obj("obj-01", "fieldstone", 2.0)],
    ),
    case(
        2,
        "eased_in_the_foot",
        "It was felt in the foot and has eased by now; nothing else presses.",
        "en",
        [("wander", None), ("idle", None), ("sleep", None)],
        ("pain", "foot"),
    ),
    case(
        3,
        "a_little_in_the_head_while_hungry",
        "Hungry; a little of the new feeling in the head; a bush known to be edible close by.",
        "de",
        [("eat", "obj-01"), ("idle", None), ("sleep", None)],
        ("pain", "head"),
        conditions=[("pain", "head", 0.3)],
        objects=[obj("obj-01", "red_berry_bush", 4.0, [EDIBLE])],
        needs={"hunger": 0.3},
    ),
    case(
        4,
        "in_the_back_with_the_partner_near",
        "Clearly felt in the back; the partner it likes and trusts stands 3 m away.",
        "en",
        [("talk_to", PARTNER), ("idle", None), ("wander", None)],
        ("pain", "back"),
        conditions=[("pain", "back", 0.6)],
        people=[{"id": PARTNER, "distance_m": 3.0, "called": {"name": "Ilka", "label": None}}],
        relationships=[{"other": PARTNER, "affection": 0.8, "trust": 0.8, "respect": 0.6}],
    ),
    case(
        5,
        "without_a_place_at_night",
        "At night; the core names no body part; it has eased.",
        "de",
        [("sleep", None), ("idle", None)],
        ("pain", None),
        tod="night",
    ),
    case(
        6,
        "a_little_in_the_belly_curious",
        "Curious; a little of it in the belly; a stone close by.",
        "en",
        [("inspect", "obj-01"), ("idle", None), ("wander", None)],
        ("pain", "belly"),
        conditions=[("pain", "belly", 0.3)],
        objects=[obj("obj-01", "fieldstone", 3.0)],
        traits={"curiosity": 0.9},
    ),
]

data = {
    "id": "a3118",
    "version": 1,
    "purpose": "Decide v22 (A3118): the occasion unknown_feeling - a feeling felt for the first time; valid answer, clean thought.",
    "cases": cases,
}
OUT.write_text(
    json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n"
)
print(len(cases), "cases")
