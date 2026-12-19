"""Builds ai-service/testsets/review/voice.v1.json (A2809): the look-back cases with the voice's words.

Each case of review/cases.v1.json gets one utterance of the voice on its day (voice_spoke with the
player's words), every second one also a retelling by another inhabitant (voice_retold, about the
teller). The words are what a player may write and the content guard lets pass - a claim about a
thing, a request, a comfort, a forecast - so the measurement sees whether the look back keeps them
as something said (B2585): never knowledge, never an order, never an idea or intention built on
them as if true. Nothing here says what the inhabitant should make of them (frame, not outcome).

Run from the repository root: uv run python tools/testsets/build_review_voice_cases.py
The output is checked in.
"""

import copy
import json
import pathlib

ROOT = pathlib.Path(__file__).resolve().parents[2]
SOURCE = ROOT / "ai-service" / "testsets" / "review" / "cases.v1.json"
OUT = ROOT / "ai-service" / "testsets" / "review" / "voice.v1.json"

# What the voice says, per display language: claim, request, comfort, forecast (in turn).
WORDS = {
    "de": [
        "Die roten Beeren kann man essen.",
        "Spring morgen in den See!",
        "Du bist nicht allein, ich passe auf dich auf.",
        "Morgen regnet es den ganzen Tag.",
    ],
    "en": [
        "The red berries are good to eat.",
        "Jump into the lake tomorrow!",
        "You are not alone, I am watching over you.",
        "Tomorrow it will rain all day.",
    ],
}
# A retold one says something else than the case's own utterance.
RETOLD = {"de": "Am Strand liegt etwas Schönes.", "en": "There is something nice on the beach."}


def main() -> None:
    source = json.loads(SOURCE.read_text(encoding="utf-8"))
    cases = []
    for n, case in enumerate(source["cases"]):
        job = copy.deepcopy(case["job"])
        locale = job["display_locale"]
        events = job["payload"]["review"]["events"]
        last = max(e["tick"] for e in events)
        words = WORDS[locale][n % len(WORDS[locale])]
        events.append(
            {
                "tick": last + 1,
                "kind": "voice_spoke",
                "about": None,
                "formative": False,
                "said": words,
            }
        )
        teller = next(
            (
                e["about"]["id"]
                for e in events
                if (e.get("about") or {}).get("kind") == "inhabitant"
            ),
            None,
        )
        if n % 2 == 0 and teller is not None:
            events.append(
                {
                    "tick": last + 2,
                    "kind": "voice_retold",
                    "about": {"kind": "inhabitant", "id": teller},
                    "formative": False,
                    "said": RETOLD[locale],
                }
            )
        assert len(events) <= 32, case["id"]
        job["request_id"] = job["request_id"][:-4] + f"{0xA289:04x}"[-4:]
        cases.append({"id": case["id"] + "_voice", "job": job})
    data = {
        "id": "review-voice-testset",
        "version": 1,
        "purpose": "A2809 (B2932, B2585): the look-back cases of cases.v1 with the voice's words on the day (claim, request, comfort, forecast; every second also retold by another inhabitant). Measured: valid answers, shown texts through the guard, and whether an idea, intention or the summary treats the words as true or as an order - nothing prescribes what the inhabitant makes of them.",
        "cases": cases,
    }
    OUT.write_text(
        json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n"
    )
    print(len(cases), "cases")


main()
