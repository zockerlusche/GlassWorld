"""A3142 (A3139 finding #52382): since A1584 dreams come from the night's look back
(review/night); the service's own dream job had no producer and is gone - no handler in any
backend, no prompt, no config. The contract keeps the kind for now (saves, version rule)."""

from __future__ import annotations

from pathlib import Path

import pytest

from conftest import make_app
from glassworld_ai.config import Settings

REPO = Path(__file__).resolve().parents[2]


@pytest.mark.parametrize("backend", ["mock", "replay"])
def test_no_backend_has_a_dream_job_and_the_look_back_stays(
    settings: Settings, backend: str
) -> None:
    app = make_app(settings.model_copy(update={"decider_backend": backend}))
    assert not app.state.jobs.supports("dream")  # answered "not supported by this service version"
    assert app.state.jobs.supports("review")  # where the dream of the night comes from


def test_the_old_dream_prompt_and_its_settings_are_gone(settings: Settings) -> None:
    assert not (REPO / "prompts" / "dream").exists()
    assert not hasattr(settings, "dream_prompt")
    assert "dream_prompt" not in (REPO / "ai-service" / "config.toml").read_text(encoding="utf-8")
