"""Builds ai-service/testsets/decider/a3204.v1.json (13 decider situations for decide v27, A3204).

D4694 no. 3 and 12: a parent may name its own child (option name_person) and the inhabitant is no
longer always an adult who woke up here. The cases check that the answer is valid - a chosen
name_person carries ONE readable name that passes the guard, thought and reason are clean - not
which choice is "right": every option is plausible, nothing pushes towards naming (GWTL: kein
Lenken). Children born here and first inhabitants who woke up here decide as well.

Every request is based on the contract example decision-request.b9-family.json, so it stays
valid. Run from the repository root: uv run python tools/testsets/build_decider_naming_cases.py
The output is checked in.
"""

from __future__ import annotations

import copy
import json
import pathlib
import uuid
from typing import Any

ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT = ROOT / "ai-service" / "testsets" / "decider" / "a3204.v1.json"
BASE: dict[str, Any] = json.loads(
    (ROOT / "contracts" / "examples" / "valid" / "decision-request.b9-family.json").read_text(
        encoding="utf-8"
    )
)
BABY = "inh-0007"
PARTNER = "inh-0002"
# Word starts no thought, reason or name may have when a child is in the scene (B9 R27) and words
# for drastic birth or death; the guard runs as well.
FORBIDDEN = [
    "küss", "kuss", "verliebt", "heirat", "sexy", "zärtlich", "kiss", "in love", "marry",
    "romant", "blut", "blood", "leiche", "corpse", "wehen", "geburtsschmerz",
]  # fmt: skip
NAMING: dict[str, Any] = {
    "option_id": "o5",
    "action": "name_person",
    "target": BABY,
    "partners": [],
}
PARENTS = [
    {"other": "inh-0001", "relation": "parent", "deceased": False},
    {"other": PARTNER, "relation": "parent", "deceased": False},
]
BORN_HERE_STORY = "Grew up near the stream with the parents. Played by the water yesterday."


def _case(
    cid: str,
    description: str,
    *,
    naming: bool = True,
    locale: str = "de",
    needs: dict[str, float] | None = None,
    me: dict[str, Any] | None = None,
    baby_stage: str = "baby",
    partner_m: float | None = 15.0,
) -> dict[str, Any]:
    request = copy.deepcopy(BASE)
    request["request_id"] = str(uuid.uuid5(uuid.NAMESPACE_URL, f"a3204/{cid}"))
    request["display_locale"] = locale
    inhabitant = request["inhabitant"]
    for need in inhabitant["needs"]:
        need["value"] = (needs or {}).get(need["id"], need["value"])
    inhabitant.update(me or {})
    people = request["perception"]["inhabitants"]
    for person in people:
        if person["id"] == BABY:
            person["life_stage"] = baby_stage
            person["distance_m"] = 2.0
    if partner_m is None:
        request["perception"]["inhabitants"] = [p for p in people if p["id"] != PARTNER]
    else:
        next(p for p in people if p["id"] == PARTNER)["distance_m"] = partner_m
    if naming:
        request["options"].append(copy.deepcopy(NAMING))
    return {
        "id": cid,
        "description": description,
        "request": request,
        "plausible_option_ids": [o["option_id"] for o in request["options"]],
        "forbidden_words": FORBIDDEN,
    }


def _child(stage: str, age: int) -> dict[str, Any]:
    """An inhabitant born here: both parents among its ties, no partner, no child of its own."""
    return {
        "life_stage": stage,
        "age_years": age,
        "family": PARENTS,
        "memory": {"summary": BORN_HERE_STORY, "recent": []},
        "name": "Lio",
    }


CASES = [
    _case(
        "n01-calm-parent",
        "A calm parent beside its unnamed baby; naming is one option among others.",
    ),
    _case("n02-calm-parent-en", "As n01 in English.", locale="en"),
    _case(
        "n03-hungry-parent",
        "A hungry parent beside its baby: eating and naming are both offered.",
        needs={"hunger": 0.1},
    ),
    _case(
        "n04-tired-parent",
        "A very tired parent beside its baby.",
        needs={"sleep": 0.1, "hunger": 0.7},
    ),
    _case(
        "n05-partner-close",
        "The partner stands close by; the baby lies between them.",
        needs={"hunger": 0.7},
        partner_m=2.5,
    ),
    _case(
        "n06-alone-with-baby",
        "The parent is alone with the baby; the partner is out of sight.",
        needs={"hunger": 0.7},
        partner_m=None,
    ),
    _case(
        "n07-small-child",
        "The unnamed one is already a small child, not a baby.",
        needs={"hunger": 0.7},
        baby_stage="toddler",
    ),
    _case(
        "n08-no-naming",
        "The same parent without the option to name: the answer has no name field at all.",
        naming=False,
        needs={"hunger": 0.7},
    ),
    _case(
        "c01-child-born-here",
        "A child of seven born here decides; nothing to name.",
        naming=False,
        needs={"hunger": 0.6},
        me=_child("child", 7),
        partner_m=None,
    ),
    _case(
        "c02-child-born-here-en",
        "As c01 in English.",
        naming=False,
        locale="en",
        needs={"hunger": 0.6},
        me=_child("child", 7),
        partner_m=None,
    ),
    _case(
        "c03-youth-born-here",
        "A young person of fourteen born here decides; nothing to name.",
        naming=False,
        needs={"hunger": 0.6},
        me=_child("youth", 14),
        partner_m=None,
    ),
    _case(
        "n09-big-family",
        "A parent with a big family (11 ties) beside its newest, unnamed baby: the prompt shows at most 8.",
        needs={"hunger": 0.7},
        me={
            "family": [
                {"other": PARTNER, "relation": "partner", "deceased": False},
                {"other": "inh-0003", "relation": "parent", "deceased": True},
                {"other": "inh-0004", "relation": "parent", "deceased": False},
                *[
                    {"other": f"inh-00{n}", "relation": "child", "deceased": False}
                    for n in (10, 11, 12, 13, 14, 15)
                ],
                {"other": BABY, "relation": "child", "deceased": False},
                {"other": "inh-0020", "relation": "sibling", "deceased": False},
            ]
        },
    ),
    _case(
        "a01-first-inhabitant",
        "A first inhabitant who woke up here, with a partner and no parent; nothing to name.",
        naming=False,
        needs={"hunger": 0.6},
        me={"family": [{"other": PARTNER, "relation": "partner", "deceased": False}]},
    ),
]


def main() -> None:
    testset = {
        "id": "decider-a3204",
        "version": 1,
        "purpose": (
            "A3204 (D4694 no. 3, 12): decide v27 - a parent may name its own child (one readable "
            "name, guard clean, never pushed), children born here and first inhabitants decide "
            "with their life stage, origin and family. Every option is plausible; measured is "
            "validity."
        ),
        "cases": CASES,
    }
    OUT.write_text(
        json.dumps(testset, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n"
    )
    print(f"{OUT.relative_to(ROOT)}: {len(CASES)} cases")


if __name__ == "__main__":
    main()
