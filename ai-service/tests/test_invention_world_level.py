"""A3241 (GWTL #55070): a world tech level the vocabulary does not know is an error in the job -
before, the service allowed every level for it and the guard judged against a level that does not
exist (invention test sets v1-v6: 'hut', 'tool')."""

from __future__ import annotations

import asyncio
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.invention.flow import run_flow, tech_levels
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_ai.words import ContextError
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
CONTENT = REPO / "content"


def _job(level: str) -> GenerationJob:
    raw = (REPO / "contracts/examples/valid/generation-job.invention-water-vessel.json").read_text(
        "utf-8"
    )
    job = GenerationJob.model_validate_json(raw)
    payload = job.payload.invention  # type: ignore[union-attr]
    assert payload is not None
    data = job.model_dump(mode="json")
    data["payload"]["invention"]["tech_level"] = level
    return GenerationJob.model_validate(data)


@pytest.mark.parametrize("level", ["hut", "tool", "wilderness"])
def test_an_unknown_world_level_fails_the_job_before_any_model_call(level: str) -> None:
    asked: list[str] = []

    async def ask(role: str, rendered: Any, schema: Any, parse: Any) -> Any:
        asked.append(role)
        raise AssertionError("no model call for a job with an unknown level")

    with pytest.raises(ContextError, match=f"world tech level '{level}'"):
        asyncio.run(
            run_flow(
                _job(level),
                load_prompt(REPO / "prompts", "invention/invent", 11),
                load_prompt(REPO / "prompts", "guard/invention", 9),
                Vocabulary.load(CONTENT / "vocabulary"),
                tech_levels(CONTENT),
                ask,
                "- none",
                TextCatalog.load(CONTENT / "i18n"),
            )
        )
    assert asked == []
