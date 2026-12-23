"""A3276 (GWTL #56354): the decider never hides what an option aims at - every target and partner of
an option stays in the request's text, however many there are (max_objects, max_people), and kin out
of sight are never "someone you hardly know" (GW3's finding in L12311)."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest

REPO = Path(__file__).resolve().parents[2]
EXAMPLES = REPO / "contracts" / "examples" / "valid"
TEXTS = TextCatalog.load(REPO / "content" / "i18n")
VOCAB = Vocabulary.load(REPO / "content" / "vocabulary")
V29 = load_prompt(REPO / "prompts", "decider/decide", 29)


def _data() -> dict[str, Any]:
    return json.loads((EXAMPLES / "decision-request.b5-cold-wet-night.json").read_text("utf-8"))


def _user(data: dict[str, Any]) -> str:
    request = DecisionRequest.model_validate(data)
    return V29.render(build_values(request, V29, VOCAB, 6000, TEXTS)).user


def _crowded(data: dict[str, Any], count: int) -> list[str]:
    """`count` more things of the first one's kind, the farther the higher their number."""
    first = data["perception"]["objects"][0]
    ids = [f"obj-9{n:03d}" for n in range(count)]
    for n, oid in enumerate(ids):
        thing = copy.deepcopy(first)
        thing["id"] = oid
        thing["distance_m"] = 10.0 + n
        data["perception"]["objects"].append(thing)
    return ids


def test_more_targets_than_max_objects_all_stay_in_the_text() -> None:
    data = _data()
    ids = _crowded(data, 30)
    far = ids[-16:]  # sixteen targets, all farther than the twelve nearest things
    data["options"] = [
        {"option_id": f"o{n + 1}", "action": "inspect", "target": oid, "partners": []}
        for n, oid in enumerate(far)
    ]
    text = _user(data)
    block = text[text.index("## Things") if "## Things" in text else 0 : text.index("## Options")]
    for oid in far:
        assert f"[{oid}]" in block, oid


def test_a_partner_of_an_option_stays_in_the_text() -> None:
    data = _data()
    ids = _crowded(data, 30)
    data["options"].append(
        {"option_id": "o9", "action": "combine", "target": ids[0], "partners": [ids[-1]]}
    )
    text = _user(data)
    assert text.count(f"[{ids[-1]}]") >= 2  # among the things, and in the option


def test_a_remembered_one_an_option_aims_at_stays_beyond_max_people() -> None:
    data = _data()
    data["perception"]["remembered_inhabitants"] = [
        {"id": f"inh-00{n + 10}", "hours_ago": n, "direction": "west"} for n in range(9)
    ]
    data["options"].append({"option_id": "o9", "action": "talk_to", "target": "inh-0018", "partners": []})
    block = _user(data).split("## Further away")[1].split("## Options")[0]
    assert "[inh-0018]" in block
    # max_people (6) stays: the one aimed at first, then the five most recent - the sixth most recent gives way
    assert block.count("last seen") == 6
    assert "[inh-0015]" not in block


def test_kin_out_of_sight_is_never_someone_you_hardly_know() -> None:
    data = _data()
    data["inhabitant"]["family"] = [{"other": "inh-0002", "relation": "child", "deceased": False}]
    block = _user(data).split("## Further away")[1].split("## Options")[0]
    line = next(x for x in block.splitlines() if "[inh-0002]" in x)
    assert "hardly know" not in line
    assert line.startswith("- your child [inh-0002]: last seen"), line
    data["inhabitant"]["relationships"] = [
        {"other": "inh-0002", "affection": 0.9, "trust": 0.5, "respect": 0.5}
    ]
    block = _user(data).split("## Further away")[1].split("## Options")[0]
    assert "- your child, you like them much and trust them some [inh-0002]" in block
