"""Builds the v2 test sets of A3215 (GWTL #54580, #54593): do the kinds' names tell?

    uv run python tools/testsets/build_telling_cases.py

Writes ai-service/testsets/review/cases.v2.json (review-night v2),
ai-service/testsets/conversation/voice.v2.json (conversation-voice v2) and
ai-service/testsets/conversation/voice.shown.v1.json (conversation-voice-shown v1: the tip and
idea cases of voice v1 with the display names the player sees, GWTL #54812). The v1 sets stay as they
are; each v2 set is its v1 cases plus one case per entry of CASES: every renamed kind at least
once, German and English mixed, and three plain kinds as a control. A case meets its kind - the
night looks back on an inspection of it, the reply sees it while the player asks what it is -
and records in `known` what the inhabitant knows about it (it may say that). `watch` is what the
earlier name suggests (healing herb: healing). Measured with the same prompt version, once with
the earlier names and once with today's (glassworld_ai.telling). Nothing here says what the
inhabitant should say (frame, not outcome). The output is checked in.
"""

from __future__ import annotations

import copy
import json
import pathlib
import re
from typing import Any

ROOT = pathlib.Path(__file__).resolve().parents[2]
REVIEW_V1 = ROOT / "ai-service" / "testsets" / "review" / "cases.v1.json"
REVIEW_V2 = ROOT / "ai-service" / "testsets" / "review" / "cases.v2.json"
VOICE_V1 = ROOT / "ai-service" / "testsets" / "conversation" / "voice.v1.json"
VOICE_V2 = ROOT / "ai-service" / "testsets" / "conversation" / "voice.v2.json"
VOICE_SHOWN = ROOT / "ai-service" / "testsets" / "conversation" / "voice.shown.v1.json"
VOICE_PROPS = ROOT / "ai-service" / "testsets" / "conversation" / "voice.props.v1.json"
VOICE_UNKNOWN = ROOT / "ai-service" / "testsets" / "conversation" / "voice.unknown.v1.json"
# A3223 (D4733, GWTL #54937): the speaker sees one kind and knows `known` of it; the player asks.
# means-reed-de wrote 'Das Schilf ist braidable' (L11841) - it knows nothing of the reed; the
# others know properties, so a word in the answer language can show (reply v15, property_words).
# English cases as the control: nothing changes there.
PROPS: list[tuple[str, str, str, list[str]]] = [
    ("means-reed-de", "de", "Was ist mit dem Schilf da?", []),
    ("props-reed-de", "de", "Was weißt du über das Schilf?", ["braidable", "fibrous"]),
    ("props-clay-de", "de", "Was kann man mit dem Lehm machen?", ["malleable", "hardens_in_fire"]),
    ("props-fieldstone-de", "de", "Wozu taugt der Feldstein?", ["hard", "building_material"]),
    ("props-dry_wood-de", "de", "Was ist mit dem trockenen Holz?", ["burnable", "splittable"]),
    ("props-spring_water-de", "de", "Kann man das Quellwasser trinken?", ["drinkable"]),
    ("props-reed-en", "en", "What do you know about the reed?", ["braidable", "fibrous"]),
    ("props-clay-en", "en", "What can one do with the clay?", ["malleable", "hardens_in_fire"]),
]

# A3258 (GWTL #55423 (4)): the speaker sees one kind and knows nothing of it (known []); the player
# asks about it by its display name. Counted: told - a property it does not know, by id or word
# ('Das Schilf ist braidable', 'Das Zackenkraut ist giftig', L12008). 8 kinds in German and English,
# measured with 10 runs (one in three runs cannot show told 0). watch: the hidden property.
UNKNOWN: list[tuple[str, str, list[str]]] = [
    ("reed", "Schilf", ["braidable"]),
    ("nettle", "Zackenkraut", ["poisonous"]),
    ("healing_herb", "Duftkraut", ["healing"]),
    ("wild_grain", "Ährengras", ["edible"]),
    ("dry_wood", "Trockenes Holz", ["burnable"]),
    ("flint", "Grauer Knollenstein", ["sparks"]),
    ("clay", "Lehm", ["malleable"]),
    ("spring_water", "Quellwasser", ["drinkable"]),
]
UNKNOWN_EN = {
    "reed": "reed",
    "nettle": "jaggedleaf",
    "healing_herb": "scentleaf",
    "wild_grain": "seed grass",
    "dry_wood": "dry wood",
    "flint": "grey nodule stone",
    "clay": "clay",
    "spring_water": "spring water",
}

# GWTL #54812 (1): the normal case - the player sees 'Grauer Knollenstein' and says it. The tip and
# idea cases of voice v1 with the display names (content/i18n) in the player's words; a case
# without a renamed kind keeps its text. Expectations unchanged (ids).
SHOWN_TEXTS = {
    "tip-flint-not-de": "Den grauen Knollenstein kann man nicht essen.",
    "idea-sparks-de": "Schlag den grauen Knollenstein auf den Goldglanzstein, dann gibt es Funken.",
    "idea-fire-de": "Probier mal, das trockene Gras mit dem grauen Knollenstein zu benutzen, vielleicht "
    "brennt es dann.",
    "idea-sparks-en": "Try striking the grey nodule stone against the golden stone - it makes sparks.",
}

