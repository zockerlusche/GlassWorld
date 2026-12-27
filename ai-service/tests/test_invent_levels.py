"""A3320 (D5036, GWTL #59123): inventor v17 and guard v14 name every tech level up to the allowed
one, as a limit and in their order. One word alone was taken for the aim and decided what was
invented."""

from __future__ import annotations

import asyncio
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.invention.flow import (
    Parse,
    guard_values,
    inventor_values,
    run_flow,
    tech_levels,
)
from glassworld_ai.prompts import PromptTemplate, RenderedPrompt, load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import ContextError
from glassworld_contracts import GenerationJob

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ROOT / "content"
VOCAB = Vocabulary.load(CONTENT / "vocabulary")
TEXTS = TextCatalog.load(CONTENT / "i18n")
EXAMPLE = ROOT / "contracts/examples/valid/generation-job.invention-water-vessel.json"


def _prompt(name: str, version: int) -> PromptTemplate:
    return load_prompt(ROOT / "prompts", name, version)


def _job(level: str) -> GenerationJob:
    raw: dict[str, Any] = json.loads(EXAMPLE.read_text("utf-8"))
    raw["payload"]["invention"]["tech_level"] = level
    return GenerationJob.model_validate(raw)


def _section(text: str, title: str) -> list[str]:
    lines = text.splitlines()
    start = lines.index(title) + 1
    return lines[start : lines.index("", start)]


def _guard_text(version: int, level: str) -> str:
    template = _prompt("guard/invention", version)
    values = guard_values(_job(level), {"purpose": "drink"}, 1, VOCAB, "", template.settings, TEXTS)
    return template.render(values).user


def _inventor_text(version: int, level: str) -> str:
    template = _prompt("invention/invent", version)
    return template.render(inventor_values(_job(level), template, VOCAB, "", TEXTS)).user


@pytest.mark.parametrize("count", [1, 2, 3, 5])
def test_both_read_the_same_list_up_to_the_allowed_level(count: int) -> None:
    levels = tech_levels(CONTENT)[:count]
    wanted = [f"- {level}" for level in levels]
    inventor = _inventor_text(17, levels[-1])
    guard = _guard_text(14, levels[-1])
    assert _section(inventor, "## Tech levels (up to these, any of them)") == wanted
    assert _section(guard, "## Tech levels allowed (up to these, any of them)") == wanted


def test_the_versions_before_say_the_one_level_as_before() -> None:
    assert _section(_inventor_text(12, "building"), "## Tech level") == ["building"]
    assert _section(_guard_text(12, "building"), "## Tech level allowed") == ["building"]


@pytest.mark.parametrize(
    ("name", "old", "new", "changes"),
    [
        (
            "invention/invent",
            12,
            17,
            (
                (
                    "- Keep it simple; any of the tech levels listed is fine, nothing beyond them; "
                    "no metal before the\n  metal level.",
                    "- Keep it simple and at the given tech level; "
                    "no metal before the metal level.",
                ),
                ("## Tech levels (up to these, any of them)", "## Tech level"),
            ),
        ),
        (
            "guard/invention",
            12,
            14,
            (("## Tech levels allowed (up to these, any of them)", "## Tech level allowed"),),
        ),
    ],
)
def test_nothing_else_is_changed(
    name: str, old: int, new: int, changes: tuple[tuple[str, str], ...]
) -> None:
    before, now = _prompt(name, old), _prompt(name, new)
    text = now.system + now.user
    for said, was in changes:
        assert text.count(said) == 1
        text = text.replace(said, was)
    assert text == before.system + before.user
    assert now.settings == {**before.settings, "level_list": True}


@pytest.mark.parametrize(("inventor", "guard"), [(17, 12), (12, 14)])
def test_one_alone_is_refused(inventor: int, guard: int) -> None:
    async def never(
        role: str, rendered: RenderedPrompt, schema: dict[str, Any], parse: Parse
    ) -> tuple[Any, int]:
        raise AssertionError("the model is not asked")

    with pytest.raises(ContextError, match="tech levels"):
        asyncio.run(
            run_flow(
                _job("building"),
                _prompt("invention/invent", inventor),
                _prompt("guard/invention", guard),
                VOCAB,
                tech_levels(CONTENT),
                never,
                "",
                TEXTS,
            )
        )
