"""A3308 (GWTL #57608, D4891), PR 2: the world never lets the warmth fall below 0.3, so the worst
cold was never named in a talk and "medium" at night. The new versions read the floor the core
sends; without it, and in the versions before, everything reads as released."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai import dialogue, review
from glassworld_ai.config import load_settings
from glassworld_ai.prompts import PromptTemplate, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_contracts import GenerationJob

ROOT = Path(__file__).resolve().parents[2]
PROMPTS = ROOT / "prompts"
EXAMPLES = ROOT / "contracts" / "examples" / "valid"
TEXTS = TextCatalog.load(ROOT / "content")
TALK_V10, TALK_V11 = (load_prompt(PROMPTS, "dialogue/talk", v) for v in (10, 11))
NIGHT_V14, NIGHT_V15 = (load_prompt(PROMPTS, "review/night", v) for v in (14, 15))
Needs = list[dict[str, Any]]


def _talk(needs: Needs) -> GenerationJob:
    data = json.loads((EXAMPLES / "generation-job.dialogue-elin-joro.json").read_text("utf-8"))
    for speaker in data["payload"]["dialogue"]["speakers"]:
        speaker["inhabitant"]["needs"] = needs
    return GenerationJob.model_validate(data)


def _night(needs: Needs) -> GenerationJob:
    data = json.loads((EXAMPLES / "generation-job.review-flint.json").read_text("utf-8"))
    data["payload"]["review"]["needs"] = needs
    return GenerationJob.model_validate(data)


def _talk_needs(template: PromptTemplate, needs: Needs) -> str | None:
    text = template.render(dialogue.build_values(_talk(needs), template, TEXTS)).user
    lines = {line for line in text.splitlines() if line.startswith("- needs:")}
    assert len(lines) < 2  # both speakers have the same needs here
    return lines.pop().removeprefix("- needs: ") if lines else None


def _night_needs(template: PromptTemplate, needs: Needs) -> str:
    return review.build_values(_night(needs), template, TEXTS)["needs"]


def _need(name: str, value: float, floor: float | None = None) -> dict[str, Any]:
    return {"id": name, "value": value} | ({} if floor is None else {"floor": floor})


def test_a_talk_names_the_worst_cold() -> None:
    coldest = [_need("hunger", 0.9), _need("warmth", 0.3, 0.3)]
    assert _talk_needs(TALK_V11, coldest) == "warmth"
    assert _talk_needs(TALK_V10, coldest) is None  # as released
    assert _talk_needs(TALK_V11, [_need("hunger", 0.9), _need("warmth", 0.3)]) is None  # no floor
    assert _talk_needs(TALK_V11, [_need("hunger", 0.9), _need("warmth", 0.6, 0.3)]) is None


def test_a_talk_names_the_two_worst_needs_the_worst_first() -> None:
    needs = [_need("company", 0.25), _need("hunger", 0.2), _need("warmth", 0.31, 0.3)]
    assert _talk_needs(TALK_V11, needs) == "warmth, hunger"
    assert _talk_needs(TALK_V10, needs) == "company, hunger"  # the first two of the list


@pytest.mark.parametrize(
    ("value", "floor", "said"),
    [
        (0.3, 0.3, "low"),
        (0.45, 0.3, "low"),
        (0.6, 0.3, "medium"),
        (1.0, 0.3, "high"),
        (0.3, None, "medium"),
        (0.2, 0.3, "low"),  # below the floor already (an older save): never less than nothing
    ],
)
def test_the_night_goes_by_what_the_need_can_reach(
    value: float, floor: float | None, said: str
) -> None:
    needs = [_need("warmth", value, floor)]
    assert _night_needs(NIGHT_V15, needs) == f"warmth {said}"


def test_the_versions_before_do_not_read_the_floor() -> None:
    for value in (0.3, 0.45, 0.8):
        with_floor, without = [_need("warmth", value, 0.3)], [_need("warmth", value)]
        assert _night_needs(NIGHT_V14, with_floor) == _night_needs(NIGHT_V14, without)
        assert _talk_needs(TALK_V10, with_floor) == _talk_needs(TALK_V10, without)


def test_without_a_floor_the_night_reads_as_v14() -> None:
    for step in range(101):
        needs = [_need("hunger", step / 100), _need("warmth", 1 - step / 100)]
        job = _night(needs)
        shown = [t.render(review.build_values(job, t, TEXTS)) for t in (NIGHT_V14, NIGHT_V15)]
        assert (shown[0].system, shown[0].user) == (shown[1].system, shown[1].user)


@pytest.mark.parametrize(
    ("old", "new", "changed"),
    [
        ("dialogue/talk.v10", "dialogue/talk.v11", ["in_reach"]),
        ("review/night.v14", "review/night.v15", ["needs_in_reach"]),
    ],
)
def test_only_the_reach_is_new(old: str, new: str, changed: list[str]) -> None:
    before, now = (
        set((PROMPTS / f"{name}.toml").read_text("utf-8").splitlines()) for name in (old, new)
    )
    assert {line.split(" = ")[0] for line in now - before} == {"version", "description", *changed}
    assert {line.split(" = ")[0] for line in before - now} == {"version", "description"}


def test_the_new_versions_are_not_active() -> None:
    settings = load_settings(ROOT / "ai-service" / "config.toml")
    assert (settings.dialogue_prompt_version, settings.review_prompt_version) == (10, 14)
