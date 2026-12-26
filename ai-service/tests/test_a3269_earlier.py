"""A3269 (D4869, GWTL #55984/#57235): what an inhabitant made before for the same need and noticed
about it itself, in inventor v13 and builder v6 - its own experience, no cause, no advice, no id."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from typing import Any

import pytest

from glassworld_ai.builder.plan import plan_values
from glassworld_ai.config import load_settings
from glassworld_ai.invention.flow import inventor_values
from glassworld_ai.prompts import load_prompt
from glassworld_ai.texts import TextCatalog
from glassworld_ai.vocabulary import Vocabulary
from glassworld_contracts import GenerationJob

REPO = Path(__file__).resolve().parents[2]
PROMPTS = REPO / "prompts"
TEXTS = TextCatalog.load(REPO / "content/i18n")
VOCAB = Vocabulary.load(REPO / "content/vocabulary")
INVENT = "generation-job.invention-earlier.json"
BUILD = "generation-job.build-plan-earlier.json"


def _data(name: str) -> dict[str, Any]:
    return json.loads((REPO / "contracts/examples/valid" / name).read_text("utf-8"))


def _invent(data: dict[str, Any], version: int = 13) -> str:
    template = load_prompt(PROMPTS, "invention/invent", version)
    job = GenerationJob.model_validate(data)
    return template.render(inventor_values(job, template, VOCAB, "", TEXTS)).user


def _build(data: dict[str, Any], version: int = 6) -> str:
    template = load_prompt(PROMPTS, "builder/plan", version)
    return template.render(plan_values(GenerationJob.model_validate(data), template, TEXTS)).user


def _without(data: dict[str, Any], kind: str) -> dict[str, Any]:
    bare = copy.deepcopy(data)
    del bare["payload"][kind]["earlier"]
    return bare


@pytest.mark.parametrize(
    ("locale", "bowl", "rope"),
    [
        ("de", "Rindenschale", "Faserseil"),
        ("en", "Bark bowl", "Fibre rope"),
    ],
)
def test_the_inventor_hears_what_it_made_before_and_noticed(
    locale: str, bowl: str, rope: str
) -> None:
    data = _data(INVENT)
    data["display_locale"] = locale
    text = _invent(data)
    grass = TEXTS.texts["en"]["vocab.object.dry_grass"].lower()
    assert "\n\n## What you made for this before\n" in text
    line = next(li for li in text.splitlines() if li.startswith(f'- "{bowl}"'))
    assert (
        line.lower()
        == (
            f'- "{bowl}" (made of {grass}, "{rope}"): is not container (you tried it yourself), '
            "is portable (you looked at it)"
        ).lower()
    )
    assert "inv_" not in text and "inv 0" not in text
    # No blank line of its own: v12 has one too, where the empty feedback stands.
    before = _invent(_without(data, "invention"), 12)
    assert text.count("\n\n\n") == before.count("\n\n\n")


def test_the_planner_hears_the_same_in_the_third_person() -> None:
    text = _build(_data(BUILD))
    why = text.index("## Why the inventor made it")
    before = text.index("## What the inventor made for this before")
    assert why < before < text.index("## Room")
    assert "It needed something: thirst. It had lacked it for a while.\n" in text
    assert "is not container (it tried it itself), is portable (it looked at it)" in text
    assert "inv_" not in text and "\n\n\n" not in text


def test_without_anything_made_before_only_the_sentence_about_the_lack_is_new() -> None:
    bare = _without(_data(INVENT), "invention")
    assert _invent(bare) == _invent(bare, 12).replace(
        "Nothing you have helps.", "You have lacked it for a while."
    )
    assert "What you made for this before" not in _invent(bare)
    plan = _without(_data(BUILD), "build_plan")
    assert _build(plan) == _build(plan, 5).replace(
        "Nothing it had helped.", "It had lacked it for a while."
    )


def test_the_versions_before_do_not_change_when_the_core_sends_it() -> None:
    data, plan = _data(INVENT), _data(BUILD)
    assert _invent(data, 12) == _invent(_without(data, "invention"), 12)
    assert _build(plan, 5) == _build(_without(plan, "build_plan"), 5)


def test_an_idea_no_longer_remembered_is_not_told_as_a_lack() -> None:
    plan = _without(_data(BUILD), "build_plan")
    plan["payload"]["build_plan"]["occasion"] = {"trigger": "idea", "want": "rest"}
    text = _build(plan)
    assert "It had an idea of its own.\n" in text and "lacked" not in text


def test_a_made_thing_without_a_name_is_never_told_by_its_id() -> None:
    data = _data(INVENT)
    thing = data["payload"]["invention"]["earlier"][0]
    del thing["label"], thing["made_of"][1]["label"]
    text = _invent(data)
    assert ", a made thing): is not container" in text
    assert "\n- a made thing (made of " in text and "inv_" not in text


def test_the_systems_text_is_unchanged_and_both_versions_wait_for_the_measurement() -> None:
    for name, new, old in (("invention/invent", 13, 12), ("builder/plan", 6, 5)):
        assert load_prompt(PROMPTS, name, new).system == load_prompt(PROMPTS, name, old).system
    settings = load_settings(REPO / "ai-service/config.toml")
    assert settings.invention_prompt_version == 12
    assert settings.builder_prompt_version == 5
