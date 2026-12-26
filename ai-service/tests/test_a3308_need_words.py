"""A3308 (GWTL #57585), PR 1: from which value a need is named is data of the prompt, no number in
the code. The new versions say word for word what the versions before said; the data decides."""

from __future__ import annotations

import json
from collections.abc import Callable
from dataclasses import replace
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
# Every hundredth and the values right at the bounds.
VALUES = sorted({n / 100 for n in range(101)} | {0.2999, 0.3001, 0.6999, 0.7001})

Build = Callable[[GenerationJob, PromptTemplate, TextCatalog], dict[str, str]]


def _talk(value: float, locale: str = "de") -> GenerationJob:
    data = json.loads((EXAMPLES / "generation-job.dialogue-elin-joro.json").read_text("utf-8"))
    for speaker in data["payload"]["dialogue"]["speakers"]:
        for need in speaker["inhabitant"]["needs"]:
            need["value"] = value
    data["display_locale"] = locale
    return GenerationJob.model_validate(data)


def _night(value: float, locale: str = "de") -> GenerationJob:
    data = json.loads((EXAMPLES / "generation-job.review-flint.json").read_text("utf-8"))
    data["payload"]["review"]["needs"] = [
        {"id": "warmth", "value": value},
        {"id": "hunger", "value": round(1 - value, 4)},
    ]
    data["display_locale"] = locale
    return GenerationJob.model_validate(data)


def _shown(build: Build, template: PromptTemplate, job: GenerationJob) -> tuple[str, str]:
    rendered = template.render(build(job, template, TEXTS))
    return rendered.system, rendered.user


@pytest.mark.parametrize("locale", ["de", "en"])
@pytest.mark.parametrize(
    ("name", "before", "now", "build", "job"),
    [
        ("dialogue/talk", 9, 10, dialogue.build_values, _talk),
        ("review/night", 13, 14, review.build_values, _night),
    ],
    ids=["talk", "night"],
)
def test_the_new_version_says_the_same_at_every_value(
    name: str,
    before: int,
    now: int,
    build: Build,
    job: Callable[[float, str], GenerationJob],
    locale: str,
) -> None:
    old, new = load_prompt(PROMPTS, name, before), load_prompt(PROMPTS, name, now)
    texts: set[str] = set()
    for value in VALUES:
        shown = _shown(build, new, job(value, locale))
        assert shown == _shown(build, old, job(value, locale)), value
        texts.add(shown[1])
    assert len(texts) > 1  # the needs do show in the text


def _with(template: PromptTemplate, **settings: Any) -> PromptTemplate:
    return replace(template, settings={**template.settings, **settings})


def test_the_talk_names_a_need_below_the_value_of_the_data() -> None:
    template = load_prompt(PROMPTS, "dialogue/talk", 10)
    assert "- needs:" not in _shown(dialogue.build_values, template, _talk(0.4))[1]
    higher = _with(template, need_line={"pressing_below": 0.5})
    assert "- needs:" in _shown(dialogue.build_values, higher, _talk(0.4))[1]


def test_the_night_takes_the_words_for_the_needs_from_the_data() -> None:
    template = load_prompt(PROMPTS, "review/night", 14)
    values = review.build_values(_night(0.3), template, TEXTS)
    assert values["needs"] == "warmth medium, hunger high"
    other = _with(template, need_words={"bands": [[0.35, "pressing"], [1.01, "fine"]]})
    changed = review.build_values(_night(0.3), other, TEXTS)
    assert changed["needs"] == "warmth pressing, hunger fine"
    assert changed["traits"] == values["traits"]  # the traits keep their own levels


def test_the_service_uses_the_versions_with_the_data() -> None:
    settings = load_settings(ROOT / "ai-service" / "config.toml")
    for name, version, key in (
        (settings.dialogue_prompt, settings.dialogue_prompt_version, "need_line"),
        (settings.review_prompt, settings.review_prompt_version, "need_words"),
    ):
        assert key in load_prompt(PROMPTS, name, version).settings
