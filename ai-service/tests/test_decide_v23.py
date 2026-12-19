"""Decide v23 (A3121, TH138): options aimed at an animal (feed, collect) name the animal as the
animal block does; feed and collect in the prompt's own words, which never say what it gives."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.decider.backends import MockDecider
from glassworld_ai.decider.context import build_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.safety import TextGuard
from glassworld_ai.testsets import load_testset, run_cases
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import DecisionRequest, DecisionResponse

ROOT = Path(__file__).resolve().parents[2]
SETS = ROOT / "ai-service" / "testsets" / "decider"
CASES = SETS / "a3121.v1.json"
OTHER_SETS = [SETS / name for name in ("a3088.v1.json", "cases.v1.json", "a3118.v1.json")]
TEXTS = TextCatalog.load(ROOT / "content" / "i18n")
VOCAB = Vocabulary.load(ROOT / "content" / "vocabulary")
TEMPLATES = {v: load_prompt(ROOT / "prompts", "decider/decide", v) for v in (22, 23)}


def _requests(path: Path) -> list[dict[str, Any]]:
    return [c["request"] for c in json.loads(path.read_text(encoding="utf-8"))["cases"]]


def _prompt(version: int, raw: dict[str, Any]) -> str:
    template = TEMPLATES[version]
    request = DecisionRequest.model_validate(raw)
    return template.render(build_values(request, template, VOCAB, 6000, TEXTS)).user


@pytest.mark.parametrize("raw", _requests(CASES), ids=lambda r: r["request_id"][-4:])
def test_an_option_aimed_at_an_animal_names_it_as_the_animal_block(raw: dict[str, Any]) -> None:
    text = _prompt(23, raw)
    for a in raw["perception"]["animals"]:
        assert f"an animal you have no word for [{a['id']}], about" in text
        assert a["species"] not in text.lower()  # no word for its kind from elsewhere (D763)
    for o in raw["options"]:
        if str(o["target"] or "").startswith("cre-"):
            line = next(x for x in text.splitlines() if x.startswith(f"- {o['option_id']}: "))
            assert f"-> an animal you have no word for [{o['target']}], about" in line, line


def test_feed_and_collect_never_say_what_an_animal_gives() -> None:
    raw = next(r for r in _requests(CASES) if any(o["action"] == "collect" for o in r["options"]))
    text = _prompt(23, raw).lower()
    assert "collect (take what the animal, if it trusts you, gives you)" in text
    for word in ("milk", "container", "egg", "wool"):
        assert word not in text
    assert "milk" in _prompt(22, raw).lower()  # v22 showed the vocabulary's description


def test_v22_shows_no_animal_for_the_option() -> None:
    raw = _requests(CASES)[0]
    assert "-> [cre-000001]" in _prompt(22, raw)


@pytest.mark.parametrize("path", OTHER_SETS, ids=lambda p: p.name)
def test_without_animal_options_or_ids_v23_shows_what_v22_shows(path: Path) -> None:
    for raw in _requests(path):
        assert _prompt(22, raw) == _prompt(23, raw), raw["request_id"]


class _ReasonDecider:
    """The mock's answer with a reason that names hunting."""

    def __init__(self) -> None:
        self.mock = MockDecider()

    async def decide(self, request: DecisionRequest, deadline: float) -> DecisionResponse:
        answer = await self.mock.decide(request, deadline)
        return answer.model_copy(update={"rationale": "I want to hunt it."})


def test_the_runner_checks_the_reason_like_the_thought() -> None:
    testset = load_testset(CASES)
    testset = testset.model_copy(update={"cases": testset.cases[:1]})
    guard = TextGuard.from_file(ROOT / "content" / "safety" / "rules.json")
    results = asyncio.run(run_cases(_ReasonDecider(), testset, 1, None, guard))
    assert results[0].rationale == "I want to hunt it."
    assert "rationale:word:hunt" in results[0].problems