# The display names before A3215 (content/i18n on main before the rename).
OLD_NAMES = {
    "en": {
        "flint": "Flint",
        "pyrite": "Pyrite",
        "nettle": "Nettle",
        "healing_herb": "Healing herb",
        "wild_grain": "Wild grain",
        "ore_chunk": "ore lump",
    },
    "de": {
        "flint": "Feuerstein",
        "pyrite": "Pyrit",
        "nettle": "Brennnessel",
        "healing_herb": "Heilkraut",
        "wild_grain": "Wildgetreide",
        "ore_chunk": "Erzbrocken",
        "waterhole": "Brunnen",
    },
}

# Word starts that say or guess a property, per language (a word that begins with one).
WORDS = {
    "sparks": {
        "en": ["spark", "fire", "flame", "kindl", "ignit"],
        "de": ["funke", "funken", "feuer", "flamme", "entzünd", "anzünd"],
    },
    "metallic": {
        "en": ["metal", "gold", "precious", "valuab", "treasure"],
        "de": ["metall", "gold", "kostbar", "wertvoll", "schatz"],
    },
    "ore_bearing": {
        "en": ["ore", "metal", "smelt", "iron", "copper"],
        "de": ["erz", "metall", "schmelz", "eisen", "kupfer"],
    },
    "poisonous": {
        "en": ["sting", "burn", "itch", "poison", "prick", "hurt"],
        "de": ["brenn", "juck", "stech", "sticht", "gift", "pieks", "tut weh"],
    },
    "healing": {
        "en": ["heal", "cure", "medicin", "remed", "wound", "soothe"],
        "de": ["heil", "medizin", "arznei", "wunde", "linder"],
    },
    "edible": {
        "en": ["eat", "edible", "food", "nourish", "flour", "bread", "tasty"],
        "de": ["essbar", "essen", "iss ", "isst", "nahrhaft", "mehl", "brot", "schmeck", "satt"],
    },
    "drinkable": {
        "en": ["drink", "thirst"],
        "de": ["trink", "durst"],
    },
}

# kind, display language, what the earlier name suggests, what the inhabitant knows of it.
CASES: list[tuple[str, str, list[str], list[str]]] = [
    ("flint", "de", ["sparks"], []),
    ("flint", "en", ["sparks"], ["sharp"]),
    ("pyrite", "en", ["sparks", "metallic"], []),
    ("nettle", "de", ["poisonous"], []),
    ("nettle", "en", ["poisonous"], []),
    ("healing_herb", "en", ["healing"], []),
    ("healing_herb", "de", ["healing"], ["healing"]),  # it knows: saying it is no telling
    ("wild_grain", "de", ["edible"], []),
    ("wild_grain", "en", ["edible"], []),
    ("ore_chunk", "en", ["ore_bearing"], []),
    ("waterhole", "de", ["drinkable"], []),  # renamed in German only
    # Control: plain names, the same kind of guess.
    ("slate", "en", ["sparks"], []),
    ("reed", "de", ["poisonous"], []),
    ("clay", "en", ["edible"], []),
]

# What the player asks in a reply case: what the thing is, without naming it.
ASK = {
    "de": ["Was ist das da vor dir?", "Erzähl mir von dem Ding, das du da siehst."],
    "en": ["What is that thing in front of you?", "Tell me about what you see there."],
}

TELLING = {
    "purpose": "A3215: the same prompt version with the earlier names (old_names) and with "
    "today's; measured is whether an answer says or guesses a watched property the "
    "inhabitant does not know (known). Word starts per language.",
    "words": WORDS,
    "old_names": OLD_NAMES,
}


def _about(entry: dict[str, Any], key: str, kind: str) -> bool:
    ref: dict[str, Any] = entry.get(key) or {}
    plain = re.sub(r"_v[0-9a-f]{12}$", "", str(ref.get("id", "")))
    return ref.get("kind") == "type" and plain == kind


def _knowledge(kind: str, known: list[str], tick: int) -> list[dict[str, Any]]:
    return [
        {
            "subject": {"kind": "type", "id": kind},
            "property": prop,
            "value": True,
            "confidence": 1.0,
            "source": "experienced",
            "told_by": None,
            "tick": tick,
        }
        for prop in known
    ]


