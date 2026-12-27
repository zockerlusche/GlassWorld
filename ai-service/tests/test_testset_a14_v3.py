"""A3351 (GWTL #58755): the requests of a14.v3 hold together as the core's do - an option aims only
at what is in sight or remembered, and one is offered to name only its own child. v1 and v2 broke
both and stay unchanged for comparability."""

from __future__ import annotations

import importlib.util
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.validation import ContractValidator

REPO = Path(__file__).resolve().parents[2]
B9 = REPO / "ai-service" / "testsets" / "b9"


def _cases(version: int) -> list[dict[str, Any]]:
    data = json.loads((B9 / f"a14.v{version}.json").read_text(encoding="utf-8"))
    return [case for case in data["cases"] if case["kind"] == "decision"]


def _breaks(request: dict[str, Any]) -> list[str]:
    """What the core would never send."""
    seen = request["perception"]
    known = {thing["id"] for thing in seen["objects"]}
    known |= {animal["id"] for animal in seen.get("animals") or [] if animal.get("id")}
    known |= {other["id"] for other in seen["inhabitants"]}
    known |= {other["id"] for other in seen.get("remembered_inhabitants") or []}
    children = {
        tie["other"] for tie in request["inhabitant"].get("family") or [] if _living_child(tie)
    }
    found: list[str] = []
    for option in request["options"]:
        target = option.get("target")
        if target is not None and target not in known and not option.get("remembered"):
            found.append(f"{option['action']} aims at {target}, not in sight")
        if option["action"] == "name_person" and target not in children:
            found.append(f"name_person aims at {target}, not its own child")
    return found


def _living_child(tie: dict[str, Any]) -> bool:
    return tie["relation"] == "child" and not tie.get("deceased")


@pytest.mark.parametrize("case", _cases(3), ids=lambda case: case["id"])
def test_a14_v3_asks_only_what_the_core_could_ask(case: dict[str, Any]) -> None:
    assert _breaks(case["request"]) == []


def test_the_check_finds_the_mistakes_of_v2() -> None:
    broken = {case["id"] for case in _cases(2) if _breaks(case["request"])}
    assert broken == {"name_the_newborn", "name_the_newborn_en", "grief_visits_grave"}


def test_a14_v3_is_v2_but_for_the_three_requests() -> None:
    old, new = ({case["id"]: case for case in _cases(version)} for version in (2, 3))
    assert old.keys() == new.keys()
    changed = {name for name in old if old[name] != new[name]}
    assert changed == {"name_the_newborn", "name_the_newborn_en", "grief_visits_grave"}


def test_a14_v3_is_valid_and_up_to_date_with_its_builder() -> None:
    validator = ContractValidator(REPO / "contracts" / "schemas")
    for case in _cases(3):
        assert validator.errors("decision-request", case["request"]) == [], case["id"]
    path = REPO / "tools" / "testsets" / "build_a14_v3.py"
    spec = importlib.util.spec_from_file_location("build_a14_v3", path)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    assert module.build() == (B9 / "a14.v3.json").read_text(encoding="utf-8")
