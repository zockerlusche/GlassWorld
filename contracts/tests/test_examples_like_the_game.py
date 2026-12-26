"""A3320 (GWTL #57789): the example requests for an invention say what the game says.

They are also the base of measurements and mock cases. For weeks they allowed an idea of 1 m while
the game allows 3 m, and one tech level more - so 'nobody thinks of anything big' was measured on
requests that forbade it."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest

ROOT = Path(__file__).resolve().parents[2]
SETTINGS = json.loads((ROOT / "content/invention/settings.json").read_text(encoding="utf-8"))
EXAMPLES = sorted((ROOT / "contracts/examples/valid").glob("generation-job.invention-*.json"))
# A mock case about a limit smaller than the mock's own size: the limit is what it tests.
ITS_OWN_LIMIT = {"invention_small_limit"}


def _says_what_the_game_says(asked: dict[str, Any]) -> None:
    assert asked["limits"] == SETTINGS["limits"]
    assert asked["tech_level"] == SETTINGS["tech_level"]
    assert len(asked["materials"]) <= SETTINGS["max_materials"]


def test_there_are_examples() -> None:
    assert EXAMPLES


@pytest.mark.parametrize("path", EXAMPLES, ids=lambda p: p.stem)
def test_an_example_has_the_games_limits(path: Path) -> None:
    job = json.loads(path.read_text(encoding="utf-8"))
    _says_what_the_game_says(job["payload"]["invention"])


def test_the_mock_cases_have_them_too() -> None:
    cases = json.loads((ROOT / "tests/mock/job-cases.json").read_text(encoding="utf-8"))["cases"]
    asked = {c["id"]: c["job"]["payload"].get("invention") for c in cases}
    seen = [i for i, a in asked.items() if a and i not in ITS_OWN_LIMIT]
    assert seen
    for case in seen:
        _says_what_the_game_says(asked[case])