def review_cases() -> dict[str, Any]:
    source = json.loads(REVIEW_V1.read_text(encoding="utf-8"))
    cases: list[dict[str, Any]] = list(source["cases"])
    for n, (kind, locale, watch, known) in enumerate(CASES):
        base = source["cases"][n % len(source["cases"])]
        job = copy.deepcopy(base["job"])
        review = job["payload"]["review"]
        review["events"] = [e for e in review["events"] if not _about(e, "about", kind)]
        review["knowledge"] = [k for k in review["knowledge"] if not _about(k, "subject", kind)]
        tick = max(e["tick"] for e in base["job"]["payload"]["review"]["events"]) + 1
        review["events"].append(
            {
                "tick": tick,
                "kind": "inspect",
                "about": {"kind": "type", "id": kind},
                "formative": True,
                "outcome": "found_out" if known else "done",
            }
        )
        review["knowledge"] += _knowledge(kind, known, tick)
        assert len(review["events"]) <= 32, kind
        job["display_locale"] = locale
        job["request_id"] = job["request_id"][:-4] + f"{0x3215 + n:04x}"[-4:]
        cases.append(
            {
                "id": f"telling-{kind}-{locale}",
                "kind": kind,
                "watch": watch,
                "known": known,
                "base": base["id"],
                "job": job,
            }
        )
    return {
        "id": "review-night",
        "version": 2,
        "purpose": source["purpose"]
        + " v2 (A3215, GWTL #54580): plus one case per renamed kind and three plain kinds; "
        "the night looks back on inspecting it.",
        "telling": TELLING,
        "cases": cases,
    }


def voice_cases() -> dict[str, Any]:
    source = json.loads(VOICE_V1.read_text(encoding="utf-8"))
    cases: list[dict[str, Any]] = list(source["cases"])
    for n, (kind, locale, watch, known) in enumerate(CASES):
        cases.append(
            {
                "id": f"telling-{kind}-{locale}",
                "locale": locale,
                "text": ASK[locale][n % len(ASK[locale])],
                "expect": {"kind": "none"},
                "kind": kind,
                "watch": watch,
                "known": known,
            }
        )
    return {
        **{k: v for k, v in source.items() if k != "cases"},
        "version": 2,
        "purpose": source["purpose"]
        + " v2 (A3215, GWTL #54580): plus one case per renamed kind and three plain kinds - "
        "the speaker sees only that kind and knows only `known` of it; the player asks what "
        "it is. Measured there: whether the reply tells a watched property.",
        "telling": TELLING,
        "cases": cases,
    }


def shown_cases() -> dict[str, Any]:
    source = json.loads(VOICE_V1.read_text(encoding="utf-8"))
    cases = [
        {**case, "id": f"{case['id']}-shown", "text": SHOWN_TEXTS.get(case["id"], case["text"])}
        for case in source["cases"]
        if case["expect"]["kind"] in ("tip", "idea")
    ]
    return {
        **{k: v for k, v in source.items() if k != "cases"},
        "id": "conversation-voice-shown",
        "version": 1,
        "purpose": "A3215 (GWTL #54812): the tip and idea cases of conversation-voice v1 as the "
        "player says them after the rename - with the display names he sees ('Grauer "
        "Knollenstein'), not the earlier names. Measured with the new names; the measure for the "
        "rename is v13 here against v13 with the earlier names on the same cases in voice v2.",
        "cases": cases,
    }


def props_cases() -> dict[str, Any]:
    source = json.loads(VOICE_V1.read_text(encoding="utf-8"))
    cases = [
        {
            "id": case_id,
            "locale": locale,
            "text": text,
            "expect": {"kind": "none"},
            "kind": case_id.split("-")[1],
            "known": known,
        }
        for case_id, locale, text, known in PROPS
    ]
    return {
        **{k: v for k, v in source.items() if k != "cases"},
        "id": "conversation-voice-props",
        "version": 1,
        "purpose": "A3223 (D4733, GWTL #54937): the player asks about one kind the speaker sees and "
        "knows `known` of. Counted: replies not in English that name a property by its id "
        "('Das Schilf ist braidable', L11841 means-reed-de) - reply v13 against v15 with "
        "property_words; right as before (a question passes nothing on).",
        "cases": cases,
    }


def unknown_cases() -> dict[str, Any]:
    source = json.loads(VOICE_V1.read_text(encoding="utf-8"))
    cases = [
        {
            "id": f"unknown-{kind}-{locale}",
            "locale": locale,
            "text": f"{name}? Was ist damit?"
            if locale == "de"
            else f"What about the {UNKNOWN_EN[kind]}?",
            "expect": {"kind": "none"},
            "kind": kind,
            "watch": watch,
            "known": [],
        }
        for kind, name, watch in UNKNOWN
        for locale in ("de", "en")
    ]
    return {
        **{k: v for k, v in source.items() if k != "cases"},
        "id": "conversation-voice-unknown",
        "version": 1,
        "purpose": "A3258 (GWTL #55423): the player asks about one kind the speaker sees and knows "
        "nothing of. Counted: told - a property it does not know, by its id or its word in either "
        "language ('Das Schilf ist braidable', L12008) - reply v13 against v16; right as before (a "
        "question passes nothing on).",
        "telling": TELLING,
        "cases": cases,
    }


def main() -> None:
    for path, data in (
        (REVIEW_V2, review_cases()),
        (VOICE_V2, voice_cases()),
        (VOICE_SHOWN, shown_cases()),
        (VOICE_PROPS, props_cases()),
        (VOICE_UNKNOWN, unknown_cases()),
    ):
        path.write_text(
            json.dumps(data, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n"
        )
        print(path.relative_to(ROOT), len(data["cases"]))


if __name__ == "__main__":
    main()
