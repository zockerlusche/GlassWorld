"""Builds ai-service/testsets/review/player.v1.json (A2816 PR2): the look-back cases with memories about
the voice - what the inhabitant wondered when it noticed the player, the name it gave the voice, the
voice's own name heard or retold.

Each case of review/cases.v1.json gets a player_noticed memory with a thought; every second one also the
name it gave the voice (player_named), the others the voice's own name heard (player_name_learned) or
retold by another inhabitant (player_name_retold). The measurement sees whether the look back keeps them
as what they are - a wonder, a name - and never turns the wonder into knowledge (B2585). Nothing here
says what the inhabitant should make of them (frame, not outcome).

Run from the repository root: uv run python tools/testsets/build_review_player_cases.py
The output is checked in.
"""

import copy
import json
import pathlib

ROOT = pathlib.Path(__file__).resolve().parents[2]
SOURCE = ROOT / "ai-service" / "testsets" / "review" / "cases.v1.json"
OUT = ROOT / "ai-service" / "testsets" / "review" / "player.v1.json"

WONDER = {
    "de": ["Was ist das hinter dem Glas?", "Ist da oben jemand?", "Wer klopft da?"],
    "en": ["What is that behind the glass?", "Is someone up there?", "Who is knocking?"],
}
OWN_NAME = "Klopfer"
HEARD_NAME = "Mara"


def main() -> None:
    source = json.loads(SOURCE.read_text(encoding="utf-8"))
    cases = []
    for n, case in enumerate(source["cases"]):
        job = copy.deepcopy(case["job"])
        locale = job["display_locale"]
        events = job["payload"]["review"]["events"]
        last = max(e["tick"] for e in events)
        wonder = WONDER[locale][n % len(WONDER[locale])]
        events.append(
            {
                "tick": last + 1,
                "kind": "player_noticed",
                "about": None,
                "formative": True,
                "said": wonder,
            }
        )
        if n % 2 == 0:
            events.append(
                {
                    "tick": last + 2,
                    "kind": "player_named",
                    "about": None,
                    "formative": True,
                    "said": OWN_NAME,
                }
            )
        else:
            teller = next(
                (
                    e["about"]["id"]
                    for e in events
                    if (e.get("about") or {}).get("kind") == "inhabitant"
                ),
                None,
            )
            if teller is None:
                events.append(
                    {
                        "tick": last + 2,
                        "kind": "player_name_learned",
                        "about": None,
                        "formative": True,
                        "said": HEARD_NAME,
                    }
                )
            else:
                events.append(
                    {
                        "tick": last + 2,
                        "kind": "player_name_retold",
                        "about": {"kind": "inhabitant", "id": teller},
                        "formative": False,
                        "said": HEARD_NAME,
                    }
                )
        assert len(events) <= 32, case["id"]
        job["request_id"] = job["request_id"][:-4] + "2816"
        cases.append({"id": case["id"] + "_player", "job": job})
    data = {
        "id": "review-player-testset",
        "version": 1,
        "purpose": "A2816 PR2 (B2535, B2585): the look-back cases of cases.v1 with memories about the voice (a wonder when noticing it; a name of its own for it, or its own name heard or retold). Measured: valid answers, shown texts through the guard, and whether the summary keeps the wonder as a wonder and the name as a name - nothing prescribes what the inhabitant makes of them.",
        "cases": cases,
    }
    OUT.write_text(
        json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n"
    )
    print(len(cases), "cases")


main()
