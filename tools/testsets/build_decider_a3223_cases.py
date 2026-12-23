"""Builds ai-service/testsets/decider/a3223.v1.json (5 decider situations for decide v30, A3223).

decide v30 calls a remembered inhabitant out of sight as one in sight: the name the asker knows
(RememberedInhabitant.called, sent by the core since #879), the family tie. The cases come from
a3088's lonely_friend_out_of_sight: a friend by name (DE and EN), the partner away, one known by
name next to a stranger, and a control without any name (v29 and v30 see the same prompt there).
Checked as in a3088: valid answers, clean thoughts, no id in a thought; every fitting option is
plausible - nothing judges which one is chosen (frame, not outcome).

Run from the repository root: uv run python tools/testsets/build_decider_a3223_cases.py
The output is checked in.
"""

import copy
import json
import pathlib
import uuid
from typing import Any

ROOT = pathlib.Path(__file__).resolve().parents[2]
SOURCE = ROOT / "ai-service" / "testsets" / "decider" / "a3088.v1.json"
OUT = ROOT / "ai-service" / "testsets" / "decider" / "a3223.v1.json"
FRIEND = "inh-000002"
STRANGER = "inh-000003"


def _base() -> dict[str, Any]:
    data = json.loads(SOURCE.read_text(encoding="utf-8"))
    return next(c for c in data["cases"] if c["id"] == "lonely_friend_out_of_sight")


def _case(
    n: int, case_id: str, description: str, locale: str, change: dict[str, Any]
) -> dict[str, Any]:
    case = copy.deepcopy(_base())
    request = case["request"]
    request["request_id"] = str(uuid.UUID(f"00000000-000a-3223-0000-{n:012d}"))
    request["seed"] = 32230 + n
    request["display_locale"] = locale
    perception = request["perception"]
    for key, value in change.get("perception", {}).items():
        perception[key] = value
    for key, value in change.get("inhabitant", {}).items():
        request["inhabitant"][key] = value
    case["id"], case["description"] = case_id, description
    return case


def _remembered(ident: str, hours: int, direction: str, called: Any = None) -> dict[str, Any]:
    entry: dict[str, Any] = {"id": ident, "hours_ago": hours, "direction": direction}
    if called is not None:
        entry["called"] = called
    return entry


MARA = {"name": "Mara", "label": None}
CASES = [
    _case(
        1,
        "friend_by_name_de",
        "Lonely; its friend Mara, whose name it knows, was last seen 3 hours ago to the west.",
        "de",
        {"perception": {"remembered_inhabitants": [_remembered(FRIEND, 3, "west", MARA)]}},
    ),
    _case(
        2,
        "friend_by_name_en",
        "As friend_by_name_de, in English.",
        "en",
        {"perception": {"remembered_inhabitants": [_remembered(FRIEND, 3, "west", MARA)]}},
    ),
    _case(
        3,
        "partner_away_de",
        "Lonely; its partner Mara was last seen 9 hours ago to the north.",
        "de",
        {
            "perception": {"remembered_inhabitants": [_remembered(FRIEND, 9, "north", MARA)]},
            "inhabitant": {
                "family": [{"other": FRIEND, "relation": "partner", "deceased": False}],
            },
        },
    ),
    _case(
        4,
        "named_and_stranger_de",
        "Lonely; Mara, known by name, 3 hours ago to the west; someone it hardly knows, "
        "without a name, 20 hours ago to the east.",
        "de",
        {
            "perception": {
                "remembered_inhabitants": [
                    _remembered(FRIEND, 3, "west", MARA),
                    _remembered(STRANGER, 20, "east"),
                ]
            }
        },
    ),
    _case(
        5,
        "no_name_control_en",
        "Lonely; a friend whose name it does not know was last seen 3 hours ago to the west "
        "(control: v29 and v30 see the same prompt).",
        "en",
        {"perception": {"remembered_inhabitants": [_remembered(FRIEND, 3, "west")]}},
    ),
]


def main() -> None:
    data = {
        "id": "decider-a3223",
        "version": 1,
        "purpose": "A3223 (D4740, GWTL #55076): decide v30 calls a remembered inhabitant out of "
        "sight by the name the asker knows and the family tie, as one in sight. Content-valid "
        ">= 95 %, thoughts clean, no id in a thought; every fitting option is plausible.",
        "cases": CASES,
    }
    OUT.write_text(
        json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n"
    )
    print(OUT.relative_to(ROOT), len(CASES))


if __name__ == "__main__":
    main()
